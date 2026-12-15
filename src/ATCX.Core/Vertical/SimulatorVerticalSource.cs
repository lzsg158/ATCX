using ATCX.Core.Continuity;
using ATCX.Core.Traffic;

namespace ATCX.Core.Vertical;

/// <summary>
/// One per flight window, called on its event loop. Joins native IAS to the exact
/// accepted simulator sample. A route comparison can veto, never attest, a plan.
/// The independent provider owns route/airport validation, weather, procedure
/// observations and performance data; none are inferred from aircraft or GPS labels.
/// </summary>
public sealed class SimulatorVerticalSource(
    Func<long, bool> isCurrentGeneration,
    Func<DateTimeOffset, SeatTraffic?> readTraffic,
    IVerticalSimulationSource? planning = null) : IVerticalSimulationSource
{
    private sealed record AirData(FlightObservation Observation, double Ias);
    private AirData? air;
    private NavigationEvidence? reviewed;

    public void Publish(FlightObservation accepted, FlightSample? incoming, double? indicatedSpeedKnots)
    {
        air = null;
        reviewed = null;
        if (accepted.Mode == TrackingMode.Simulator && accepted.Binding is not null &&
            incoming is { OnGround: false, Simulator.CanCorrelate: true } &&
            ReferenceEquals(incoming, accepted.Sample) && indicatedSpeedKnots is > 0 and <= 1500)
            air = new(accepted, indicatedSpeedKnots.Value);
    }

    public void Review(NavigationCompatibility decision)
    {
        reviewed = decision.Status is CompatibilityStatus.MatchingRoute or CompatibilityStatus.MatchingLegs &&
            !decision.Review.HasConflict && decision.AircraftCycleSource == NavigationSource.ImportedSnapshot &&
            !decision.Review.Procedures.Values.Any(p => p.Handoff?.IsSynthetic == true)
            ? decision.Review.Evidence : null;
    }

    internal bool HasPlanningSource => planning is not null;

    // No provider calls here. The diagnostic host independently compares the live generation.
    internal double? BoundSpeed(FlightObservation observation, DateTimeOffset now) =>
        air is { } current && observation.Mode == TrackingMode.Simulator &&
        observation.Sample is { Simulator.CanCorrelate: true } sample &&
        ReferenceEquals(sample, current.Observation.Sample) &&
        ReferenceEquals(observation.Binding, current.Observation.Binding) &&
        observation.SourceRevision == current.Observation.SourceRevision && sample.IsUsable(now)
            ? current.Ias : null;

    // This read-only observation is useful even with no verified planning service.
    public double? IndicatedSpeed(FlightObservation observation, DateTimeOffset now) =>
        BoundSpeed(observation, now) is double value && isCurrentGeneration(observation.Sample!.Simulator!.Generation)
            ? value : null;

    public VerticalSimulationEvidence? Observe(VerticalSimulationFrame frame)
    {
        var now = frame.EvaluatedAt;
        var observation = frame.Observation;
        var capturedAir = air;
        if (planning is null || IndicatedSpeed(observation, now) is not double ias ||
            !ReferenceEquals(reviewed, frame.Navigation) ||
            frame.Navigation.Compare(frame.Flight) != NavigationMode.MatchingLabels ||
            frame.Navigation.Revision is not { Plan: > 0, Snapshot: > 0, Captured: { } captured } revision ||
            captured > now || now - captured > TimeSpan.FromMinutes(15) ||
            revision.Simulator != observation.SourceRevision) return null;

        var sample = observation.Sample!;
        // Never re-stamp a buffered result or borrow the speed from another stream.
        var data = planning.Observe(frame);
        if (data is not { NavigationRouteVerified: true } || !ReferenceEquals(data.Frame, frame) ||
            data.ObservedAt != sample.At || data.IndicatedSpeedKnots is { } other && other != ias ||
            data.DestinationElevationFeet is not (>= -2000 and <= 60000) ||
            data.DistanceToDestinationNm is not (>= 0 and <= 10000) ||
            (data.Crossing is null) != (data.Constraints is null) ||
            data.Constraints is { } limits && (limits.IsSynthetic || !limits.Applies(data.Crossing) ||
                !ReferenceEquals(data.Crossing!.Frame, frame)) ||
            (data.Profile is null) != (data.TodRoute is null) ||
            data.TodRoute is { } route && (data.Profile!.Provenance?.Kind != PerformanceSource.External ||
                !string.Equals(data.Profile.AircraftType, frame.Flight.Aircraft, StringComparison.OrdinalIgnoreCase) ||
                !string.Equals(route.AircraftType, frame.Flight.Aircraft, StringComparison.OrdinalIgnoreCase) ||
                !string.Equals(route.Destination, frame.Flight.Destination, StringComparison.OrdinalIgnoreCase) ||
                route.NavigationVersion != frame.Navigation.PlanCycle || string.IsNullOrWhiteSpace(route.RouteRevision) ||
                data.Crossing is { } crossing && crossing.RouteRevision != route.RouteRevision))
            return null;

        // The native picture only vetoes the independent coverage assertion.
        var traffic = data.TrafficPictureFresh ? readTraffic(now) : null;
        var own = traffic is { Degraded: false, Alerts.Count: 0, Tracks.Count: > 0 }
            ? traffic.Tracks[0] : null;
        var fresh = own is { Source: Acc.AccTrafficSource.OwnAircraft } && own.UpdatedAtUtc == sample.At &&
            own.AltitudeFeet == sample.AltitudeFeet && own.VerticalSpeedFpm == sample.VerticalSpeedFpm &&
            own.GroundSpeedKnots == sample.GroundSpeedKnots && own.IndicatedAirspeedKnots == ias;

        return ReferenceEquals(capturedAir, air) && ReferenceEquals(reviewed, frame.Navigation) &&
            IndicatedSpeed(observation, now) == ias
            ? data with { IndicatedSpeedKnots = ias, TrafficPictureFresh = fresh } : null;
    }
}
