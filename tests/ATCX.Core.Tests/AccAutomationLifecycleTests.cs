using ATCX.Core.Acc;
using Xunit;

namespace ATCX.Core.Tests;

public class AccAutomationLifecycleTests
{
    private static ConflictAlert Alert(double predictedNm, double verticalFeet, double tcpa) =>
        new("CCA123", "CES456", 8, 900, AccAlertLevel.Caution, "test",
            predictedNm, tcpa, verticalFeet);

    [Fact]
    public void ConflictLifecycleRetainsIdentityAndClearsAfterTwoMissingSnapshots()
    {
        var tracker = new AccConflictLifecycleTracker();
        var now = DateTimeOffset.UtcNow;
        var first = Assert.Single(tracker.Update(new[] { Alert(4, 800, 3) }, now));
        Assert.Equal(AccConflictPhase.New, first.Phase);
        Assert.Equal(AccAlertLevel.Caution, first.Level);

        var active = Assert.Single(tracker.Update(new[] { Alert(3.5, 700, 2) }, now.AddSeconds(5)));
        Assert.Equal(first.Id, active.Id);
        Assert.Equal(AccConflictPhase.Active, active.Phase);
        Assert.Equal(TimeSpan.FromSeconds(5), active.Duration);

        Assert.Empty(tracker.Update(Array.Empty<ConflictAlert>(), now.AddSeconds(10)));
        var cleared = Assert.Single(tracker.Update(Array.Empty<ConflictAlert>(), now.AddSeconds(15)));
        Assert.Equal(AccConflictPhase.Cleared, cleared.Phase);
        Assert.Equal(0, tracker.ActiveCount);
    }

    [Fact]
    public void ConflictLifecycleEscalatesThroughFourAlertLevels()
    {
        var tracker = new AccConflictLifecycleTracker();
        var now = DateTimeOffset.UtcNow;
        Assert.Equal(AccAlertLevel.Caution,
            Assert.Single(tracker.Update(new[] { Alert(4.5, 900, 3) }, now)).Level);
        var warning = Assert.Single(tracker.Update(new[] { Alert(2, 450, 2) }, now.AddSeconds(1)));
        Assert.Equal(AccAlertLevel.Warning, warning.Level);
        Assert.Equal(AccConflictPhase.Escalated, warning.Phase);
        var emergency = Assert.Single(tracker.Update(new[] { Alert(0.7, 200, 0.5) }, now.AddSeconds(2)));
        Assert.Equal(AccAlertLevel.Emergency, emergency.Level);
        Assert.Equal(AccConflictPhase.Escalated, emergency.Phase);
    }

