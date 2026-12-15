using System.Text.Json;
using ATCX.Core.Acc;
using ATCX.Core.Traffic;
using Xunit;

namespace ATCX.Core.Tests;

public sealed class TrafficProRunLogTests
{
    [Fact]
    public void RecordsRecoveryAndIncompleteScanWithoutPositionOrIdentity()
    {
        var p = new TrafficPicture();
        var stats = new TrafficRunLog(p);
        var client = p.OpenSimConnectSession();
        stats.SessionOpened();
        var now = DateTimeOffset.UtcNow;
        var aircraft = SimConnectAccTrackAdapter.FromNearbyAircraft(2, "PRIVATE123", 34, 114, 20000, 350, 180, now, 0);
        client.ReplaceNearby(now, [new(aircraft, "PRIVATE-MODEL") { AiTrafficState = "enroute" }], false);
        stats.TrafficCallback();
        var sample = stats.Sample();
        Assert.DoesNotContain("PRIVATE", sample);
        Assert.DoesNotContain("Latitude", sample);
        using var first = JsonDocument.Parse(sample);
        Assert.Equal(1, first.RootElement.GetProperty("Ai").GetInt32());
        Assert.False(first.RootElement.GetProperty("HasRecentSweep").GetBoolean());
        client.Disconnect();
        stats.SessionClosed();
        var next = p.OpenSimConnectSession();
        stats.SessionOpened();
        next.ReplaceNearby(DateTimeOffset.UtcNow, []);
        using var second = JsonDocument.Parse(stats.Sample());
        Assert.Equal(2, second.RootElement.GetProperty("SessionsOpened").GetInt32());
        Assert.Equal(1, second.RootElement.GetProperty("SessionsClosed").GetInt32());
        Assert.Equal(0, second.RootElement.GetProperty("Ai").GetInt32());
        Assert.True(second.RootElement.GetProperty("HasRecentSweep").GetBoolean());
        Assert.True(second.RootElement.GetProperty("ManagedBytes").GetInt64() > 0);
    }

    [Fact]
    public async Task WritesLocalJsonLinesAndStopsOnCancellation()
    {
        var directory = Directory.CreateTempSubdirectory();
        try
        {
            var log = new TrafficRunLog(new TrafficPicture());
            using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            var recording = log.RecordAsync(directory.FullName, stop.Token);
            while (!directory.GetFiles("*.jsonl").Any(x => x.Length > 0))
                await Task.Delay(20, stop.Token);
            stop.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => recording);
            var path = Assert.Single(directory.GetFiles("*.jsonl")).FullName;
            using var first = JsonDocument.Parse(File.ReadLines(path).First());
            Assert.Equal(0, first.RootElement.GetProperty("Own").GetInt32());
        }
        finally { directory.Delete(true); }
    }
}
