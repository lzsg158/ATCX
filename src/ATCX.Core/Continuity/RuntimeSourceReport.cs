using ATCX.Core.Vertical;

namespace ATCX.Core.Continuity;

public enum RuntimeSignal { Disconnected, NoFrame, Stale, Conflict, Unbound, Ground, Current }
public enum RuntimeFocus { Clearance, Taxi, Runway, Vertical, Arrival, Parked, Unknown }

/// <summary>Local display only. No calls to a controller, planner, radio or airport service.
/// A current signal proves observation, not route, traffic or weather authority.</summary>
public sealed record RuntimeSourceReport(RuntimeSignal Primary, RuntimeSignal Gps, RuntimeSignal Ias,
    bool HasVerticalPlanner, RuntimeFocus Focus)
{
    public static RuntimeSourceReport Inspect(FlightInputs inputs, DateTimeOffset now, FlightPhase phase,
        long? generation, FlightSample? native, NativeRoutePosition? position, IVerticalSimulationSource? source)
    {
        var live = source as SimulatorVerticalSource;
        var observation = inputs.Peek(now);
        var primary = generation is null or <= 0 ? RuntimeSignal.Disconnected :
            observation.Mode == TrackingMode.Conflicting ? RuntimeSignal.Conflict :
            native is null ? RuntimeSignal.NoFrame :
            !native.IsUsable(now) ? RuntimeSignal.Stale :
            observation is not { Mode: TrackingMode.Simulator, Binding: not null } ||
            native.Simulator is not { CanCorrelate: true } simulator || simulator.Generation != generation ||
            !ReferenceEquals(native, observation.Sample) ? RuntimeSignal.Unbound : RuntimeSignal.Current;
        var gps = primary;
        var ias = primary;
        if (primary == RuntimeSignal.Current)
        {
            gps = position is not { Gps: { } fix } ? RuntimeSignal.NoFrame :
                !ReferenceEquals(position.Sample, native) ? RuntimeSignal.Unbound :
                !fix.Fresh(now) || (native!.At - fix.ReceivedUtc).TotalSeconds is < 0 or > 2 ? RuntimeSignal.Stale :
                fix.Next is not { Latitude: double lat, Longitude: double lon } ||
                SimulatorNavigation.Decode(fix.ReceivedUtc, 1, fix.WaypointCount, lat, lon, fix.Next.Ident) is null
                    ? RuntimeSignal.Unbound : RuntimeSignal.Current;
            ias = native!.OnGround ? RuntimeSignal.Ground :
                live?.BoundSpeed(observation, now) is null ? RuntimeSignal.NoFrame : RuntimeSignal.Current;
        }
        return new(primary, gps, ias, live?.HasPlanningSource ?? source is not null, phase switch
        {
            FlightPhase.AtStand => RuntimeFocus.Clearance,
            FlightPhase.Pushback or FlightPhase.TaxiOut or FlightPhase.TaxiIn => RuntimeFocus.Taxi,
            FlightPhase.Takeoff or FlightPhase.Landing => RuntimeFocus.Runway,
            FlightPhase.Climb or FlightPhase.Cruise or FlightPhase.Descent => RuntimeFocus.Vertical,
            FlightPhase.Approach or FlightPhase.Final => RuntimeFocus.Arrival,
            FlightPhase.Parked => RuntimeFocus.Parked,
            _ => RuntimeFocus.Unknown
        });
    }
}
