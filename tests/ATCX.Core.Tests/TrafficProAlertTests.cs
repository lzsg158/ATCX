using ATCX.Core.Acc;
using ATCX.Core.Domain;
using ATCX.Core.Traffic;
using Xunit;

namespace ATCX.Core.Tests;

public sealed class TrafficProAlertTests
{
    private sealed class Clock : TimeProvider
    {
        public DateTimeOffset Now = DateTimeOffset.UnixEpoch;
        public override DateTimeOffset GetUtcNow() => Now;
    }

    private sealed class Frozen(TrafficSnapshot snapshot) : ITrafficPicture
    {
        public TrafficSnapshot Read() => snapshot;
    }

    private readonly Clock clock = new();
    private readonly TrafficPicture picture;
    private readonly TrafficRegistry registry;
    private readonly TrafficPicture.SimConnectSession session;
    public TrafficProAlertTests()
    {
        picture = new(out registry, clock);
        session = picture.OpenSimConnectSession();
        session.PublishOwn(SimConnectAccTrackAdapter.FromOwnAircraft(0, 0, 12000, 220, 90,
            clock.Now, "OWN", 0) with { GroundSpeedKnots = 250 });
    }

    private SeatTraffic View() => SeatTraffic.Read(picture, ControllerPosition.Center, clock.Now);
    private TrafficSample Ai(double lon = .3, double altitude = 12000, double speed = 250, uint id = 1) =>
        new(SimConnectAccTrackAdapter.FromNearbyAircraft(id, $"A{id}", 0, lon, altitude, speed, 270,
            clock.Now, 0)) { AiTrafficState = "enroute" };

    [Fact]
    public void MixedPairAndOwnshipUseExistingCpaWithSeparateIds()
    {
        session.ReplaceNearby(clock.Now, [Ai()]);
        var other = Ai(-.3).Track with { TrackDegrees = 90, Source = AccTrafficSource.MultiplayerAircraft };
        var network = registry.Register("network", AccTrafficSource.MultiplayerAircraft, TrafficAccess.Positions);
        Assert.True(picture.TryReplaceProvider(network, clock.Now, [new(other)]));
        var seat = View();
        Assert.Contains(seat.Alerts, a => a.CallsignA == "A1" && a.CallsignB == "A1" && a.TrackIdA != a.TrackIdB);
        Assert.Contains("预计冲突", seat.Describe(Language.ChineseMandarin));
        Assert.Contains("Predicted conflict", seat.Describe(Language.InternationalEnglish));
    }

    [Fact]
    public void ProximityDisappearsImmediatelyOnWithdrawalOrExpiryEvenForFrozenSnapshots()
    {
        session.ReplaceNearby(clock.Now, [Ai(.02)]);
        Assert.Contains("接近提示", View().Describe(Language.ChineseMandarin));
        var frozen = new Frozen(picture.Read());
        clock.Now = clock.Now.AddSeconds(1);
        session.ReplaceNearby(clock.Now, []);
        Assert.Empty(View().Alerts);
        clock.Now = clock.Now.AddSeconds(6);
        var old = SeatTraffic.Read(frozen, ControllerPosition.Tower, clock.Now);
        Assert.True(old.Degraded);
        Assert.Empty(old.Alerts);
    }

    [Theory]
    [InlineData(.02, 12000, 250)]
    [InlineData(.3, 13000, 250)]
    [InlineData(.3, 12000, 500)]
    public void PositionAltitudeOrSpeedJumpRequiresNewConsistentObservation(double lon, double altitude, double speed)
    {
        session.ReplaceNearby(clock.Now, [Ai()]);
        clock.Now = clock.Now.AddSeconds(1);
        session.ReplaceNearby(clock.Now, [Ai(lon, altitude, speed)]);
        Assert.True(View().Degraded);
        Assert.Empty(View().Alerts);
        clock.Now = clock.Now.AddSeconds(1);
        session.ReplaceNearby(clock.Now, [Ai(lon, altitude, speed)]);
        Assert.False(View().Degraded);
    }

    [Fact]
    public void UnknownOrConflictingSourcesRemainVisibleWithoutDefinitiveWarnings()
    {
        session.ReplaceNearby(clock.Now, [Ai() with { AiTrafficState = "unrecognized" }]);
        Assert.Equal(1, View().Observed);
        Assert.Empty(View().Alerts);
        Assert.True(View().Degraded);
        clock.Now = clock.Now.AddSeconds(1);
        session.ReplaceNearby(clock.Now, [Ai()]);
        var provider = registry.Register("online", AccTrafficSource.MultiplayerAircraft, TrafficAccess.Evidence);
        Assert.True(picture.TryPublishEvidence(provider, session.Capture(provider, "SIM-1"),
            new("SIM-1", "A1", AccTrafficSource.MultiplayerAircraft, "online", clock.Now)));
        Assert.True(View().Degraded);
        Assert.Empty(View().Alerts);
    }

    [Fact]
    public void HighDensityBoundsPredictionAndDisclosesOmittedTraffic()
    {
        session.ReplaceNearby(clock.Now, Enumerable.Range(1, 1024)
            .Select(i => Ai(i / 1000d, id: (uint)i)).ToArray());
        var seat = View();
        Assert.True(seat.Degraded);
        Assert.Equal(1024, seat.Observed);
        Assert.Equal(SeatTraffic.MaxPredictionTracks, seat.Tracks.Count);
        Assert.Contains(seat.Tracks, t => t.TrackId == "SIM-1");
        Assert.Equal(1025 - seat.Tracks.Count, seat.Excluded);
    }
}
