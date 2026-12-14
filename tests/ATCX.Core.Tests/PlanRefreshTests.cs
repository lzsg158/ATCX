using System.Net;
using System.Text.Json;
using ATCX.Core.Plans;
using Xunit;

namespace ATCX.Core.Tests;

public class PlanRefreshTests
{
    private static readonly PlanDraft Previous = PlanDraft.Manual(new("ZBAD","ZSJN","CCA1234","A320"), "TEST");
    private const string Json = """{"origin":{"icao":"ZBAD"},"destination":{"icao":"ZSJN"},"general":{"route":"TEST"}}""";

    private sealed class Handler(Func<Task<HttpResponseMessage>> send) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token) => send();
    }

    [Theory]
    [InlineData(400, RefreshFailure.Account)]
    [InlineData(401, RefreshFailure.Account)]
    [InlineData(403, RefreshFailure.Account)]
    [InlineData(503, RefreshFailure.Network)]
    [InlineData(0, RefreshFailure.Network)]
    [InlineData(200, RefreshFailure.Response)]
    public async Task FailedRefreshRetainsManualDraft(int code, RefreshFailure expected)
    {
        using var http = new HttpClient(new Handler(() => code == 0 ? throw new HttpRequestException("PRIVATE") :
            Task.FromResult(new HttpResponseMessage((HttpStatusCode)code)
            { Content = new StringContent(Json.Replace("TEST","")) })));
        var result = await new SimBriefReader(http).RefreshAsync(Previous, AccountKind.Username, "PRIVATE");
        Assert.Same(Previous, result.Draft);
        Assert.Equal(expected, result.Failure);
        Assert.DoesNotContain("PRIVATE", result.ToString());
    }

    [Fact]
    public async Task CancelTimeoutAndLateResponseCannotReplaceNewerDraft()
    {
        var pending = new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var http = new HttpClient(new Handler(() => pending.Task));
        var reader = new SimBriefReader(http, TimeSpan.FromMilliseconds(100));
        var old = await reader.RefreshAsync(Previous, AccountKind.PilotId, "123");
        Assert.Equal(RefreshFailure.Timeout, old.Failure);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            reader.RefreshAsync(Previous, AccountKind.PilotId, "123", cancellation: new CancellationToken(true)));
        using var other = new HttpClient(new Handler(() => Task.FromResult(new HttpResponseMessage { Content = new StringContent(Json) })));
        var next = await new SimBriefReader(other).RefreshAsync(old.Draft, AccountKind.PilotId, "123");
        pending.SetResult(new HttpResponseMessage { Content = new StringContent("broken") });
        Assert.Same(Previous, old.Draft);
        Assert.Equal(RefreshFailure.None, next.Failure);
        Assert.False(next.Draft!.IsManual);
    }

    [Fact]
    public async Task LegacyCacheIsReadableButCorruptionAndFutureVersionsAreRejected()
    {
        var dir = Directory.CreateTempSubdirectory();
        try
        {
            var history = new PlanHistory(dir.FullName);
            var key = await history.SaveAsync(Previous);
            var path = Path.Combine(dir.FullName, key);
            var text = await File.ReadAllTextAsync(path);
            foreach (var invalid in new[] { text.Replace("TEST","OTHER"), text.Replace("\"Schema\":1","\"Schema\":2") })
            {
                await File.WriteAllTextAsync(path, invalid);
                await Assert.ThrowsAsync<InvalidDataException>(() => history.RestoreAsync(key));
            }
            await File.WriteAllTextAsync(path, JsonSerializer.Serialize(Previous));
            Assert.Equal(Previous.Route, (await history.RestoreAsync(key)).Route);
        }
        finally { dir.Delete(true); }
    }
}
