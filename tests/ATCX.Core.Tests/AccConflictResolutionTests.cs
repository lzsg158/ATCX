using ATCX.Core.Acc;
using Xunit;

namespace ATCX.Core.Tests;

// Synthetic traffic and training thresholds; no simulator or live provider is exercised here.
public sealed class AccConflictResolutionTests
{
    private static readonly DateTimeOffset Now = DateTimeOffset.UnixEpoch.AddDays(1);
    private static AccRadarTrack Own => SimConnectAccTrackAdapter
        .FromOwnAircraft(0, 0, 30000, 280, 90, Now, "CCA1234") with { GroundSpeedKnots = 300 };
    private static AccRadarTrack Other => SimConnectAccTrackAdapter
        .FromNearbyAircraft(1, "CCA1234", 0, 40.0 / 60, 30000, 300, 270, Now);
    private static AccRadarAutomationMonitor Monitor(AccConflictDetector? detector = null) =>
        new(new AccSectorDirectory([new("TEST", "Synthetic", "SIM", "TEST",
            AccAltitudeBand.High, 0, 45000, [new(-2, -2), new(-2, 2), new(2, 2), new(2, -2)])]), detector);

    private static AccResolutionReview Evaluate(AccRadarAutomationMonitor monitor,
        IReadOnlyList<AccRadarTrack>? tracks, DateTimeOffset? now = null)
    {
        monitor.Evaluate(tracks, now ?? Now);
        return Assert.IsType<AccResolutionReview>(monitor.Resolution);
    }

    [Theory]
    [InlineData(AccTrafficSource.UnclassifiedAircraft)]
    [InlineData(AccTrafficSource.AiAircraft)]
    [InlineData(AccTrafficSource.MultiplayerAircraft)]
    [InlineData(AccTrafficSource.TrainingTarget)]
    public void IdenticalCallsignsUseStableIdsAndReviewNeverIssuesClearance(AccTrafficSource source)
    {
        var monitor = Monitor();
        var other = Other with { Source = source };
        var plan = Evaluate(monitor, [Own, other]);
        Assert.Equal(AccResolutionStatus.CandidateForReview, plan.Status);
        Assert.True(plan.RequiresControllerApproval);
        Assert.Equal(Own.TrackId, plan.OwnTrackId);
        Assert.Equal(other.TrackId, plan.OtherTrackId);
        Assert.Contains("非许可", plan.Prompt);
        Assert.Equal(110, plan.ModelTrackDegrees);
        Assert.InRange(plan.Before!.Value.TimeMinutes, 3.99, 4.01);
        Assert.True(plan.Before.Value.HorizontalNm < 0.1);
        Assert.True(plan.After!.Value.HorizontalNm > 6);
        Assert.Equal(1, plan.CheckedTrafficCount);
        Assert.Equal(plan, Evaluate(monitor, [other, Own]));
        Assert.Equal(90, Own.TrackDegrees);
        Assert.All(monitor.Evaluate([Own, other], Now).HandoffWorkflows!,
            h => Assert.Equal(AccHandoffStatus.Pending, h.Status));
    }

    [Fact]
    public void ThirdAircraftVetoesFirstCandidateAndNoFallbackIsInvented()
    {
        var monitor = Monitor();
        // Stationary synthetic traffic lies on each model track, outside the original conflict.
        var right = SimConnectAccTrackAdapter.FromAiAircraft("R", "BLOCK", -8.55 / 60, 23.49 / 60,
            30000, 0, 0, Now);
        var left = right with { TrackId = "L", Position = new(8.55 / 60, 23.49 / 60) };
        var alternate = Evaluate(monitor, [Own, Other, right]);
        Assert.Equal(70, alternate.ModelTrackDegrees);
        Assert.Equal(2, alternate.CheckedTrafficCount);
        var blocked = Evaluate(monitor, [Own, Other, right, left]);
        Assert.Equal(AccResolutionStatus.ManualReview, blocked.Status);
        Assert.Null(blocked.ModelTrackDegrees);
        Assert.False(monitor.IsCurrentForReview(alternate, Now));
        Assert.False(monitor.IsCurrentForReview(blocked, Now));
    }

