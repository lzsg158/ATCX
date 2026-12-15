using ATCX.Core.Continuity;
using ATCX.Core.Domain;

namespace ATCX.Core.Control;

public sealed partial class ClearanceSession
{
    private bool requireGroundEndpoints;
    internal void RequireGroundEndpoints() => requireGroundEndpoints = true;
    private object? issuedGroundBinding;
    private (ClearanceRecord Active, FlightObservation Stop)? groundEndpoint;

    // Only FlightAutomation's ordered, mailbox-bound milestone path supplies an endpoint.
    // A map alert, a pilot report, speed or an elapsed timeout cannot establish location.
    internal void ObserveGroundEndpoint(FlightMilestone? endpoint, DateTimeOffset now)
    {
        groundEndpoint = null;
        if (endpoint is null || endpoint.Flight != Flight || endpoint.Runway is not null ||
            Current is not { Owner: ControllerPosition.Ground, Status: ClearanceStatus.Active } active ||
            endpoint.Airport != (active.Phase == FlightPhase.TaxiIn ? Flight.Destination : Flight.Origin) ||
            (active.Instruction.Kind, active.Phase, endpoint.Kind) is not
                ((ClearanceKind.Pushback, FlightPhase.Pushback, FlightMilestoneKind.PushbackStopped) or
                 (ClearanceKind.Taxi, FlightPhase.TaxiOut, FlightMilestoneKind.HoldingPoint) or
                 (ClearanceKind.Taxi, FlightPhase.TaxiIn, FlightMilestoneKind.StandReached)))
            return;

        var live = flight.Inputs.Observe(now);
        if (ReferenceEquals(endpoint.Observation.Sample, live.Sample) &&
            ReferenceEquals(endpoint.Observation.Binding, live.Binding) &&
            endpoint.Observation.SourceRevision == live.SourceRevision &&
            BoundStop(live, now) && live.LastGroundMotion > active.UpdatedAt)
            groundEndpoint = (active, live);
    }

    private bool BoundStop(FlightObservation live, DateTimeOffset now) =>
        live is { Mode: TrackingMode.Simulator, Binding: not null,
            Sample: { Simulator.CanCorrelate: true, OnGround: true, GroundSpeedKnots: <= 1 } sample } &&
        ReferenceEquals(issuedGroundBinding, live.Binding) && MatchesGroundSource(live, now) &&
        sample.IsUsable(now) && now - sample.At <= TimeSpan.FromSeconds(3);

    private bool GroundCompletionAllowed(ClearanceRecord active, DateTimeOffset now)
    {
        if (active.Instruction.Kind is not (ClearanceKind.Pushback or ClearanceKind.Taxi)) return true;
        var live = flight.Inputs.Observe(now);
        // Legacy untagged rehearsal frames only. A tagged but uncorrelatable simulator
        // (including missing load events) is never granted this compatibility path.
        if (!requireGroundEndpoints && live is { Mode: TrackingMode.Simulator, Sample.Simulator: null } &&
            ReferenceEquals(issuedGroundBinding, live.Binding) && MatchesGroundSource(live, now)) return true;
        return groundEndpoint is { } proof && ReferenceEquals(proof.Active, active) &&
            BoundStop(live, now) && live.LastGroundMotion == proof.Stop.LastGroundMotion &&
            now - proof.Stop.Sample!.At <= TimeSpan.FromSeconds(3);
    }
}
