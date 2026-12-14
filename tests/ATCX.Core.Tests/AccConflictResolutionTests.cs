using ATCX.Core.Acc;
using Xunit;

namespace ATCX.Core.Tests;

// Synthetic traffic and training thresholds; no simulator or live provider is exercised here.
public sealed class AccConflictResolutionTests
{
    private static readonly DateTimeOffset Now = DateTimeOffset.UnixEpoch.AddDays(1);
    private static AccRadarTrack Own => SimConnectAccTrackAdapter
        .FromOwnAircraft(0, 0, 30000, 280, 90, Now, "CCA1234", verticalSpeedFpm: 0) with { GroundSpeedKnots = 300 };
    private static AccRadarTrack Other => SimConnectAccTrackAdapter
        .FromNearbyAircraft(1, "CCA1234", 0, 40.0 / 60, 30000, 300, 270, Now, verticalSpeedFpm: 0);
    private static AccRadarAutomationMonitor Monitor(AccConflictDetector? detector = null) =>
        new(new AccSectorDirectory([new("TEST", "Synthetic", "SIM", "TEST",
            AccAltitudeBand.High, 0, 45000, [new(-2, -2), new(-2, 2), new(2, 2), new(2, -2)])]), detector);

    private long sequence;

    // Here the test itself is the full synthetic source. Production callers must supply
    // an independent upstream manifest, not compute it from the visible radar cache.
    private AccTrafficCoverage Coverage(DateTimeOffset at, params string[] ids) =>
        new("synthetic", 1, ++sequence, at, true, true, ids);

    private static AccRadarTrack[] Pair(DateTimeOffset at) =>
        [Own with { UpdatedAtUtc = at }, Other with { UpdatedAtUtc = at }];

    private AccResolutionReview Evaluate(AccRadarAutomationMonitor monitor,
        IReadOnlyList<AccRadarTrack>? tracks, DateTimeOffset? now = null)
    {
        monitor.Evaluate(tracks, now ?? Now, Coverage(now ?? Now, tracks?.Select(t => t.TrackId).ToArray() ?? []));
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
            30000, 0, 0, Now, verticalSpeedFpm: 0);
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
    public void PartialFirstFrameAndUnverifiedCoverageNeverOfferReviewEvenWhenPairIsFresh()
    {
        var full = Coverage(Now, Own.TrackId, Other.TrackId);
        AccTrafficCoverage?[] bad =
        [
            null, full with { IsComplete = false }, full with { IsTrusted = false },
            full with { Provider = " " }, full with { Generation = 0 }, full with { Sequence = 0 },
            full with { CapturedAtUtc = Now.AddSeconds(-7) }, full with { CapturedAtUtc = Now.AddTicks(1) },
            full with { CapturedAtUtc = Now.AddSeconds(-1) },
            full with { ExpectedTrackIds = [Own.TrackId, Other.TrackId, "MISSING"] },
            full with { ExpectedTrackIds = [Own.TrackId, "SWAPPED"] },
            full with { ExpectedTrackIds = [Own.TrackId, Own.TrackId] }
        ];
        foreach (var coverage in bad)
        {
            var monitor = Monitor();
            var result = monitor.Evaluate([Own, Other], Now, coverage);
            Assert.NotEmpty(result.Conflicts); // ordinary radar detection survives degradation
            Assert.Empty(result.ControlAdvisories!);
            Assert.Equal(AccResolutionStatus.Unavailable, monitor.Resolution!.Status);
            Assert.Contains("人工复核", monitor.Resolution.Prompt);
            Assert.Null(monitor.Resolution.ModelTrackDegrees);
            Assert.False(monitor.IsCurrentForReview(monitor.Resolution, Now));
        }
    }

    [Fact]
    public void MissingBlockerCannotReopenAnOptionByExpiringFromTheCache()
    {
        var monitor = Monitor();
        var blocker = SimConnectAccTrackAdapter.FromAiAircraft("R", "BLOCK", -8.55 / 60, 23.49 / 60,
            30000, 0, 0, Now, verticalSpeedFpm: 0);
        var original = Evaluate(monitor, [Own, Other, blocker]);
        Assert.Equal(70, original.ModelTrackDegrees);
        var time = Now.AddSeconds(1);
        Assert.Equal(AccResolutionStatus.Unavailable, Evaluate(monitor, Pair(time), time).Status);
        Assert.False(monitor.IsCurrentForReview(original, time));
        time = Now.AddSeconds(7);
        Assert.Empty(monitor.Evaluate(Pair(time), time).ControlAdvisories!);
        Assert.Null(monitor.Resolution!.ModelTrackDegrees);
        time = Now.AddSeconds(8);
        var stillMissing = Coverage(time, Own.TrackId, Other.TrackId, blocker.TrackId);
        Assert.Empty(monitor.Evaluate(Pair(time), time, stillMissing).ControlAdvisories!);
        Assert.Equal(AccResolutionStatus.Unavailable, monitor.Resolution!.Status);
        time = Now.AddSeconds(9);
        var resumed = Evaluate(monitor, Pair(time), time);
        Assert.Equal(110, resumed.ModelTrackDegrees);
        Assert.True(resumed.RequiresControllerApproval);
    }