    [Fact]
    public void MissingBlockerDoesNotReopenTheOriginalOptionBeforeExpiry()
    {
        var monitor = Monitor();
        var blocker = SimConnectAccTrackAdapter.FromAiAircraft("R", "BLOCK", -8.55 / 60, 23.49 / 60,
            30000, 0, 0, Now);
        var original = Evaluate(monitor, [Own, Other, blocker]);
        Assert.Equal(70, original.ModelTrackDegrees);
        var incomplete = monitor.Evaluate([Own, Other], Now.AddSeconds(1));
        Assert.Equal(AccResolutionStatus.Unavailable, monitor.Resolution!.Status);
        Assert.Empty(incomplete.ControlAdvisories!);
        Assert.False(monitor.IsCurrentForReview(original, Now.AddSeconds(1)));
        var time = Now.AddSeconds(7);
        var resumed = Evaluate(monitor, [Own with { UpdatedAtUtc = time }, Other with { UpdatedAtUtc = time }], time);
        Assert.Equal(110, resumed.ModelTrackDegrees);
    }

    [Fact]
    public void StaleOrMalformedDataAlsoSuppressesGenericControllerPrompts()
    {
        var monitor = Monitor();
        Assert.NotEmpty(monitor.Evaluate([Own, Other], Now).ControlAdvisories!);
        Assert.Empty(monitor.Evaluate([Own, Other], Now.AddSeconds(7)).ControlAdvisories!);
        var time = Now.AddSeconds(8);
        var current = Own with { UpdatedAtUtc = time };
        var nearby = Other with { UpdatedAtUtc = time };
        Assert.Empty(monitor.Evaluate([current, nearby, nearby with { TrackId = "" }], time).ControlAdvisories!);
        Assert.NotEmpty(monitor.Evaluate([current, nearby], time).ControlAdvisories!);
    }

    [Fact]
    public void NewlyArrivingOrVerticallyConvergingTrafficCannotBeIgnored()
    {
        var monitor = Monitor();
        var high = SimConnectAccTrackAdapter.FromAiAircraft("HIGH", "HIGH", -8.55 / 60, 23.49 / 60,
            35000, 0, 0, Now);
        Assert.Equal(110, Evaluate(monitor, [Own, Other, high]).ModelTrackDegrees);
        var descent = high with { VerticalSpeedFpm = -1000, UpdatedAtUtc = Now.AddSeconds(1) };
        var changed = Evaluate(monitor, [Own, Other, descent], Now.AddSeconds(1));
        Assert.Equal(70, changed.ModelTrackDegrees);
    }

    [Fact]
    public void OnlyTheExactCurrentResultRemainsEligibleUntilTheOldestTrackExpires()
    {
        var monitor = Monitor();
        var review = Evaluate(monitor, [Own, Other with { UpdatedAtUtc = Now.AddSeconds(-3) }]);
        Assert.Equal(Now.AddSeconds(-3), review.OldestObservationUtc);
        Assert.False(monitor.IsCurrentForReview(review with { ModelTrackDegrees = 90 }, Now));
        Assert.False(monitor.IsCurrentForReview(review, Now.AddTicks(-1)));
        Assert.True(monitor.IsCurrentForReview(review, Now.AddSeconds(3)));
        Assert.False(monitor.IsCurrentForReview(review, Now.AddSeconds(3).AddTicks(1)));
        Assert.False(Monitor().IsCurrentForReview(review, Now));
        var empty = monitor.Evaluate([Own], Now.AddSeconds(1));
        Assert.Empty(empty.ControlAdvisories!); // even while the old lifecycle still has hysteresis
        Assert.False(monitor.IsCurrentForReview(review, Now.AddSeconds(1)));
        Assert.Equal(AccResolutionStatus.Unavailable, monitor.Resolution!.Status);
        Assert.Equal(AccResolutionStatus.CandidateForReview,
            Evaluate(monitor, [Own, Other], Now.AddSeconds(2)).Status);
    }

