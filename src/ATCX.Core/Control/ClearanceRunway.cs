using ATCX.Core.Continuity;
using ATCX.Core.Engine;

namespace ATCX.Core.Control;

public sealed partial class ClearanceSession
{
    private sealed record Movement(ClearanceKind Kind, string Airport, string Runway,
        DateTimeOffset Started, RunwaySafetyGate.Occupation Hold);

    private RunwaySafetyGate.Lease? runwayLease;
    private Movement? movement;
    internal ClearanceKind? Moving => movement?.Kind;

    /// <summary>Only a typed runway operation, never a taxi/arrival advisory or pilot report,
    /// can request a runway reservation. All three still need exact pilot readback.</summary>
    public bool TryIssueRunway(long id, ClearanceKind kind, string runway, RunwaySafetyGate gate,
        DateTimeOffset now)
    {
        if (kind is not (ClearanceKind.Cross or ClearanceKind.Takeoff or ClearanceKind.Land))
            return Deny(ClearanceFailure.InvalidParameters);

        if (sharedGate != null && !ReferenceEquals(sharedGate, gate))
            return Deny(ClearanceFailure.RunwayNotReserved);

        var airport = flight.Phase is FlightPhase.Final or FlightPhase.TaxiIn
            ? Flight.Destination : Flight.Origin;
        var lease = gate?.Prepare(airport, runway, kind == ClearanceKind.Cross, now);
        if (lease is null) return Deny(ClearanceFailure.RunwayNotReserved);

        // IssueCore/Advance also check owner, phase, on-ground/airborne telemetry, handoff
        // and expiry. Check the existing continuity checkpoint; don't infer holding from taxi.
        bool Ready(DateTimeOffset at)
        {
            try
            {
                var checkpoint = flight.Capture(at);
                return kind != ClearanceKind.Takeoff || (checkpoint.AtHoldingPoint &&
                    flight.Inputs.Observe(at).Sample is { OnGround: true, GroundSpeedKnots: <= 1 });
            }
            catch (ArgumentOutOfRangeException) { return false; } // event predates the flight
        }

        // Holding still is an issue/readback prerequisite, not an execution condition.
        if (!IssueCore(id, new ClearanceInstruction(kind, Runway: runway), lease.Context, now,
                () => Ready(now) && lease.Reserve(),
                at => (Current?.Status != ClearanceStatus.AwaitingReadback || Ready(at)) && lease.Validate(at),
                lease.Release)) return false;
        runwayLease = lease;
        return true;
    }

    // Called only after FlightAutomation has accepted the event's flight, source,
    // timestamp and sequence. Do not run ordinary phase validation between the
    // observed phase change and this transition.
    internal bool BeginRunway(RunwaySafetyGate gate, ClearanceKind kind, FlightObservation observation,
        string? airport, string? runway, DateTimeOffset now, bool reported = false)
    {
        if (movement is not null || IsLate(now)) return false;
        var lease = runwayLease;
        var sample = observation.Sample;
        var eligible = !reported && Connected && Current is { Status: ClearanceStatus.Active } instruction &&
            instruction.Instruction.Kind == kind && instruction.Owner == owner() &&
            instruction.OwnerRevision == ownerRevision() && !handoffPending() && !flight.Unable &&
            !flight.IsHolding && now < instruction.ExpiresAt && sample?.At > instruction.UpdatedAt &&
            (observation.Mode, observation.SourceRevision) == observedSource;

        // A trusted explicit position takes precedence over the assigned strip.
        // With only a report/unknown position, protect the assigned strip but
        // never infer execution. With no assignment or identity there is no strip to lock.
        if (!RunwaySafetyGate.Identified(airport, runway))
        {
            airport = lease?.Context.AirportIcao;
            runway = lease?.Context.ActiveRunway;
            eligible = false;
        }
        if (airport != null && runway != null)
        {
            var hold = gate.Occupy(airport, runway, eligible ? lease : null, now);
            if (hold != null)
            {
                movement = new(kind, airport, runway, sample?.At ?? now, hold);
                if (hold.Authorized)
                {
                    lastEvent = now;
                    Current = Current! with { Status = ClearanceStatus.Executing, UpdatedAt = now };
                    OnTransition();
                    return true;
                }
            }
        }
        InterruptRunway(now);
        return false;
    }

    private bool ExecutionValid(DateTimeOffset now)
    {
        var live = flight.Inputs.Observe(now);
        return live.Sample != null && (live.Mode, live.SourceRevision) == observedSource &&
            runwayLease?.Intact(now) == true && movement?.Kind switch
            {
                ClearanceKind.Cross => flight.Phase == Current!.Phase && live.Sample.OnGround,
                ClearanceKind.Takeoff => flight.Phase is FlightPhase.Takeoff or FlightPhase.Climb,
                ClearanceKind.Land => flight.Phase is FlightPhase.Final or FlightPhase.Landing or FlightPhase.TaxiIn,
                _ => false
            };
    }

    internal void InterruptRunway(DateTimeOffset now)
    {
        if (!Open || IsLate(now)) return;
        Advance(now);
        if (Open) Finish(ClearanceStatus.Interrupted, now);
    }

    // Only corroborated physical exit frees the strip. A cancellation, expiry,
    // rejected departure, link failure or pilot report can end authority but
    // cannot turn a physical hold into a reusable vacancy.
    internal bool EndRunway(ClearanceKind kind, FlightSample sample, DateTimeOffset now,
        string? airport = null, string? runway = null, bool airborne = false)
    {
        if (IsLate(now) || movement is not { } running || running.Kind != kind ||
            sample.At <= running.Started || (!airborne &&
                (running.Airport != airport || running.Runway != runway))) return false;
        Advance(now);
        if (Current?.Status == ClearanceStatus.Executing)
            Finish(ClearanceStatus.Completed, now);
        running.Hold.Vacate(now);
        movement = null;
        return true;
    }
}
