using ATCX.Core.Acc;
using ATCX.Core.Traffic;
using Xunit;
using System.Runtime.CompilerServices;

namespace ATCX.Core.Tests;

public sealed class TrafficProPressureTests
{
    private sealed class Clock : TimeProvider
    {
        public DateTimeOffset Now = DateTimeOffset.UnixEpoch;
        public override DateTimeOffset GetUtcNow() => Now;
    }

    private readonly Clock clock = new();
    private TrafficSample Row(uint id, bool ai = false, string name = "CCA1234") =>
        new(SimConnectAccTrackAdapter.FromNearbyAircraft(id, name, 1, id % 100 / 100d, 12000, 250, 90, clock.Now, 0)
            with { Source = ai ? AccTrafficSource.UnclassifiedAircraft : AccTrafficSource.MultiplayerAircraft })
            { AiTrafficState = ai ? "enroute" : null };

    [Fact]
    public void ConcurrentSourcesWithOverlappingIdsAnd4096Targets()
    {
        var p = new TrafficPicture(out var registry, clock);
        var session = p.OpenSimConnectSession();
        Parallel.For(0, 8, i =>
        {
            var batch = Enumerable.Range(1, 512).Select(id => Row((uint)id, i == 0)).ToArray();
            if (i == 0) session.ReplaceNearby(clock.Now, batch);
            else Assert.True(p.TryReplaceProvider(registry.Register($"network-{i}",
                AccTrafficSource.MultiplayerAircraft, TrafficAccess.Positions), clock.Now, batch));
            Assert.Equal(0, p.Read().Targets.Count % 512);
        });
        var all = p.Read();
        Assert.Equal(4096, all.Targets.Select(x => x.Track.TrackId).Distinct().Count());
        Assert.Equal(512, all.Targets.Count(x => x.Track.Source == AccTrafficSource.AiAircraft));
        Assert.Equal(3584, all.Targets.Count(x => x.Track.Source == AccTrafficSource.MultiplayerAircraft));
        session.Disconnect();
        Assert.Equal(3584, p.Read().Targets.Count);
        Assert.Equal(4096, all.Targets.Count);
    }

    [Fact]
    public void ReusedObjectNumbersAcross100ReconnectsRejectRacingLateCallbacks()
    {
        var p = new TrafficPicture(out var registry, clock);
        var online = registry.Register("online", AccTrafficSource.MultiplayerAircraft, TrafficAccess.Positions);
        var old = p.OpenSimConnectSession();
        for (int i = 0; i < 100; i++)
        {
            clock.Now = clock.Now.AddSeconds(1);
            var next = p.OpenSimConnectSession();
            clock.Now = clock.Now.AddMilliseconds(1);
            Parallel.Invoke(
                () => next.ReplaceNearby(clock.Now, [Row(1, true, $"LIVE{i}")]),
                () => old.ReplaceNearby(clock.Now, [Row(1, true, "LATE")]),
                () => old.Disconnect(),
                () => Assert.True(p.TryReplaceProvider(online, clock.Now, [Row(1)])));
            var snapshot = p.Read();
            Assert.Equal(2, snapshot.Targets.Count);
            Assert.Contains(snapshot.RadarTracks, t => t.Callsign == $"LIVE{i}");
            old = next;
        }
    }

    [Fact]
    public void EightSimulatedHoursOfChurnReleaseOldFramesAndHistory()
    {
        var p = new TrafficPicture(out var registry, clock);
        var peer = registry.Register("peer", AccTrafficSource.MultiplayerAircraft, TrafficAccess.Positions);
        var prior = Seed(p);
        for (uint i = 1; i <= 14400; i++)
        {
            clock.Now = clock.Now.AddSeconds(2);
            p.ReplaceNearby(clock.Now, [Row(i, true), Row(i + 20000, true)]);
            Assert.True(p.TryReplaceProvider(peer, clock.Now, [Row(i)]));
            if (i % 60 != 0) continue;
            var frame = p.Read();
            Assert.Equal(3, frame.Targets.Count);
            Assert.InRange(frame.Inactive.Count, 0, 90);
        }
        clock.Now = clock.Now.AddMinutes(2);
        var final = p.Read();
        Assert.Empty(final.Targets);
        Assert.Empty(final.Inactive);
        GC.Collect();
        Assert.False(prior.IsAlive);
        GC.KeepAlive(p);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private WeakReference Seed(TrafficPicture p)
    {
        var first = Row(1, true, new string('Z', 30));
        p.ReplaceNearby(clock.Now, [first]);
        return new WeakReference(p.Read().Targets[0].Track.Callsign);
    }
}