    [Fact]
    public void StaleMissingInvalidOrAmbiguousEvidenceExplicitlyDegradesInsteadOfClearing()
    {
        IReadOnlyList<AccRadarTrack>?[] bad =
        [
            null, [], [Own], [Other], [Other, Other with { TrackId = "B" }],
            [Own, Other, Other with { TrackId = "sim-1" }], [Own, Other with { Source = AccTrafficSource.OwnAircraft }],
            [Own, Other with { TrackId = "" }], [Own, Other with { Source = (AccTrafficSource)999 }],
            [Own, Other with { UpdatedAtUtc = Now.AddSeconds(-6).AddTicks(-1) }],
            [Own, Other with { UpdatedAtUtc = Now.AddTicks(1) }],
            [Own with { GroundSpeedKnots = null }, Other], [Own, Other with { GroundSpeedKnots = -1 }],
            [Own, Other with { TrackDegrees = double.NaN }], [Own, Other with { AltitudeFeet = double.NaN }],
            [Own, Other, Other with { TrackId = "BROKEN", Position = new(100, 0) }]
        ];
        foreach (var tracks in bad)
        {
            var monitor = Monitor();
            var result = Evaluate(monitor, tracks);
            Assert.Equal(AccResolutionStatus.Unavailable, result.Status);
            Assert.Contains("暂停", result.Prompt);
            Assert.Null(result.ModelTrackDegrees);
            Assert.False(monitor.IsCurrentForReview(result, Now));
        }
    }

    [Fact]
    public void ReorderedDuplicateAndConflictingReportsRecheckBeforeResuming()
    {
        var monitor = Monitor();
        var initial = Evaluate(monitor, [Own, Other]);
        Assert.Equal(initial, Evaluate(monitor, [Other, Own]));
        Assert.Equal(AccResolutionStatus.Unavailable,
            Evaluate(monitor, [Own, Other with { UpdatedAtUtc = Now.AddSeconds(-1) }]).Status);
        Assert.Equal(AccResolutionStatus.Unavailable,
            Evaluate(monitor, [Own, Other with { AltitudeFeet = 33000 }]).Status);
        Assert.Equal(AccResolutionStatus.Unavailable,
            Evaluate(monitor, [Own, Other], Now.AddSeconds(-1)).Status);
        var time = Now.AddSeconds(7);
        var recovered = Evaluate(monitor, [Own with { UpdatedAtUtc = time },
            Other with { UpdatedAtUtc = time, AltitudeFeet = 33000 }], time);
        Assert.Equal(AccResolutionStatus.Monitoring, recovered.Status);
        Assert.Null(recovered.ModelTrackDegrees);
        Assert.False(monitor.IsCurrentForReview(initial, time));
    }

    [Fact]
    public void DetectorHorizonCurrentIncursionAndTurnAreRespected()
    {
        Assert.Equal(AccResolutionStatus.Monitoring,
            Evaluate(Monitor(new AccConflictDetector(5, 1000, 2)), [Own, Other]).Status);
        Assert.Equal(AccResolutionStatus.ManualReview,
            Evaluate(Monitor(), [Own, Other with { Position = new(0, .01) }]).Status);
        var monitor = Monitor();
        Evaluate(monitor, [Own, Other]);
        var turn = Evaluate(monitor, [Own with { TrackDegrees = 91, UpdatedAtUtc = Now.AddSeconds(1) }, Other],
            Now.AddSeconds(1));
        Assert.Null(turn.ModelTrackDegrees);
    }

    [Fact]
    public void HorizontalCpaAloneCannotDismissAPotentialVerticalCrossing()
    {
        var result = Evaluate(Monitor(), [Own, Other with { Position = new(0, .01),
            TrackDegrees = 90, AltitudeFeet = 33000, VerticalSpeedFpm = -1000 }]);
        Assert.Equal(AccResolutionStatus.ManualReview, result.Status);
        Assert.Null(result.ModelTrackDegrees);
    }
}
