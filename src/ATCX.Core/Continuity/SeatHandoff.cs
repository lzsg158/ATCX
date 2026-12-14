using ATCX.Core.Acc;
using ATCX.Core.Domain;

namespace ATCX.Core.Continuity;

internal enum HandoffInterruption { Rejected, Expired, Disconnected, Clearance }
internal sealed record InterruptedOffer(ControllerPosition Target, FlightPhase Phase,
    DateTimeOffset At, HandoffInterruption Cause);

/// <summary>
/// One training flight, serialized on the flight event loop. A phase change or pilot
/// report can suggest another seat but cannot accept an offer or transfer authority.
/// The caller supplies the live clearance and link guards on every transition.
/// </summary>
public sealed class SeatHandoff
{
    private AccHandoffCoordinator? workflow;
    private DateTimeOffset lastEvent;
    private FlightPhase offeredIn;
    // Reason is transient (a successful Check clears it). Keep the retry intent
    // independently until a fresh offer, or the event loop discards it.
    internal InterruptedOffer? Interrupted { get; private set; }
    internal void ForgetInterruption() => Interrupted = null;

    public SeatHandoff(FlightIdentity flight)
    {
        ArgumentNullException.ThrowIfNull(flight);
        ArgumentException.ThrowIfNullOrWhiteSpace(flight.Callsign);
        Flight = flight;
    }

    // Called only for a confirmed, resumed training flight. Use the existing
    // phase/holding-point seat map on a temporary engine, so restoring ownership
    // neither emits a contact nor consumes the live session's heartbeat.
    public static SeatHandoff Restore(FlightContinuityEngine session, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(session);
        var snapshot = session.Capture(now);
        var resumed = new FlightContinuityEngine(session.Flight);
        if (!resumed.TryResume(snapshot, now, confirmed: true))
            throw new InvalidOperationException("A finished training flight cannot resume control.");
        return new(session.Flight)
        {
            Owner = resumed.Contact(now, Language.InternationalEnglish).Seat,
            lastEvent = now
        };
    }

    public FlightIdentity Flight { get; }
    public ControllerPosition Owner { get; private set; } = ControllerPosition.Clearance;
    public ControllerPosition? Target { get; private set; }
    public HandoffWorkflow? Pending => workflow?.GetAll().Single();
    public bool IsPending => workflow is not null;
    public long Id { get; private set; }
    public string Reason { get; private set; } = string.Empty;

    // Destination milestone, or the phase immediately before it when transferring
    // in preparation for a clearance (e.g. the ground-verified holding point).
    public static bool Permitted(ControllerPosition from, ControllerPosition to, FlightPhase phase) =>
        (from, to, phase) switch
        {
            (ControllerPosition.Clearance, ControllerPosition.Ground,
                FlightPhase.AtStand or FlightPhase.Pushback or FlightPhase.TaxiOut) => true,
            (ControllerPosition.Ground, ControllerPosition.Tower,
                FlightPhase.TaxiOut or FlightPhase.Takeoff or FlightPhase.TaxiIn) => true,
            (ControllerPosition.Tower, ControllerPosition.Ground,
                FlightPhase.TaxiOut or FlightPhase.TaxiIn) => true,
            (ControllerPosition.Tower, ControllerPosition.Departure, FlightPhase.Climb) => true,
            (ControllerPosition.Departure, ControllerPosition.Center,
                FlightPhase.Climb or FlightPhase.Cruise or FlightPhase.Descent) => true,
            (ControllerPosition.Center, ControllerPosition.Approach,
                FlightPhase.Descent or FlightPhase.Approach) => true,
            (ControllerPosition.Approach, ControllerPosition.Tower,
                FlightPhase.Final or FlightPhase.Landing) => true,
            (ControllerPosition.Tower, ControllerPosition.Approach,
                FlightPhase.Climb or FlightPhase.Approach) => true,
            (ControllerPosition.Approach, ControllerPosition.Departure, FlightPhase.Climb) => true,
            (ControllerPosition.Departure, ControllerPosition.Approach, FlightPhase.Approach) => true,
            _ => false
        };

