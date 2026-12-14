namespace ATCX.Core.Acc;

public enum AccAltitudeBand { Low, High, Upper }
public enum AccAlertLevel { Information, Caution, Warning, Emergency }
public enum AccConflictPhase { New, Active, Escalated, Deescalated, Cleared }
public enum AccHandoffStatus { Pending, Accepted, Completed, Rejected }

public sealed record GeoPoint(double Latitude, double Longitude);
public sealed record RouteFix(string Ident, GeoPoint Position);
public sealed record SimulatedAirway(string Ident, IReadOnlyList<string> FixIdents);
public sealed record AccSector(string Id, string Name, string CenterId, string Frequency, AccAltitudeBand Band, int FloorFeet, int CeilingFeet, IReadOnlyList<GeoPoint> Boundary);
public sealed record AccAircraftTrack(string Callsign, GeoPoint Position, double AltitudeFeet, double GroundSpeedKnots, double TrackDegrees, string? AssignedRoute = null, string? CurrentSectorId = null, double VerticalSpeedFpm = 0, double TurnRateDegreesPerMinute = 0)
{
    public string? TrackId { get; init; }
}
public sealed record SectorAssignment(string Callsign, string? SectorId, string Status);
public sealed record ConflictAlert(string CallsignA, string CallsignB, double HorizontalNm, double VerticalFeet, AccAlertLevel Level, string Message, double? PredictedHorizontalNm = null, double? TimeToClosestPointMinutes = null, double? PredictedVerticalFeet = null)
{
    public string? TrackIdA { get; init; }
    public string? TrackIdB { get; init; }

    /// <summary>Horizontal CPA restricted to the interval of vertical proximity. Observation
    /// only, never a maneuver. The original unrestricted CPA fields remain unchanged.</summary>
    public CpaResult? VerticalOverlap { get; init; }
}
public sealed record ConflictLifecycle(string Id, string CallsignA, string CallsignB, AccAlertLevel Level, AccConflictPhase Phase, DateTimeOffset FirstSeenUtc, DateTimeOffset LastSeenUtc, TimeSpan Duration, ConflictAlert Latest);
public sealed record HandoffRecommendation(string Callsign, string? FromSectorId, string ToSectorId, string Frequency, string Message)
{
    public string? TrackId { get; init; }
}
public sealed record HandoffWorkflow(string Callsign, string? FromSectorId, string ToSectorId, string Frequency, AccHandoffStatus Status, DateTimeOffset CreatedAtUtc, DateTimeOffset UpdatedAtUtc, string Message)
{
    public string? TrackId { get; init; }
}
public sealed record AccControlAdvisory(string CallsignA, string CallsignB, AccAlertLevel Priority, string ReviewPrompt, string[] ReviewOptions, bool RequiresControllerApproval = true);
public sealed record AccAutomationSnapshot(IReadOnlyList<SectorAssignment> Assignments, IReadOnlyList<ConflictAlert> Conflicts, IReadOnlyList<HandoffRecommendation> Handoffs, IReadOnlyList<string> Advisories, IReadOnlyList<ConflictLifecycle>? ConflictEvents = null, IReadOnlyList<HandoffWorkflow>? HandoffWorkflows = null, IReadOnlyList<AccControlAdvisory>? ControlAdvisories = null);
