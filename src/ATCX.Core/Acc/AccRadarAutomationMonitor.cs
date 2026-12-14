namespace ATCX.Core.Acc;

/// <summary>Evaluates sector ownership and proximity alerts for radar targets using configured synthetic sectors.</summary>
public sealed class AccRadarAutomationMonitor
{
    private readonly AccAutomationEngine engine;
    private readonly Dictionary<string, string> currentSectors = new(StringComparer.OrdinalIgnoreCase);
    private readonly AccTurnRateEstimator turnRateEstimator = new();
    private readonly AccConflictLifecycleTracker conflictLifecycle = new();
    private readonly AccHandoffCoordinator handoffCoordinator = new();
    private readonly AccControlAdvisor controlAdvisor = new();
    private readonly AccConflictResolution resolution;

    public AccResolutionReview? Resolution => resolution.Latest;

    /// <summary>Validates currency for display/review only. Never authorizes a clearance.</summary>
    public bool IsCurrentForReview(AccResolutionReview? review, DateTimeOffset nowUtc) =>
        resolution.IsCurrentForReview(review, nowUtc);

    public AccRadarAutomationMonitor(AccSectorDirectory sectors, AccConflictDetector? conflictDetector = null)
    {
        conflictDetector ??= new AccConflictDetector();
        resolution = new AccConflictResolution(conflictDetector);
        engine = new AccAutomationEngine(sectors ?? throw new ArgumentNullException(nameof(sectors)), conflictDetector);
    }

    public AccAutomationSnapshot Evaluate(IReadOnlyList<AccRadarTrack> radarTracks) =>
        Evaluate(radarTracks, DateTimeOffset.UtcNow);

    /// <summary>Explicit evaluation clock for deterministic replay and observed-data expiry.</summary>
    public AccAutomationSnapshot Evaluate(IReadOnlyList<AccRadarTrack>? radarTracks, DateTimeOffset nowUtc) =>
        Evaluate(radarTracks, nowUtc, coverage: null);

    /// <summary>Only independently confirmed full coverage enables simulator review options.
    /// Without it, radar alerts, sectors and handoffs remain available.</summary>
    public AccAutomationSnapshot Evaluate(IReadOnlyList<AccRadarTrack>? radarTracks, DateTimeOffset nowUtc,
        AccTrafficCoverage? coverage)
    {
        var frame = radarTracks?.ToArray() ?? [];
        // Do not silently drop malformed entries and endorse a candidate against the remainder.
        var invalid = frame.Any(t => t is null || t.Position is null || !Enum.IsDefined(t.Source) ||
            string.IsNullOrWhiteSpace(t.TrackId) || string.IsNullOrWhiteSpace(t.Callsign));
        var eligibleTracks = invalid ? Array.Empty<AccRadarTrack>() : frame;
        var tracks = eligibleTracks
            .Select(x => new AccAircraftTrack(
                x.Callsign, x.Position, x.AltitudeFeet,
                x.GroundSpeedKnots ?? x.IndicatedAirspeedKnots,
                NormalizeHeading(x.TrackDegrees),
                null, CurrentSectorFor(x.TrackId), x.VerticalSpeedFpm,
                x.UpdatedAtUtc <= nowUtc && double.IsFinite(x.TrackDegrees)
                    ? turnRateEstimator.Update(x.TrackId, NormalizeHeading(x.TrackDegrees), x.UpdatedAtUtc) : 0) { TrackId = x.TrackId })
            .ToArray();

        var snapshot = engine.Evaluate(tracks);
        for (var i = 0; i < snapshot.Assignments.Count; i++)
        {
            var track = eligibleTracks[i];
            var assignment = snapshot.Assignments[i];
            if (assignment.SectorId is null) currentSectors.Remove(track.TrackId);
            else currentSectors[track.TrackId] = assignment.SectorId;
        }

        var activeIds = eligibleTracks.Select(x => x.TrackId).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var staleId in currentSectors.Keys.Where(x => !activeIds.Contains(x)).ToArray())
            currentSectors.Remove(staleId);
        turnRateEstimator.RemoveMissing(activeIds);

        resolution.Update(eligibleTracks, tracks, nowUtc, coverage);
        var eventUtc = eligibleTracks.Length == 0 ? nowUtc : eligibleTracks.Max(x => x.UpdatedAtUtc).ToUniversalTime();
        var conflictEvents = conflictLifecycle.Update(snapshot.Conflicts, eventUtc);
        // Keep lifecycle hysteresis, but never reuse a vanished pair as a current review prompt.
        var currentPairs = conflictEvents.Where(x => x.Phase != AccConflictPhase.Cleared)
            .Select(x => x.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var visible = conflictLifecycle.GetActive(eventUtc).Where(x => currentPairs.Contains(x.Id)).ToArray();
        handoffCoordinator.Reconcile(eligibleTracks, currentSectors);
        var handoffWorkflows = handoffCoordinator.UpdateRecommendations(snapshot.Handoffs, eventUtc);
        return snapshot with
        {
            ConflictEvents = conflictEvents,
            HandoffWorkflows = handoffWorkflows,
            ControlAdvisories = resolution.HasCurrentPicture ? controlAdvisor.Build(visible) : []
        };
    }

    public bool TrySetHandoffStatus(string callsign, AccHandoffStatus status, DateTimeOffset nowUtc) =>
        handoffCoordinator.TrySetStatus(callsign, status, nowUtc);

    private string? CurrentSectorFor(string trackId) =>
        currentSectors.TryGetValue(trackId, out var sectorId) ? sectorId : null;

    private static double NormalizeHeading(double heading) =>
        double.IsFinite(heading) ? ((heading % 360) + 360) % 360 : 0;
}
