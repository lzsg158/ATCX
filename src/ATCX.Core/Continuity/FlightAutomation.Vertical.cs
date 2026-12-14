using ATCX.Core.Vertical;

namespace ATCX.Core.Continuity;

public sealed partial class FlightAutomation
{
    private readonly VerticalComplianceMonitor verticalMonitor = new();
    private readonly VerticalTodPlanner verticalTod = new();
    private DateTimeOffset? lastVerticalEvidence;

    /// <summary>Evaluate observations on the flight event loop. Missing, cached
    /// or invalid provider evidence never fills gaps. ClearanceSession is the
    /// only source of executable simulation altitude authority.</summary>
    public VerticalSimulationReport EvaluateVertical(DateTimeOffset now, IVerticalSimulationSource? source = null)
    {
        var observation = Session.Inputs.Observe(now);
        var sample = observation.Sample;
        var phase = Session.Phase;
        var awaiting = AwaitingVerticalReentryAt(now);
        var navigation = Session.Navigation;
        var frame = new VerticalSimulationFrame(Session.Flight, phase, navigation, observation, now);
        VerticalSimulationEvidence? evidence = null;
        if (sample is not null && !Session.IsLate(now))
        {
            try
            {
                var supplied = source?.Observe(frame);
                var latest = Session.Inputs.Observe(now);
                if (supplied is not null && ReferenceEquals(supplied.Frame, frame) &&
                    ReferenceEquals(latest.Sample, sample) && ReferenceEquals(latest.Binding, observation.Binding) &&
                    latest.Mode == observation.Mode && latest.SourceRevision == observation.SourceRevision &&
                    Session.Phase == phase && ReferenceEquals(Session.Navigation, navigation) && !Session.IsLate(now) &&
                    supplied.ObservedAt >= sample.At && supplied.ObservedAt <= now &&
                    now - supplied.ObservedAt <= TimeSpan.FromSeconds(5) &&
                    (lastVerticalEvidence is null || supplied.ObservedAt >= lastVerticalEvidence))
                {
                    evidence = supplied;
                    lastVerticalEvidence = supplied.ObservedAt;
                }
            }
            catch (Exception)
            {
                // Failed optional provider is missing evidence; never use a cached substitute.
            }
        }

        var routeVerified = evidence?.NavigationRouteVerified == true &&
            navigation.Compare(Session.Flight) == NavigationMode.MatchingLabels && !awaiting;
        var crossing = awaiting ? null : evidence?.Constraints;
        var current = awaiting ? null : evidence?.Crossing;
        if (current is not null && (!ReferenceEquals(current.Frame, frame) ||
            evidence?.TodRoute is { } routeData && routeData.RouteRevision != current.RouteRevision))
            crossing = null; // Keep the observation so the monitor flags the incomplete pair.
        var planning = new VerticalPlanInput(Session.Flight.Callsign,
            awaiting ? VerticalFlightPhase.GoAround : phase switch
            {
                FlightPhase.Climb => VerticalFlightPhase.Climb,
                FlightPhase.Cruise => VerticalFlightPhase.Cruise,
                FlightPhase.Descent => VerticalFlightPhase.Descent,
                FlightPhase.Approach or FlightPhase.Final => VerticalFlightPhase.Approach,
                _ => VerticalFlightPhase.OnGround
            },
            sample?.AltitudeFeet, Session.LastGoAroundAt.HasValue ? null : Session.Levels?.CruiseFeet, null,
            routeVerified ? evidence?.DestinationElevationFeet : null,
            routeVerified ? evidence?.DistanceToDestinationNm : null,
            sample?.GroundSpeedKnots, sample?.VerticalSpeedFpm, sample is not null,
            routeVerified, evidence?.TrafficPictureFresh == true, evidence?.WeatherCurrent == true,
            HasControllerClearance: false);

        var compliance = verticalMonitor.Evaluate(Clearances, now, planning, crossing,
            evidence?.IndicatedSpeedKnots, current);
        var unresolved = compliance.Alerts.HasFlag(VerticalComplianceAlert.ConstraintsUnavailable);
        var tod = routeVerified && !unresolved && evidence?.TodRoute is { } route &&
            string.Equals(route.NavigationVersion, navigation.PlanCycle, StringComparison.Ordinal) &&
            string.Equals(route.AircraftType, Session.Flight.Aircraft, StringComparison.OrdinalIgnoreCase) &&
            string.Equals(route.Destination, Session.Flight.Destination, StringComparison.OrdinalIgnoreCase)
            ? verticalTod.Recalculate(evidence.Profile, planning, route)
            : null;
        return new(compliance, tod, awaiting, evidence is not null && !unresolved);
    }
}
