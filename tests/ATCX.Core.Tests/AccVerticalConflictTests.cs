using ATCX.Core.Acc;
using Xunit;

namespace ATCX.Core.Tests;

// Entirely synthetic motion and coverage, not live MSFS telemetry or operational minima.
public sealed class AccVerticalConflictTests
{
    private static readonly DateTimeOffset Now = DateTimeOffset.UnixEpoch.AddDays(2);
    private static AccRadarTrack Own => SimConnectAccTrackAdapter.FromOwnAircraft(
        0, 0, 30000, 250, 90, Now, "CCA1234", verticalSpeedFpm: -3000) with { GroundSpeedKnots = 300 };
    private static AccRadarTrack Other => SimConnectAccTrackAdapter.FromNearbyAircraft(
        7, "CCA1234", 0, 40d / 60, 20000, 300, 270, Now, verticalSpeedFpm: 0);
    private static AccTrafficCoverage Full => new("synthetic", 1, 1, Now, true, true, ["MSFS-USER-AIRCRAFT", "SIM-7"]);
    private static AccRadarAutomationMonitor Monitor(AccConflictDetector? detector = null) =>
        new(new AccSectorDirectory([]), detector);

    [Theory]
    [InlineData(20000, -3000, 11d / 3)] // vertical window closes before horizontal CPA
    [InlineData(16000, -3000, 13d / 3)] // opens after CPA
    [InlineData(40000, 3000, 11d / 3)]  // climbing instead of descending
    public void SimultaneousProximitySurvivesSeparatedHorizontalCpa(double altitude, double vs, double at)
    {
        var monitor = Monitor();
        var snapshot = monitor.Evaluate([Own with { VerticalSpeedFpm = vs }, Other with { AltitudeFeet = altitude }], Now, Full);
        var alert = Assert.Single(snapshot.Conflicts);
        Assert.True(alert.PredictedVerticalFeet > 1500);
        Assert.InRange(alert.TimeToClosestPointMinutes!.Value, 3.99, 4.01);
        var overlap = Assert.IsType<CpaResult>(alert.VerticalOverlap);
        Assert.Equal(at, overlap.TimeMinutes, 6);
        Assert.InRange(overlap.HorizontalNm, 3.2, 3.5);
        Assert.Equal(1000, overlap.VerticalFeet, 6);
        Assert.Equal(AccAlertLevel.Caution, Assert.Single(snapshot.ConflictEvents!).Level);
        Assert.True(Assert.Single(snapshot.ControlAdvisories!).RequiresControllerApproval);
        Assert.Equal(AccResolutionStatus.ManualReview, monitor.Resolution!.Status);
        Assert.Null(monitor.Resolution.ModelTrackDegrees);
        Assert.Contains("垂直交叉", monitor.Resolution.Prompt);
    }

    [Fact]
    public void IndependentMinimaOutsideEachOthersWindowsDoNotProduceAnOverlap()
    {
        Assert.Empty(Monitor().Evaluate([Own, Other with { AltitudeFeet = 24000 }], Now, Full).Conflicts);
        Assert.Empty(Monitor(new(3, 1000, 10)).Evaluate([Own, Other], Now, Full).Conflicts);
        Assert.Empty(Monitor(new(5, 1000, 3)).Evaluate([Own, Other], Now, Full).Conflicts);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(30)]
    public void ParallelTracksDetectVerticalEntryAtNonIntegralHorizonEvenOnTurns(double turnRate)
    {
        var detector = new AccConflictDetector(5, 600, 1.02);
        var own = new AccAircraftTrack("A", new(0, 0), 30000, 300, 90,
            VerticalSpeedFpm: -500, TurnRateDegreesPerMinute: turnRate);
        var other = own with { Callsign = "B", Position = new(0, .025), AltitudeFeet = 28380, VerticalSpeedFpm = 500 };
        var overlap = Assert.IsType<CpaResult>(Assert.Single(detector.Detect([own, other])).VerticalOverlap);
        Assert.Equal(1.02, overlap.TimeMinutes, 6);
        Assert.Equal(600, overlap.VerticalFeet, 6);
        Assert.Empty(detector.Detect([own, other with { AltitudeFeet = 28379 }]));
    }

