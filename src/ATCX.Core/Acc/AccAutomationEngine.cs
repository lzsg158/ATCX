namespace ATCX.Core.Acc;

/// <summary>
/// Suggests sector ownership, handoffs and proximity alerts for simulated traffic.
/// It never issues clearances or writes to aircraft controls.
/// </summary>
public sealed class AccAutomationEngine
{
    private readonly AccSectorDirectory sectors;
    private readonly AccConflictDetector conflicts;

    public AccAutomationEngine(AccSectorDirectory sectors, AccConflictDetector? conflicts = null)
    {
        this.sectors = sectors ?? throw new ArgumentNullException(nameof(sectors));
        this.conflicts = conflicts ?? new AccConflictDetector();
    }

    public AccAutomationSnapshot Evaluate(IReadOnlyList<AccAircraftTrack> tracks)
    {
        ArgumentNullException.ThrowIfNull(tracks);
        var assignments = new List<SectorAssignment>();
        var handoffs = new List<HandoffRecommendation>();
        var advisories = new List<string>();

        foreach (var track in tracks)
        {
            var target = sectors.FindFor(track.Position, track.AltitudeFeet);
            assignments.Add(new SectorAssignment(track.Callsign, target?.Id,
                target is null ? "Outside configured simulated sectors" : "Assigned by simulated position/altitude"));

            if (target is not null && !string.Equals(track.CurrentSectorId, target.Id, StringComparison.OrdinalIgnoreCase))
            {
                var from = track.CurrentSectorId;
                handoffs.Add(new HandoffRecommendation(track.Callsign, from, target.Id, target.Frequency,
                    from is null
                        ? $"{track.Callsign}: assign to {target.Name}; monitor frequency {target.Frequency}."
                        : $"{track.Callsign}: recommend handoff {from} → {target.Id}, frequency {target.Frequency}.") { TrackId = track.TrackId });
            }
            if (target is null)
                advisories.Add($"{track.Callsign}: no configured simulated sector covers this position/altitude.");
        }

        return new AccAutomationSnapshot(assignments, conflicts.Detect(tracks), handoffs, advisories);
    }
}