    [Fact]
    public void ControlAdvisorProducesReviewOptionsAndRequiresHumanApproval()
    {
        var tracker = new AccConflictLifecycleTracker();
        var lifecycle = Assert.Single(tracker.Update(new[] { Alert(2, 400, 1.5) }, DateTimeOffset.UtcNow));
        var advice = Assert.Single(new AccControlAdvisor().Build(new[] { lifecycle }));

        Assert.True(advice.RequiresControllerApproval);
        Assert.Equal(4, advice.ReviewOptions.Length);
        Assert.Contains("heading", advice.ReviewOptions[1], StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void HandoffCoordinatorRequiresAcceptBeforeCompleteAndPreventsDuplicateTransitions()
    {
        var coordinator = new AccHandoffCoordinator();
        var now = DateTimeOffset.UtcNow;
        var recommendation = new HandoffRecommendation("CCA123", "WEST", "EAST", "132.000", "handoff");
        var created = Assert.Single(coordinator.UpdateRecommendations(new[] { recommendation }, now));
        Assert.Equal(AccHandoffStatus.Pending, created.Status);
        Assert.False(coordinator.TrySetStatus("CCA123", AccHandoffStatus.Completed, now.AddSeconds(1)));
        Assert.True(coordinator.TrySetStatus("CCA123", AccHandoffStatus.Accepted, now.AddSeconds(2)));
        Assert.True(coordinator.TrySetStatus("CCA123", AccHandoffStatus.Completed, now.AddSeconds(3)));
        Assert.False(coordinator.TrySetStatus("CCA123", AccHandoffStatus.Accepted, now.AddSeconds(4)));

        var stillCompleted = Assert.Single(coordinator.UpdateRecommendations(new[] { recommendation }, now.AddSeconds(5)));
        Assert.Equal(AccHandoffStatus.Completed, stillCompleted.Status);
    }

    [Fact]
    public void HandoffCoordinatorCanRejectPendingTransfer()
    {
        var coordinator = new AccHandoffCoordinator();
        var now = DateTimeOffset.UtcNow;
        coordinator.UpdateRecommendations(new[]
        {
            new HandoffRecommendation("CES456", "NORTH", "SOUTH", "128.000", "handoff")
        }, now);

        Assert.True(coordinator.TrySetStatus("CES456", AccHandoffStatus.Rejected, now.AddSeconds(1)));
        Assert.False(coordinator.TrySetStatus("CES456", AccHandoffStatus.Accepted, now.AddSeconds(2)));
    }
    [Fact]
    public void RadarAutomationSnapshotIncludesLifecycleHandoffAndControllerAdvisory()
    {
        var sector = new AccSector("EAST", "East training sector", "SIM-ACC", "132.000",
            AccAltitudeBand.High, 18000, 36000,
            new[]
            {
                new GeoPoint(0, 100), new GeoPoint(0, 110),
                new GeoPoint(10, 110), new GeoPoint(10, 100)
            });
        var monitor = new AccRadarAutomationMonitor(new AccSectorDirectory(new[] { sector }));
        var now = DateTimeOffset.UtcNow;
        var tracks = new[]
        {
            SimConnectAccTrackAdapter.FromOwnAircraft(5, 105, 30000, 300, 90, now, "CCA123", verticalSpeedFpm: 0)
                with { GroundSpeedKnots = 300 },
            SimConnectAccTrackAdapter.FromAiAircraft("AI-2", "CES456", 5, 105.03, 30000, 300, 270, now, verticalSpeedFpm: 0)
        };

        var snapshot = monitor.Evaluate(tracks, now, new AccTrafficCoverage(
            "training", 1, 1, now, true, true, ["MSFS-USER-AIRCRAFT", "AI-2"]));

        Assert.Equal(2, snapshot.Assignments.Count(x => x.SectorId == "EAST"));
        Assert.NotEmpty(snapshot.ConflictEvents!);
        Assert.NotEmpty(snapshot.ControlAdvisories!);
        Assert.NotEmpty(snapshot.ControlAdvisories![0].ReviewOptions);
        Assert.Equal(2, snapshot.HandoffWorkflows!.Count(x => x.Status == AccHandoffStatus.Pending));
    }

    [Fact]
    public void ConflictLifecycleRecordsDeescalationWithoutClearingTrack()
    {
        var tracker = new AccConflictLifecycleTracker();
        var now = DateTimeOffset.UtcNow;
        tracker.Update(new[] { Alert(1.5, 400, 1) }, now);
        var reduced = Assert.Single(tracker.Update(new[] { Alert(4, 800, 3) }, now.AddSeconds(4)));

        Assert.Equal(AccConflictPhase.Deescalated, reduced.Phase);
        Assert.Equal(AccAlertLevel.Caution, reduced.Level);
        Assert.Equal(1, tracker.ActiveCount);
    }

    [Fact]
    public void TurnRateEstimatorHandlesNorthWrapAndSmoothsRate()
    {
        var estimator = new AccTurnRateEstimator(smoothingFactor: 0.5);
        var now = DateTimeOffset.UtcNow;
        Assert.Equal(0, estimator.Update("AI-1", 350, now));
        var rate = estimator.Update("AI-1", 10, now.AddSeconds(10));

        Assert.InRange(rate, 59.9, 60.1);
        var next = estimator.Update("AI-1", 25, now.AddSeconds(20));
        Assert.InRange(next, 74.9, 75.1);
    }

    [Fact]
    public void TurnRateEstimatorIgnoresOutOfOrderAndResetsAfterLongGap()
    {
        var estimator = new AccTurnRateEstimator();
        var now = DateTimeOffset.UtcNow;
        estimator.Update("AI-1", 90, now);
        var valid = estimator.Update("AI-1", 100, now.AddSeconds(10));
        var outOfOrder = estimator.Update("AI-1", 130, now.AddSeconds(5));
        Assert.Equal(valid, outOfOrder);
        Assert.Equal(0, estimator.Update("AI-1", 160, now.AddMinutes(3)));
    }

    [Fact]
    public void TurnRateEstimatorRejectsImpossibleHeadingJumpAndCleansStaleTracks()
    {
        var estimator = new AccTurnRateEstimator(maximumRateDegreesPerMinute: 120);
        var now = DateTimeOffset.UtcNow;
        estimator.Update("AI-1", 0, now);
        Assert.Equal(0, estimator.Update("AI-1", 180, now.AddSeconds(1)));
        estimator.RemoveMissing(new HashSet<string>());
        Assert.Equal(0, estimator.Update("AI-1", 180, now.AddSeconds(2)));
    }

}
