using ATCX.Core.Acc;
using ATCX.Core.Continuity;
using ATCX.Core.Control;
using ATCX.Core.Domain;

namespace ATCX.Speech.VoicePro;

public enum InstructorAction { Offer, Accept, CompleteHandoff, Issue, RecheckReadback, Cancel, Finish }

/// <summary>Only an independent local instructor may supply these observations.
/// Never fill them from a pilot report, speech, a flight plan or the telemetry sample.</summary>
public sealed record InstructorReview(SimulationFrame Snapshot, InstructorAction Action,
    ControllerPosition ActingSeat, OperationalContext? Evidence = null,
    ClearanceInstruction? Instruction = null, ControllerPosition? OfferTo = null);

/// <summary>
/// A supervised training station. The instructor operates a separate input surface.
/// One immediate flight-loop dispatch, no delayed input or auto-generated readback.
/// Default desktop mode has no instructor and remains advisory. The simulation driver,
/// not this adapter, owns all seat changes, phase gates and permission decisions.
/// </summary>
public sealed class InstructorSimulationController : IVoiceReadbackController
{
    private InstructorReview? pending;
    private (SimulationFrame Frame, OperationalContext Context)? review;
    private long nextId;
    private bool dispatching, closed;
    public SimulationFrame? Latest { get; private set; }

    public void Reset()
    {
        Latest = null;
        pending = null;
        review = null;
        nextId = 0;
    }

    // Dropping the instructor is a controller-link loss, unlike an ASR outage.
    // This instance cannot be revived by starting another flight in the same window.
    public void Close(Action pulse)
    {
        closed = true;
        Reset();
        pulse();
    }

    public void Dispatch(InstructorReview decision, Action pulse)
    {
        ArgumentNullException.ThrowIfNull(decision);
        ArgumentNullException.ThrowIfNull(pulse);
        if (dispatching) throw new InvalidOperationException("Instructor dispatch already active.");
        review = null;
        if (Latest is null || !Matches(decision.Snapshot, Latest)) return;
        dispatching = true;
        pending = decision;
        try { pulse(); }
        finally { pending = null; dispatching = false; }
    }

    private static bool Fresh(SimulationFrame frame, DateTimeOffset now) =>
        frame.Connected && !frame.State.IsHolding && !frame.State.Unable &&
        frame.State.CapturedAt <= now && now - frame.State.CapturedAt <= TimeSpan.FromSeconds(5) &&
        frame.Observation is { Mode: TrackingMode.Simulator, Sample: { Simulator.CanCorrelate: true } sample } &&
        sample.IsUsable(now);

    private static bool Matches(SimulationFrame displayed, SimulationFrame current) =>
        ReferenceEquals(displayed.State.Flight, current.State.Flight) &&
        displayed.State.Phase == current.State.Phase && displayed.State.LastGoAroundAt == current.State.LastGoAroundAt &&
        displayed.Owner == current.Owner && displayed.Target == current.Target &&
        displayed.HandoffId == current.HandoffId && displayed.HandoffStatus == current.HandoffStatus &&
        displayed.VerticalOwner == current.VerticalOwner && displayed.Navigation == current.Navigation &&
        ReferenceEquals(displayed.Current, current.Current) &&
        displayed.Observation.SourceRevision == current.Observation.SourceRevision &&
        displayed.Observation.Sample?.Simulator == current.Observation.Sample?.Simulator &&
        Fresh(displayed, current.State.CapturedAt) && Fresh(current, current.State.CapturedAt);

    public SimulationInput? Poll(SimulationFrame frame)
    {
        if (closed) return frame.Connected ? new SimulationInput.Link(frame, false) : null;
        Latest = frame;
        if (review is { } old && !Matches(old.Frame, frame)) review = null;
        var command = pending;
        pending = null;
        if (command is null || !Matches(command.Snapshot, frame)) return null;
        if (command.Action is InstructorAction.Accept or InstructorAction.CompleteHandoff)
        {
            if (frame.Target is not { } to || command.ActingSeat != to) return null;
            return new SimulationInput.Respond(frame, frame.HandoffId, to,
                command.Action == InstructorAction.Accept ? AccHandoffStatus.Accepted : AccHandoffStatus.Completed);
        }
        if (command.ActingSeat != frame.Owner || frame.Target is not null) return null;
        if (command.Action == InstructorAction.Offer && command.OfferTo is { } receiver)
            return new SimulationInput.Offer(frame, receiver);

        var current = frame.Current;
        var issuer = current?.Instruction.AltitudeFeet is null ? null : frame.VerticalOwner;
        if (command.Action == InstructorAction.Cancel && current is not null)
            return new SimulationInput.Cancel(frame, current.Id, issuer);

        if (command.Evidence is not { Authority: AuthorityMode.AuthorizedSimulation,
            RunwayStatusVerified: true, TrafficPictureFresh: true, WeatherCurrent: true,
            AirportIcao.Length: 4 } context) return null;

        switch (command.Action)
        {
            case InstructorAction.Issue when command.Instruction is { } instruction:
                // There is no independently reviewed airport/route/strip provider here.
                // Do not turn a free-text reference or agreement of cycles into verification.
                if (instruction.Kind is not (ClearanceKind.HoldPosition or ClearanceKind.Climb or
                    ClearanceKind.Maintain or ClearanceKind.Descend)) return null;
                nextId = Math.Max(nextId, Math.Max(frame.LastAltitudeId, current?.Id ?? 0));
                if (nextId >= long.MaxValue - 1) return null;
                return new SimulationInput.Issue(frame, ++nextId, instruction, context,
                    instruction.AltitudeFeet.HasValue ? command.Snapshot.VerticalOwner : null);
            case InstructorAction.RecheckReadback when current is { Status: ClearanceStatus.AwaitingReadback } &&
                current.Owner == frame.Owner && current.OwnerRevision == frame.HandoffId &&
                current.Phase == frame.State.Phase && current.ExpiresAt > frame.State.CapturedAt:
                review = (frame, context);
                break;
            case InstructorAction.Finish when current is { Status: ClearanceStatus.Active }:
                return new SimulationInput.Finish(frame, current.Id, context, issuer);
        }
        return null;
    }

    public bool VerifyReference(FlightIdentity flight, NavigationEvidence navigation,
        ClearanceInstruction instruction) => false;

    public OperationalContext? ReviewReadback(FlightIdentity flight, ClearanceRecord issued, DateTimeOffset now)
    {
        var value = review;
        review = null;
        if (value is not { } approved || Latest is not { } live ||
            !Matches(approved.Frame, live) || !Fresh(approved.Frame, now) ||
            !ReferenceEquals(flight, live.State.Flight) || !ReferenceEquals(issued, live.Current) ||
            now < live.State.CapturedAt || now >= issued.ExpiresAt) return null;
        return approved.Context;
    }
}
