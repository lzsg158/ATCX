using ATCX.Core.Continuity;
using ATCX.Core.Engine;

namespace ATCX.Core.Control;

public sealed partial class ClearanceSession
{
    private sealed record Movement(ClearanceKind Kind, string Airport, string Runway,
        DateTimeOffset Started, RunwaySafetyGate.Occupation Hold);

    private RunwaySafetyGate.Lease? runwayLease;
    // A late position can reveal a different landing strip after we have
    // already protected the assignment. Neither hold proves the other's exit.
    private readonly List<Movement> movements = new();
    private Movement? movement => movements.FirstOrDefault();
    private bool unverifiedLandingNotice;
    internal ClearanceKind? Moving => movement?.Kind;

    /// <summary>Only a typed runway operation, never a taxi/arrival advisory or pilot report,
    /// can request a runway reservation. All three still need exact pilot readback.</summary>
    public bool TryIssueRunway(long id, ClearanceKind kind, string runway, RunwaySafetyGate gate,
        DateTimeOffset now)
    {
        if (runwaySession.Retired) return Deny(ClearanceFailure.RunwayNotReserved);
        if (kind is not (ClearanceKind.Cross or ClearanceKind.Takeoff or ClearanceKind.Land))
            return Deny(ClearanceFailure.InvalidParameters);

        if (gate is null || (sharedGate != null && !ReferenceEquals(sharedGate, gate)))
            return Deny(ClearanceFailure.RunwayNotReserved);

        var airport = flight.Phase is FlightPhase.Final or FlightPhase.TaxiIn
            ? Flight.Destination : Flight.Origin;
        var lease = gate.Prepare(airport, runway, kind == ClearanceKind.Cross, now);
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

        // A link change, readback or cancellation may run before the heartbeat.
        // Protect a fresh grounded frame before Finish releases the reservation,
        // even then. Never call BeginRunway here: it can re-enter Finish.
        void Release(DateTimeOffset at)
        {
            if (kind == ClearanceKind.Land && movement is null &&
                flight.Inputs.Observe(at).Sample is { OnGround: true } ground && ground.At > now &&
                gate.Occupy(airport, runway, null, at, runwaySession) is { } hold)
            {
                movements.Add(new(kind, airport, runway, ground.At, hold));
                unverifiedLandingNotice = true;
            }
            lease.Release(at);
        }

        // Holding still is an issue/readback prerequisite, not an execution condition.
        if (!IssueCore(id, new ClearanceInstruction(kind, Runway: runway), lease.Context, now,
                () => Ready(now) && lease.Reserve(),
                at => (Current?.Status != ClearanceStatus.AwaitingReadback || Ready(at)) && lease.Validate(at),
                Release)) return false;
        runwayLease = lease;
        return true;
    }

    // Called only after FlightAutomation has accepted the event's flight, source,
    // timestamp and sequence. Do not run ordinary phase validation between the
    // observed phase change and this transition.
    internal bool BeginRunway(RunwaySafetyGate gate, ClearanceKind kind, FlightObservation observation,
        string? airport, string? runway, DateTimeOffset now, bool reported = false)
    {
        if (runwaySession.Retired || IsLate(now)) return false;
        if (movement is { } active)
        {
            if (kind != ClearanceKind.Land || active.Kind != kind || reported ||
                observation.Sample is not { OnGround: true } touchdown ||
                !RunwaySafetyGate.Identified(airport, runway)) return false;

            // Never consume another authorization on a later position. A change
            // of direction invalidates authority even on the same physical strip.
            var index = movements.FindIndex(m => RunwaySafetyGate.SameStrip(
                m.Airport, m.Runway, airport!, runway!));
            if (index >= 0)
            {
                var prior = movements[index];
                if (touchdown.At < prior.Started) return false;
                if (prior.Runway != runway) InterruptRunway(now);
                else Advance(now);
                movements[index] = prior with { Runway = runway!, Started = touchdown.At };
                return Current?.Status == ClearanceStatus.Executing;
            }
            InterruptRunway(now);
        }
        var lease = runwayLease;
        var sample = observation.Sample;
        var eligible = !reported && Connected && Current is { Status: ClearanceStatus.Active } instruction &&
            instruction.Instruction.Kind == kind && instruction.Owner == owner() &&
            instruction.OwnerRevision == ownerRevision() && !handoffPending() && !flight.Unable &&
            !flight.IsHolding && now < instruction.ExpiresAt && sample?.At > instruction.UpdatedAt &&
            (observation.Mode, observation.SourceRevision) == observedSource &&
            ReferenceEquals(issuedBinding, observation.Binding);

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
            var hold = gate.Occupy(airport, runway, eligible ? lease : null, now, runwaySession);
            if (hold != null)
            {
                movements.Add(new(kind, airport, runway, sample?.At ?? now, hold));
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
            ReferenceEquals(issuedBinding, live.Binding) &&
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
        if (runwaySession.Retired || IsLate(now)) return false;
        var running = movements.Find(m => m.Kind == kind &&
            (airborne || (m.Airport == airport && m.Runway == runway)));
        if (running is null || sample.At <= running.Started) return false;
        Advance(now);
        if (Current?.Status == ClearanceStatus.Executing)
            Finish(ClearanceStatus.Completed, now);
        running.Hold.Vacate(now);
        movements.Remove(running);
        return true;
    }
}
