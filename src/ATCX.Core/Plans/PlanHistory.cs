using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace ATCX.Core.Plans;

/// <summary>Explicit, append-only local saves of parsed plan fields. No raw OFP, account or fetch URI.</summary>
public sealed class PlanHistory(string directory)
{
    private sealed record Snapshot(int Schema, string Revision, PlanDraft Draft);
    private static string Revision(PlanDraft draft) =>
        Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(draft)));

    private static bool ValidKey(string key) =>
        Regex.IsMatch(key, @"\A[0-9]{17}-[A-Z]{4}-[A-Z]{4}-[a-f0-9]{32}\.json\z");

    public IReadOnlyList<string> Keys() => !Directory.Exists(directory) ? Array.Empty<string>() :
        Directory.EnumerateFiles(directory, "*.json").Select(x => Path.GetFileName(x)!)
            .Where(ValidKey).OrderDescending(StringComparer.Ordinal).ToArray();

    public async Task<string> SaveAsync(PlanDraft draft, CancellationToken token = default)
    {
        Validate(draft);
        var nav = draft.Plan.Navigation;
        var timestamp = DateTime.UtcNow.ToString("yyyyMMddHHmmssfff", CultureInfo.InvariantCulture);
        var key = $"{timestamp}-{nav.Origin!.ToUpperInvariant()}-{nav.Destination!.ToUpperInvariant()}-{Guid.NewGuid():N}.json";
        var data = JsonSerializer.SerializeToUtf8Bytes(new Snapshot(1, Revision(draft), draft));
        if (data.Length > PlanDraft.MaxBytes) throw new InvalidDataException("快照过大。");
        Directory.CreateDirectory(directory);
        var path = Path.Combine(directory, key);
        var pending = path + ".tmp";
        try
        {
            await File.WriteAllBytesAsync(pending, data, token).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            File.Move(pending, path);
            return key;
        }
        finally { File.Delete(pending); }
    }

    public async Task<PlanDraft> RestoreAsync(string key, CancellationToken token = default)
    {
        if (!ValidKey(key)) throw new ArgumentException("快照编号不可用。");
        await using var source = File.OpenRead(Path.Combine(directory, key));
        var text = await PlanDraft.ReadLimitedAsync(source, token).ConfigureAwait(false);
        using var document = JsonDocument.Parse(text);
        var root = document.RootElement;
        if (root.ValueKind != JsonValueKind.Object) throw new InvalidDataException();
        PlanDraft draft;
        if (root.TryGetProperty("Schema", out _) || root.TryGetProperty("Draft", out _))
        {
            var snapshot = root.Deserialize<Snapshot>();
            if (snapshot is not { Schema: 1, Draft: not null } || snapshot.Revision != Revision(snapshot.Draft))
                throw new InvalidDataException("快照版本不支持或内容损坏。");
            draft = snapshot.Draft;
        }
        else draft = root.Deserialize<PlanDraft>() ?? throw new InvalidDataException(); // Legacy plain draft.
        Validate(draft);
        return draft;
    }

    private static void Validate(PlanDraft draft)
    {
        if (draft.Plan is not { IsValid: true, Navigation: not null, FixIdents: not null, Error: null } ||
            !draft.HasEndpoints || draft.Route is null || draft.Plan.FixIdents.Any(string.IsNullOrWhiteSpace) ||
            (!draft.IsManual && draft.DerivedFrom is not null) ||
            (draft.IsManual && (draft.Route.Length == 0 || draft.Plan.HasNavlog ||
                draft.Plan.ArrivalRunway != null || draft.Plan.DepartureRunway != null ||
                draft.Plan.FixIdents.Count != 0 || draft.Plan.FixEvidence is not null ||
                draft.Plan.Navigation.PlanCycle != null)))
            throw new InvalidDataException("快照无效或计划缺少起讫机场。");
    }
}