    [Fact]
    public void DisconnectAndPartialReconnectRevokePriorReviewsAndRejectOldGeneration()
    {
        var monitor = Monitor();
        var initial = Evaluate(monitor, [Own, Other]);
        var time = Now.AddSeconds(1);
        var lost = monitor.Evaluate([], time);
        Assert.Empty(lost.ControlAdvisories!);
        Assert.False(monitor.IsCurrentForReview(initial, time));
        time = Now.AddSeconds(2);
        monitor.Evaluate([Own, Other], time, Coverage(time, Own.TrackId, Other.TrackId));
        Assert.Null(monitor.Resolution!.ModelTrackDegrees); // re-stamping cached tracks isn't recovery
        time = Now.AddSeconds(3);
        var partial = Coverage(time, Own.TrackId, Other.TrackId) with
            { Generation = 2, Sequence = 1, IsComplete = false };
        monitor.Evaluate(Pair(time), time, partial);
        Assert.Equal(AccResolutionStatus.Unavailable, monitor.Resolution!.Status);
        time = Now.AddSeconds(4);
        monitor.Evaluate(Pair(time), time, Coverage(time, Own.TrackId, Other.TrackId));
        Assert.Null(monitor.Resolution!.ModelTrackDegrees);
        time = Now.AddSeconds(5);
        var recovery = partial with { CapturedAtUtc = time, Sequence = 2, IsComplete = true };
        Assert.NotEmpty(monitor.Evaluate(Pair(time), time, recovery).ControlAdvisories!);
        var review = monitor.Resolution!;
        Assert.True(monitor.IsCurrentForReview(review, time));
        Assert.True(review.RequiresControllerApproval);
        monitor.Evaluate(Pair(time), time, recovery); // replay cannot refresh the lease
        Assert.False(monitor.IsCurrentForReview(review, time));
        Assert.Null(monitor.Resolution!.ModelTrackDegrees);
    }

    [Fact]
    public void RepeatedPartialPollsDoNotMoveTheRecoveryBoundaryPastFreshDelayedReports()
    {
        var monitor = Monitor();
        var initial = Evaluate(monitor, [Own, Other]);
        monitor.Evaluate([], Now.AddSeconds(1));
        monitor.Evaluate([Own], Now.AddSeconds(2));
        monitor.Evaluate([Other], Now.AddSeconds(3));
        var captured = Now.AddSeconds(2.5);
        var arrival = Now.AddSeconds(4);
        var proof = Coverage(captured, Own.TrackId, Other.TrackId);
        var result = monitor.Evaluate(Pair(captured), arrival, proof);
        Assert.NotEmpty(result.ControlAdvisories!);
        Assert.False(monitor.IsCurrentForReview(initial, arrival));
        Assert.True(monitor.IsCurrentForReview(monitor.Resolution, arrival));
        monitor.Evaluate([], Now.AddSeconds(5));
        monitor.Evaluate(Pair(captured), Now.AddSeconds(6), Coverage(arrival, Own.TrackId, Other.TrackId));
        Assert.Null(monitor.Resolution!.ModelTrackDegrees); // second loss has its own boundary
    }

    [Fact]
    public void StaleOrMalformedDataAlsoSuppressesGenericControllerPrompts()
    {
        var monitor = Monitor();
        AccTrafficCoverage Full(DateTimeOffset at) => Coverage(at, Own.TrackId, Other.TrackId);
        Assert.NotEmpty(monitor.Evaluate([Own, Other], Now, Full(Now)).ControlAdvisories!);
        var stale = Now.AddSeconds(7);
        Assert.Empty(monitor.Evaluate([Own, Other], stale, Full(stale)).ControlAdvisories!);
        var time = Now.AddSeconds(8);
        Assert.Empty(monitor.Evaluate([.. Pair(time), Other with { TrackId = "" }], time,
            Coverage(time, Own.TrackId, Other.TrackId, "")).ControlAdvisories!);
        time = Now.AddSeconds(9);
        Assert.NotEmpty(monitor.Evaluate(Pair(time), time, Full(time)).ControlAdvisories!);
    }

    [Fact]
    public void NewlyArrivingOrVerticallyConvergingTrafficCannotBeIgnored()
    {
        var monitor = Monitor();
        var high = SimConnectAccTrackAdapter.FromAiAircraft("HIGH", "HIGH", -8.55 / 60, 23.49 / 60,
            35000, 0, 0, Now, verticalSpeedFpm: 0);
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
            Evaluate(monitor, Pair(Now.AddSeconds(2)), Now.AddSeconds(2)).Status);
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