    [Fact]
    public void IncompleteInvalidAndUntrustedEvidenceKeepsVisibleCrossingButNeverAModel()
    {
        AccTrafficCoverage?[] degraded = [null, Full with { IsComplete = false }, Full with { IsTrusted = false },
            Full with { ExpectedTrackIds = ["MSFS-USER-AIRCRAFT", "SIM-7", "MISSING"] },
            Full with { CapturedAtUtc = Now.AddSeconds(-7) }];
        foreach (var coverage in degraded)
        {
            var monitor = Monitor();
            var snapshot = monitor.Evaluate([Own, Other], Now, coverage);
            Assert.NotNull(Assert.Single(snapshot.Conflicts).VerticalOverlap);
            Assert.Empty(snapshot.ControlAdvisories!);
            Assert.Equal(AccResolutionStatus.Unavailable, monitor.Resolution!.Status);
            Assert.Null(monitor.Resolution.ModelTrackDegrees);
        }
        // Even a misleading two-ID manifest cannot authorize a filtered pair.
        var malformed = Monitor();
        var observed = malformed.Evaluate([null!, Own, Other], Now, Full);
        Assert.NotNull(Assert.Single(observed.Conflicts).VerticalOverlap);
        Assert.Empty(observed.ControlAdvisories!);
        Assert.Equal(AccResolutionStatus.Unavailable, malformed.Resolution!.Status);
    }

    [Fact]
    public void MissingRateIsNotLevelFlightAndRetainsOnlyCurrentProximity()
    {
        var unknown = SimConnectAccTrackAdapter.FromNearbyAircraft(7, "CCA1234", 0, .02, 30000, 300, 270, Now);
        Assert.Null(unknown.VerticalSpeedFpm);
        var monitor = Monitor();
        var snapshot = monitor.Evaluate([Own, unknown], Now, Full);
        var observation = Assert.Single(snapshot.Conflicts);
        Assert.Null(observation.VerticalOverlap);
        Assert.Null(observation.PredictedVerticalFeet);
        Assert.Empty(snapshot.ControlAdvisories!);
        Assert.Equal(AccResolutionStatus.Unavailable, monitor.Resolution!.Status);
        Assert.Null(monitor.Resolution.ModelTrackDegrees);
    }

    [Fact]
    public void RecoveryUsesVerifiedMotionOnlyAndReplayRemovesReviewNotObservation()
    {
        var monitor = Monitor();
        monitor.Evaluate([Own with { TrackDegrees = 85 }, Other], Now);
        var next = Now.AddSeconds(1);
        AccRadarTrack[] actual = [Own with { UpdatedAtUtc = next }, Other with { UpdatedAtUtc = next }];
        var proof = Full with { CapturedAtUtc = next };
        var recovered = monitor.Evaluate(actual, next, proof);
        Assert.NotNull(Assert.Single(recovered.Conflicts).VerticalOverlap);
        Assert.NotEmpty(recovered.ControlAdvisories!);
        Assert.Equal(AccResolutionStatus.ManualReview, monitor.Resolution!.Status);
        var replayed = monitor.Evaluate(actual, next, proof);
        Assert.NotNull(Assert.Single(replayed.Conflicts).VerticalOverlap);
        Assert.Empty(replayed.ControlAdvisories!);
        Assert.Equal(AccResolutionStatus.Unavailable, monitor.Resolution!.Status);
    }

    [Fact]
    public void UnknownVerticalMotionOfDistantThirdTrackRevokesAnOtherwiseValidModel()
    {
        var monitor = Monitor();
        var level = Own with { VerticalSpeedFpm = 0 };
        var sameAltitude = Other with { AltitudeFeet = 30000 };
        monitor.Evaluate([level, sameAltitude], Now, Full);
        var candidate = monitor.Resolution;
        Assert.True(monitor.IsCurrentForReview(candidate, Now));
        var third = SimConnectAccTrackAdapter.FromAiAircraft("T", "SYN", 5, 5, 15000, 0, 0, Now);
        var snapshot = monitor.Evaluate([level, sameAltitude, third], Now, Full with
            { Sequence = 2, ExpectedTrackIds = ["MSFS-USER-AIRCRAFT", "SIM-7", "T"] });
        Assert.NotNull(Assert.Single(snapshot.Conflicts).VerticalOverlap);
        Assert.Empty(snapshot.ControlAdvisories!);
        Assert.Null(monitor.Resolution!.ModelTrackDegrees);
        Assert.False(monitor.IsCurrentForReview(candidate, Now));
    }
}
