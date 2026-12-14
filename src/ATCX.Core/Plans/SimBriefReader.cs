using System.Net;
using System.Text.RegularExpressions;

namespace ATCX.Core.Plans;

public enum RefreshFailure { None, Account, Timeout, Network, Response }
public sealed record PlanRefresh(PlanDraft? Draft, RefreshFailure Failure);

public enum AccountKind { PilotId, Username }

/// <summary>Read-only SimBrief OFP lookup. Never requests or stores a password or API token.</summary>
public sealed class SimBriefReader
{
    private const string Endpoint = "https://www.simbrief.com/api/xml.fetcher.php";
    private static readonly HttpClient Shared = new(new HttpClientHandler
    {
        AllowAutoRedirect = false, UseCookies = false, UseDefaultCredentials = false
    });
    private readonly HttpClient client;
    private readonly TimeSpan timeout;

    public SimBriefReader(HttpClient? client = null, TimeSpan? timeout = null)
    {
        this.client = client ?? Shared;
        this.timeout = timeout ?? TimeSpan.FromSeconds(12);
    }

    // User initiated only. The caller owns the draft and explicitly confirms any replacement.
    public async Task<PlanRefresh> RefreshAsync(PlanDraft? previous, AccountKind kind, string account,
        string? staticId = null, CancellationToken cancellation = default)
    {
        cancellation.ThrowIfCancellationRequested();
        try
        {
            var loaded = await FetchAsync(kind, account, staticId, cancellation).ConfigureAwait(false);
            cancellation.ThrowIfCancellationRequested();
            return new(loaded, RefreshFailure.None);
        }
        catch (ArgumentException) { return new(previous, RefreshFailure.Account); }
        catch (InvalidDataException error)
        {
            cancellation.ThrowIfCancellationRequested();
            return new(previous, error.Data[nameof(RefreshFailure)] is RefreshFailure cause
                ? cause : RefreshFailure.Response);
        }
    }

    public async Task<PlanDraft> FetchAsync(AccountKind kind, string account, string? staticId = null,
        CancellationToken cancellation = default)
    {
        account = account.Trim();
        staticId = staticId?.Trim();
        if (kind == AccountKind.PilotId ? !Regex.IsMatch(account, @"\A[0-9]{1,20}\z") :
            kind != AccountKind.Username || account.Length is 0 or > 100 || account.Any(char.IsControl))
            throw new ArgumentException("请核对 SimBrief Pilot ID 或用户名。");

        var parameter = kind == AccountKind.PilotId ? "userid" : "username";
        var uri = $"{Endpoint}?{parameter}={Uri.EscapeDataString(account)}";
        if (!string.IsNullOrEmpty(staticId))
        {
            if (kind != AccountKind.PilotId || !Regex.IsMatch(staticId, @"\A[A-Za-z0-9_]{1,128}\z"))
                throw new ArgumentException("指定历史航班需要 Pilot ID 及有效的 Static ID。");
            uri += "&static_id=" + staticId;
        }

        uri += "&client=ATCX";
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
        deadline.CancelAfter(timeout);
        try
        {
            // The documented default XML response is supported for both lookup types.
            var token = deadline.Token;
            return await Task.Run(() => DownloadAsync(uri, token), token).WaitAsync(token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
            throw new OperationCanceledException(cancellation);
        }
        catch (Exception ex)
        {
            // Do not propagate an HTTP exception containing an account-bearing URL or OFP content.
            cancellation.ThrowIfCancellationRequested();
            var sanitized = new InvalidDataException("SimBrief 未返回可用计划。请核对账号、历史编号和网络，或改用本地计划。");
            sanitized.Data[nameof(RefreshFailure)] = ex switch
            {
                OperationCanceledException => RefreshFailure.Timeout,
                HttpRequestException { StatusCode: HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden
                    or HttpStatusCode.BadRequest } => RefreshFailure.Account,
                HttpRequestException or IOException => RefreshFailure.Network,
                _ => RefreshFailure.Response
            };
            throw sanitized;
        }
    }

    private async Task<PlanDraft> DownloadAsync(string uri, CancellationToken token)
    {
        using var response = await client.GetAsync(uri, HttpCompletionOption.ResponseHeadersRead, token)
            .ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        if (response.StatusCode != HttpStatusCode.OK || response.Content.Headers.ContentLength > PlanDraft.MaxBytes)
            throw new InvalidDataException();
        await using var input = await response.Content.ReadAsStreamAsync(token).ConfigureAwait(false);
        var content = await PlanDraft.ReadLimitedAsync(input, token).ConfigureAwait(false);
        token.ThrowIfCancellationRequested();
        var draft = PlanDraft.Import(content);
        if (!draft.HasEndpoints || draft.Plan.Navigation.MissingFix || draft.Route.Length is 0 or > 8192) throw new InvalidDataException();
        return draft;
    }
}
