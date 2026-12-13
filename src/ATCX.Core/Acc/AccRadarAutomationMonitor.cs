namespace ATCX.Core.Acc;

/// <summary>Evaluates sector ownership and proximity alerts for radar targets using configured synthetic sectors.</summary>
public sealed class AccRadarAutomationMonitor
{
    private readonly AccAutomationEngine engine;
    private readonly Dictionary<string, string> currentSectors = new(StringComparer.OrdinalIgnoreCase);

    public AccRadarAutomationMonitor(AccSectorDirectory sectors, AccConflictDetector? conflictDetector = null)
    {
        engine = new AccAutomationEngine(sectors ?? throw new ArgumentNullException(nameof(sectors)), conflictDetector);
    }

    public AccAutomationSnapshot Evaluate(IReadOnlyList<AccRadarTrack> radarTracks)
    {
        ArgumentNullException.ThrowIfNull(radarTracks);
        var tracks = radarTracks
            .Where(x => x.Source is AccTrafficSource.OwnAircraft or AccTrafficSource.AiAircraft or AccTrafficSource.MultiplayerAircraft or AccTrafficSource.TrainingTarget)
            .Select(x => new AccAircraftTrack(
                x.Callsign, x.Position, x.AltitudeFeet,
                x.GroundSpeedKnots ?? x.IndicatedAirspeedKnots,
                NormalizeHeading(x.TrackDegrees),
                CurrentSectorFor(x.TrackId)))
            .ToArray();

        var snapshot = engine.Evaluate(tracks);
        foreach (var assignment in snapshot.Assignments)
        {
            var track = radarTracks.FirstOrDefault(x => string.Equals(x.Callsign, assignment.Callsign, StringComparison.OrdinalIgnoreCase));
            if (track is null) continue;
            if (assignment.SectorId is null) currentSectors.Remove(track.TrackId);
            else currentSectors[track.TrackId] = assignment.SectorId;
        }

        var activeIds = radarTracks.Select(x => x.TrackId).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var staleId in currentSectors.Keys.Where(x => !activeIds.Contains(x)).ToArray())
            currentSectors.Remove(staleId);

        return snapshot;
    }

    private string? CurrentSectorFor(string trackId) =>
        currentSectors.TryGetValue(trackId, out var sectorId) ? sectorId : null;

    private static double NormalizeHeading(double heading) =>
        double.IsFinite(heading) ? ((heading % 360) + 360) % 360 : 0;
}
