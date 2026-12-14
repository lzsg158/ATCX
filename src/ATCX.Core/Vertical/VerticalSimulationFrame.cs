using ATCX.Core.Continuity;

namespace ATCX.Core.Vertical;

/// <summary>Read-only view for an explicitly installed simulation evidence source.</summary>
public sealed record VerticalSimulationFrame(FlightIdentity Flight, FlightPhase Phase,
    NavigationEvidence Navigation, FlightObservation Observation, DateTimeOffset EvaluatedAt);

/// <summary>Verified planning inputs, never a clearance or an instruction. Bind
/// the original observation time to the exact requested frame; don't restamp old data.
/// NavigationRouteVerified requires independently verified route and airport identity,
/// not just matching AIRAC labels. Any reported speed is IAS, never ground speed.
/// Supply both Constraints and Crossing on the exact requested frame or neither.</summary>
public sealed record VerticalSimulationEvidence(VerticalSimulationFrame Frame, DateTimeOffset ObservedAt,
    bool NavigationRouteVerified = false, bool TrafficPictureFresh = false, bool WeatherCurrent = false,
    double? DestinationElevationFeet = null, double? DistanceToDestinationNm = null,
    double? IndicatedSpeedKnots = null, ProcedureConstraintResult? Constraints = null,
    AircraftVerticalPerformanceProfile? Profile = null, TodRouteContext? TodRoute = null,
    ProcedureCrossingObservation? Crossing = null);

/// <summary>Trusted local provider, called synchronously and expected to be nonblocking.
/// Do not implement from cockpit strings, flight-plan guesses or aircraft-label defaults.</summary>
public interface IVerticalSimulationSource
{
    VerticalSimulationEvidence? Observe(VerticalSimulationFrame frame);
}

public sealed record VerticalSimulationReport(VerticalComplianceReport Compliance, TodPlan? Tod,
    bool AwaitingReentry, bool TrustedInputs)
{
    public bool IsClearance => false;
}
