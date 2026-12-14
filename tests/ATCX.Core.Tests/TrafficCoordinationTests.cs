using ATCX.Core.Acc;
using Xunit;

namespace ATCX.Core.Tests;

/// <summary>All positions, frequencies, sectors and provider data below are synthetic training fixtures.</summary>
public class TrafficCoordinationTests
{
    private static readonly DateTimeOffset Now = DateTimeOffset.UnixEpoch;
    private static AccRadarTrack Nearby(uint id) =>
        SimConnectAccTrackAdapter.FromNearbyAircraft(id, "CCA1234", 1, 1 + id * .01, 18000, 260, 90, Now);

    private static AccRadarAutomationMonitor Monitor() =>
        new(new AccSectorDirectory([new AccSector("TRAIN", "Training", "SIM", "TRAIN-ONLY",
            AccAltitudeBand.High, 10000, 30000, [new(0,0), new(0,2), new(2,2), new(2,0)])]));

    [Theory]
    [InlineData(AccTrafficSource.AiAircraft)]
    [InlineData(AccTrafficSource.MultiplayerAircraft)]
    public void AttributionRequiresFreshExplicitObjectLink(AccTrafficSource source)
    {
        var target = Nearby(1);
        var evidence = new TrafficEvidence(target.TrackId, target.Callsign, source, "test", Now);
        Assert.Equal(AccTrafficSource.UnclassifiedAircraft, target.Source);
        Assert.Equal(source, Assert.Single(TrafficAttribution.Resolve([target], [evidence], Now)).Source);
        foreach (var bad in new[] { evidence with { TrackId = "SIM-2" }, evidence with { Callsign = "OTHER" },
            evidence with { Provider = "" }, evidence with { ObservedAt = Now.AddSeconds(-7) },
            evidence with { ObservedAt = Now.AddSeconds(1) }, evidence with { Source = AccTrafficSource.OwnAircraft } })
            Assert.Equal(target, Assert.Single(TrafficAttribution.Resolve([target], [bad], Now)));
    }

    [Fact]
    public void DisagreementRemainsUnclassifiedAndExpiredOrDuplicateTargetsAreRemoved()
    {
        var target = Nearby(1);
        var ai = new TrafficEvidence(target.TrackId, target.Callsign, AccTrafficSource.AiAircraft, "test", Now);
        var player = ai with { Source = AccTrafficSource.MultiplayerAircraft, Provider = "other" };
        var observed = TrafficAttribution.Resolve([target, target with { UpdatedAtUtc = Now.AddSeconds(-1) },
            Nearby(2) with { UpdatedAtUtc = Now.AddSeconds(-7) }], [ai, player], Now);
        Assert.Equal(target, Assert.Single(observed));
    }

    [Fact]
    public void EqualCallsignsAreDistinctEvenWhenTracksReorderOrRename()
    {
        var monitor = Monitor();
        var a = Nearby(1);
        var b = Nearby(2);
        var c = Nearby(3);
        var initial = monitor.Evaluate([a, b, c]);
        Assert.Equal(3, initial.Conflicts.Count);
        Assert.Equal(3, initial.ConflictEvents!.Select(x => x.Id).Distinct().Count());
        var next = monitor.Evaluate([c, b, a with { Callsign = "OTHER" }]);
        Assert.All(next.ConflictEvents!, x => Assert.Equal(AccConflictPhase.Active, x.Phase));
        Assert.Equal(3, next.HandoffWorkflows!.Count);
        Assert.True(monitor.TrySetHandoffStatus("OTHER", AccHandoffStatus.Accepted, Now));
    }

    [Fact]
    public void RequiresTrackSelectorForAmbiguousHandoffAndRemovesGoneAircraft()
    {
        var monitor = Monitor();
        var a = Nearby(1);
        var b = Nearby(2);
        monitor.Evaluate([a, b]);
        Assert.False(monitor.TrySetHandoffStatus("CCA1234", AccHandoffStatus.Accepted, Now));
        Assert.False(monitor.TrySetHandoffStatus("#SIM-1", AccHandoffStatus.Pending, Now));
        Assert.False(monitor.TrySetHandoffStatus("#SIM-1", AccHandoffStatus.Accepted, Now.AddSeconds(-1)));
        Assert.True(monitor.TrySetHandoffStatus("#SIM-1", AccHandoffStatus.Accepted, Now));
        Assert.False(monitor.TrySetHandoffStatus("#SIM-2", AccHandoffStatus.Completed, Now));
        var remaining = Assert.Single(monitor.Evaluate([b]).HandoffWorkflows!);
        Assert.Equal(AccHandoffStatus.Pending, remaining.Status);
        Assert.False(monitor.TrySetHandoffStatus("#SIM-1", AccHandoffStatus.Completed, Now));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    public void RelativeVerticalRateUsesMinutesWithoutExtraConversion(double turnRate)
    {
        var a = new AccAircraftTrack("A", new(0, 0), 18000, 300, 90,
            VerticalSpeedFpm: 1000, TurnRateDegreesPerMinute: turnRate);
        var b = new AccAircraftTrack("B", new(0, 10.0 / 60), 20000, 300, 270, VerticalSpeedFpm: -1000);
        var detector = new AccConflictDetector();
        Assert.True(detector.TryCalculateCpa(a, b, out var cpa));
        Assert.InRange(cpa.TimeMinutes, .99, 1.01);
        Assert.InRange(cpa.VerticalFeet, 0, 20);
        Assert.Equal(cpa.VerticalFeet, Assert.Single(detector.Detect([a,b])).PredictedVerticalFeet);
    }
}
