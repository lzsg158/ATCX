namespace ATCX.Core.Acc;

public enum AccAltitudeBand { Low, High, Upper }
public enum AccAlertLevel { Information, Caution, Warning }

public sealed record GeoPoint(double Latitude, double Longitude);
public sealed record RouteFix(string Ident, GeoPoint Position);
public sealed record SimulatedAirway(string Ident, IReadOnlyList<string> FixIdents);
public sealed record AccSector(
    string Id, string Name, string CenterId, string Frequency,
    AccAltitudeBand Band, int FloorFeet, int CeilingFeet,
    IReadOnlyList<GeoPoint> Boundary);
public sealed record AccAircraftTrack(
    string Callsign, GeoPoint Position, double AltitudeFeet,
    double GroundSpeedKnots, double TrackDegrees,
    string? AssignedRoute = null, string? CurrentSectorId = null,
    double VerticalSpeedFpm = 0,
    double TurnRateDegreesPerMinute = 0);
public sealed record SectorAssignment(string Callsign, string? SectorId, string Status);
public sealed record ConflictAlert(
    string CallsignA, string CallsignB, double HorizontalNm,
    double VerticalFeet, AccAlertLevel Level, string Message,
    double? PredictedHorizontalNm = null, double? TimeToClosestPointMinutes = null,
    double? PredictedVerticalFeet = null);
public sealed record HandoffRecommendation(
    string Callsign, string? FromSectorId, string ToSectorId,
    string Frequency, string Message);
public sealed record AccAutomationSnapshot(
    IReadOnlyList<SectorAssignment> Assignments,
    IReadOnlyList<ConflictAlert> Conflicts,
    IReadOnlyList<HandoffRecommendation> Handoffs,
    IReadOnlyList<string> Advisories);