    public bool Offer(ControllerPosition from, ControllerPosition to, FlightPhase phase,
        DateTimeOffset now, bool clearancePending, bool connected)
    {
        if (from != Owner || !Permitted(from, to, phase))
            return Fail("Owner or phase mismatch; verify the proposed handoff.");
        if (!Check(now, clearancePending, connected))
        {
            // A valid first proposal can itself be blocked. Do not move its
            // retry clock on repeated requests or queue a late event.
            if (now == lastEvent && (!connected || clearancePending) &&
                (Interrupted is not { } prior || prior.Target != to || prior.Phase != phase))
                Interrupted = new(to, phase, now, !connected
                    ? HandoffInterruption.Disconnected : HandoffInterruption.Clearance);
            return false;
        }
        if (IsPending) return Fail("Another offer is in progress; maintain current ownership.");

        // Each retry is an independent workflow, even after rejection by the same seat.
        // Empty frequency is intentional: a seat name is not a verified radio assignment.
        Id++;
        workflow = new AccHandoffCoordinator();
        workflow.UpdateRecommendations([new HandoffRecommendation(Flight.Callsign,
            from.ToString(), to.ToString(), string.Empty, $"Training handoff {from} → {to}.")
            { TrackId = Id.ToString(System.Globalization.CultureInfo.InvariantCulture) }], now);
        Interrupted = null;
        offeredIn = phase;
        Target = to;
        lastEvent = now;
        Reason = string.Empty;
        return true;
    }

    public bool Accept(long id, ControllerPosition by, DateTimeOffset now, bool clearancePending, bool connected) =>
        Change(id, by, AccHandoffStatus.Accepted, now, clearancePending, connected);

    public bool Complete(long id, ControllerPosition by, DateTimeOffset now, bool clearancePending, bool connected) =>
        Change(id, by, AccHandoffStatus.Completed, now, clearancePending, connected);

    public bool Reject(long id, ControllerPosition by, DateTimeOffset now) =>
        Change(id, by, AccHandoffStatus.Rejected, now, false, true);

    private bool Change(long id, ControllerPosition by, AccHandoffStatus status,
        DateTimeOffset now, bool clearancePending, bool connected)
    {
        if (!IsPending || id != Id || Target != by)
            return Fail("Unknown handoff or wrong receiving seat.");
        if (!Check(now, clearancePending, connected)) return false;
        if (!workflow!.TrySetStatus("#" + Pending!.TrackId, status, now))
            return Fail("Invalid handoff transition; check receiver acceptance.");

        lastEvent = now;
        Reason = string.Empty;
        if (status == AccHandoffStatus.Completed) Owner = by;
        if (status == AccHandoffStatus.Rejected)
        {
            Interrupted = new(by, offeredIn, now, HandoffInterruption.Rejected);
            Reason = "Handoff rejected; original owner retained.";
        }
        if (status != AccHandoffStatus.Accepted) Clear();
        return true;
    }

    // Call on a heartbeat and on clearance, radio or availability changes. No
    // acceptance survives a lost link, blocking clearance, or expired offer.
    public bool Check(DateTimeOffset now, bool clearancePending, bool connected)
    {
        if (now < lastEvent) return Fail("Out-of-order handoff event ignored.");
        lastEvent = now;
        if (!connected || clearancePending)
        {
            if (Target is { } target)
                Interrupted = new(target, offeredIn, now, !connected
                    ? HandoffInterruption.Disconnected : HandoffInterruption.Clearance);
            Clear();
            return Fail(!connected ? "Communication unavailable; reconnect and coordinate again."
                : "Resolve outstanding clearance before transfer.");
        }
        if (Pending is { } pending && now - pending.CreatedAtUtc >= TimeSpan.FromMinutes(1))
        {
            Interrupted = new(Target!.Value, offeredIn, now, HandoffInterruption.Expired);
            Clear();
            return Fail("Handoff expired; request a new offer.");
        }
        Reason = string.Empty;
        return true;
    }

    public bool Cancel(DateTimeOffset now) => Cancel(Id, now);

    public bool Cancel(long id, DateTimeOffset now)
    {
        if (!IsPending || Id != id || now < lastEvent) return Fail("No matching current offer.");
        lastEvent = now;
        Clear();
        Reason = "Handoff withdrawn; original owner retained.";
        return true;
    }

    private void Clear()
    {
        workflow = null;
        Target = null;
    }

    private bool Fail(string reason)
    {
        Reason = reason;
        return false;
    }
}
