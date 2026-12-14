using ATCX.Core.Acc;
using ATCX.Core.Traffic;
using Xunit;

namespace ATCX.Core.Tests;

public sealed class TrafficProRoomTests : IDisposable
{
    private sealed class Clock : TimeProvider
    {
        public DateTimeOffset Now = DateTimeOffset.UnixEpoch;
        public override DateTimeOffset GetUtcNow() => Now;
    }

    private readonly Clock clock = new();
    private readonly string path = Directory.CreateTempSubdirectory().FullName;
    public void Dispose() => Directory.Delete(path, true);
    private string FileA => Path.Combine(path, "atcx-A.json");

    private void Publish(TrafficPicture p, string callsign = "CCA1234") =>
        p.PublishOwn(SimConnectAccTrackAdapter.FromOwnAircraft(1, 1, 13000, 180, 90, clock.Now, callsign, 400)
            with { GroundSpeedKnots = 200 }, "A320");

    [Fact]
    public async Task RealFileExchangePreservesIdentityAndRejectsLateSessionAfterReconnect()
    {
        var a = new TrafficPicture(out var aRegistry, clock);
        var b = new TrafficPicture(out var bRegistry, clock);
        var sender = new MultiplayerRoom(aRegistry, path, "A", ["B"], clock);
        var receiver = new MultiplayerRoom(bRegistry, path, "B", ["A", "B"], clock);
        Publish(a);
        await sender.ExchangeAsync(true);
        var previous = File.ReadAllText(FileA);
        Assert.Equal(0, await receiver.ExchangeAsync(false));
        Assert.Equal(0, b.Read().MissingPeers);
        var target = Assert.Single(b.Read().Targets);
        Assert.Equal("A320", target.AircraftModel);
        Assert.Equal("CCA1234", target.Track.Callsign);
        Assert.Equal(AccTrafficSource.MultiplayerAircraft, target.Track.Source);
        Assert.False(File.Exists(Path.Combine(path, "atcx-B.json")));
        clock.Now = clock.Now.AddSeconds(1);
        a.Reset();
        await sender.ExchangeAsync(true);
        await receiver.ExchangeAsync(false);
        Assert.Empty(b.Read().Targets);
        Assert.Equal(1, b.Read().MissingPeers);
        clock.Now = clock.Now.AddSeconds(1);
        Publish(a, "NEW");
        await sender.ExchangeAsync(true);
        await receiver.ExchangeAsync(false);
        File.WriteAllText(FileA, previous);
        Assert.Equal(1, await receiver.ExchangeAsync(false));
        Assert.Equal("NEW", Assert.Single(b.Read().Targets).Track.Callsign);
        Assert.Equal(0, b.Read().MissingPeers);
    }

    [Fact]
    public async Task RepeatedReadsMalformedFilesAndNetworkLossCannotRenewOrRemoveOtherSources()
    {
        var a = new TrafficPicture(out var aRegistry, clock);
        var b = new TrafficPicture(out var bRegistry, clock);
        Publish(a);
        await new MultiplayerRoom(aRegistry, path, "A", ["B"], clock).ExchangeAsync(true);
        var receiver = new MultiplayerRoom(bRegistry, path, "B", ["A"], clock);
        clock.Now = clock.Now.AddSeconds(4);
        await receiver.ExchangeAsync(false);
        Assert.Equal(DateTimeOffset.UnixEpoch, Assert.Single(b.Read().Targets).Track.UpdatedAtUtc);
        File.WriteAllText(FileA, "{");
        Assert.Equal(1, await receiver.ExchangeAsync(false));
        File.Delete(FileA);
        clock.Now = clock.Now.AddSeconds(3);
        Publish(b);
        Assert.Equal(1, await receiver.ExchangeAsync(false));
        Assert.Equal(OriginConfidence.Own, Assert.Single(b.Read().Targets).Confidence);
        Assert.Equal(1, b.Read().MissingPeers);
    }

    [Fact]
    public async Task IndependentPeersWithSameCallsignCannotImpersonateAnotherPeer()
    {
        var p = new TrafficPicture(out var pRegistry, clock);
        Publish(p);
        var receiver = new MultiplayerRoom(pRegistry, path, "B", ["A", "C"], clock);
        var sender = new TrafficPicture(out var senderRegistry, clock);
        Publish(sender);
        await new MultiplayerRoom(senderRegistry, path, "A", ["B"], clock).ExchangeAsync(true);
        File.Copy(FileA, Path.Combine(path,"atcx-C.json"));
        Assert.Equal(1, await receiver.ExchangeAsync(false));
        Assert.Equal(2, p.Read().Targets.Count);
        var second = new TrafficPicture(out var secondRegistry, clock);
        Publish(second);
        await new MultiplayerRoom(secondRegistry, path, "C", ["B"], clock).ExchangeAsync(true);
        Assert.Equal(0, await receiver.ExchangeAsync(false));
        Assert.Equal(3, p.Read().Targets.Count);
        Assert.Throws<ArgumentException>(() => new MultiplayerRoom(pRegistry, path, "B", ["../A"], clock));
    }
}
