namespace ATCX.Core.Acc;

/// <summary>Evaluates sector ownership and proximity alerts for radar targets using configured synthetic sectors.</summary>
public sealed class AccRadarAutomationMonitor
{
    private readonly AccAutomationEngine engine;
    private readonly Dictionary<string, string> currentSectors = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, (double Heading, DateTimeOffset AtUtc)> previousHeadings = new(StringComparer.OrdinalIgnoreCase);
    private readonly AccConflictLifecycleTracker conflictLifecycle = new();
    private readonly AccHandoffCoordinator handoffCoordinator = new();
    private readonly AccControlAdvisor controlAdvisor = new();

    public AccRadarAutomationMonitor(AccSectorDirectory sectors, AccConflictDetector? conflictDetector = null)
    {
        engine = new AccAutomationEngine(sectors ?? throw new ArgumentNullException(nameof(sectors)), conflictDetector);
    }

    public AccAutomationSnapshot Evaluate(IReadOnlyList<AccRadarTrack> radarTracks)
    {
        ArgumentNullException.ThrowIfNull(radarTracks);
        var eligibleTracks = radarTracks
            .Where(x => x.Source is AccTrafficSource.OwnAircraft or AccTrafficSource.AiAircraft or AccTrafficSource.MultiplayerAircraft or AccTrafficSource.TrainingTarget)
            .ToArray();
        var tracks = eligibleTracks
            .Select(x => new AccAircraftTrack(
                x.Callsign, x.Position, x.AltitudeFeet,
                x.GroundSpeedKnots ?? x.IndicatedAirspeedKnots,
                NormalizeHeading(x.TrackDegrees),
                null, CurrentSectorFor(x.TrackId), x.VerticalSpeedFpm,
                EstimateTurnRate(x.TrackId, x.TrackDegrees, x.UpdatedAtUtc)))
            .ToArray();

        var snapshot = engine.Evaluate(tracks);
        for (var i = 0; i < snapshot.Assignments.Count; i++)
        {
            var track = eligibleTracks[i];
            var assignment = snapshot.Assignments[i];
            if (assignment.SectorId is null) currentSectors.Remove(track.TrackId);
            else currentSectors[track.TrackId] = assignment.SectorId;
        }

        var activeIds = radarTracks.Select(x => x.TrackId).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var staleId in currentSectors.Keys.Where(x => !activeIds.Contains(x)).ToArray())
            currentSectors.Remove(staleId);
        foreach (var staleId in previousHeadings.Keys.Where(x => !activeIds.Contains(x)).ToArray())
            previousHeadings.Remove(staleId);

        var nowUtc = eligibleTracks.Length == 0 ? DateTimeOffset.UtcNow : eligibleTracks.Max(x => x.UpdatedAtUtc).ToUniversalTime();
        var conflictEvents = conflictLifecycle.Update(snapshot.Conflicts, nowUtc);
        var activeConflicts = conflictLifecycle.GetActive(nowUtc);
        var handoffWorkflows = handoffCoordinator.UpdateRecommendations(snapshot.Handoffs, nowUtc);
        return snapshot with
        {
            ConflictEvents = conflictEvents,
            HandoffWorkflows = handoffWorkflows,
            ControlAdvisories = controlAdvisor.Build(activeConflicts)
        };
    }

    public bool TrySetHandoffStatus(string callsign, AccHandoffStatus status, DateTimeOffset nowUtc) =>
        handoffCoordinator.TrySetStatus(callsign, status, nowUtc);

    private double EstimateTurnRate(string trackId, double heading, DateTimeOffset atUtc)
    {
        var normalized = NormalizeHeading(heading);
        if (!previousHeadings.TryGetValue(trackId, out var previous))
        {
            previousHeadings[trackId] = (normalized, atUtc);
            return 0;
        }
        var elapsedMinutes = (atUtc - previous.AtUtc).TotalMinutes;
        previousHeadings[trackId] = (normalized, atUtc);
        if (elapsedMinutes <= 0 || elapsedMinutes > 1) return 0;
        var delta = ((normalized - previous.Heading + 540) % 360) - 180;
        return Math.Clamp(delta / elapsedMinutes, -360, 360);
    }

    private string? CurrentSectorFor(string trackId) =>
        currentSectors.TryGetValue(trackId, out var sectorId) ? sectorId : null;

    private static double NormalizeHeading(double heading) =>
        double.IsFinite(heading) ? ((heading % 360) + 360) % 360 : 0;
}
