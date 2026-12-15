using ATCX.Core.Acc;
using ATCX.Core.Recording;
using ATCX.Core.Control;
using ATCX.Core.Domain;
using ATCX.Core.Engine;

namespace ATCX.Core.Continuity;

/// <summary>Immutable pre-dispatch view, not a second clearance authority. A new
/// object is created for each poll (including after a confirmed resume).</summary>
public sealed record SimulationFrame(FlightCheckpoint State, NavigationEvidence Navigation,
    FlightObservation Observation, ControllerPosition Owner, ControllerPosition? Target,
    long HandoffId, AccHandoffStatus? HandoffStatus, ClearanceRecord? Current,
    bool Connected, ClearanceKind? AwaitingReview)
{
    public long LastAltitudeId { get; init; }
    public VerticalIssuer? VerticalOwner { get; init; }
    public bool AwaitingVerticalReentry { get; init; }
}

/// <summary>Trusted, local simulation adapter only. Both methods must be nonblocking.
/// Poll may return one explicit input for exactly this frame, or null when idle.
/// Never re-stamp queued inputs, infer receiver acceptance/readback from time or
/// movement, or treat matching AIRAC labels as a reviewed route reference.</summary>
public interface ISimulationController
{
    // A controller may request a fixed, bilingual continuity prompt only.
    // No free text, credentials or permission are carried by this flag.
    bool RouteReviewPending => false;
    SimulationInput? Poll(SimulationFrame frame);
    bool VerifyReference(FlightIdentity flight, NavigationEvidence navigation, ClearanceInstruction instruction);
}

/// <summary>Independent nonblocking simulator adapter, registered explicitly.
/// Reuse that provider across windows, but resolve the simulator's stable scenario
/// and aircraft identities anew on each start. Never derive them from UI fields,
/// a flight plan, callsign or clearance. Return null when uncertain.</summary>
public interface ISimulationRunwayProvider : IRunwayExitProvider
{
    RunwayActor? Identify(FlightIdentity flight);
}

public abstract record SimulationInput(SimulationFrame Frame)
{
    public sealed record Issue(SimulationFrame Frame, long Id, ClearanceInstruction Instruction,
        OperationalContext? Context, VerticalIssuer? By = null) : SimulationInput(Frame);
    public sealed record AmendAltitude(SimulationFrame Frame, long ExpectedId, long NewId,
        ClearanceInstruction Instruction, OperationalContext? Context, VerticalIssuer By) : SimulationInput(Frame);
    public sealed record ReviewVertical(SimulationFrame Frame, VerticalIssuer By) : SimulationInput(Frame);
    public sealed record IssueRunway(SimulationFrame Frame, long Id, ClearanceKind Kind,
        string Runway) : SimulationInput(Frame);
    public sealed record Readback(SimulationFrame Frame, long Id, string Callsign,
        ClearanceInstruction Echo, OperationalContext? Context) : SimulationInput(Frame);
    public sealed record Finish(SimulationFrame Frame, long Id,
        OperationalContext? Context, VerticalIssuer? By = null) : SimulationInput(Frame);
    public sealed record Cancel(SimulationFrame Frame, long Id, VerticalIssuer? By = null) : SimulationInput(Frame);
    public sealed record Offer(SimulationFrame Frame, ControllerPosition To) : SimulationInput(Frame);
    public sealed record Respond(SimulationFrame Frame, long Id, ControllerPosition By,
        AccHandoffStatus Response) : SimulationInput(Frame);
    public sealed record Link(SimulationFrame Frame, bool Connected) : SimulationInput(Frame);
    public sealed record Publish(SimulationFrame Frame, RunwayEvidence Evidence) : SimulationInput(Frame);
    public sealed record Withdraw(SimulationFrame Frame, string Airport, string Runway) : SimulationInput(Frame);
    public sealed record Movement(SimulationFrame Frame, FlightMilestone Milestone) : SimulationInput(Frame);
}

/// <summary>Single-threaded simulation host. All authority/evidence checks remain in
/// FlightAutomation, its ClearanceSession and shared runway gate. There is no default
/// controller, generated procedure, plan-to-clearance conversion or scripted reply.</summary>
public sealed class SimulationControllerDriver
{
    private readonly ISimulationController? source;
    private ClearanceKind? awaitingReview;
    private bool verificationFailed;
    private bool recoveryBound, reportedPending, closed;

    public FlightAutomation Automation { get; }
    public FlightRecorder Recorder { get; }

    public SimulationControllerDriver(FlightContinuityEngine session, ISimulationController? source = null,
        RunwaySafetyGate? runway = null, DateTimeOffset? resumedAt = null, int recordingCapacity = 32768)
    {
        this.source = source;
        bool Verify(ClearanceInstruction instruction)
        {
            try { return source?.VerifyReference(session.Flight, session.Navigation, instruction) == true; }
            catch (Exception) { verificationFailed = true; return false; }
        }
        Automation = new(session, Verify, runway, resumedAt);
        Automation.Clearances.RequireGroundEndpoints();
        Recorder = new(Automation, recordingCapacity);
        Automation.Clearances.Recorder = Recorder;
    }

    public bool BindRunwayRecovery(ISimulationRunwayProvider provider, DateTimeOffset now)
    {
        if (closed || recoveryBound) return false;
        RunwayActor? actor;
        try { actor = provider.Identify(Automation.Session.Flight); }
        catch (Exception) { return false; }
        recoveryBound = actor is not null && Automation.Clearances.BindRunwayRecovery(provider, actor, now);
        return recoveryBound;
    }

    // Final disposal only. A link interruption alone is not a session handover.
    public void Close(DateTimeOffset now)
    {
        if (closed) return;
        closed = true;
        Automation.SetConnected(false, now);
        Automation.Clearances.RetireRunwaySession(now);
        Recorder.Observe(Automation, now, closing: true);
    }

    public FlightContact Receive(string text, Language language, DateTimeOffset now)
    {
        ObjectDisposedException.ThrowIf(closed, this);
        var previous = Automation.Clearances.Current;
        var call = Automation.Receive(text, language, now);
        TrackReview(previous);
        Recorder.Observe(Automation, now, call, pilot: true);
        return Explain(call);
    }

    public FlightContact? Tick(DateTimeOffset now, Language language)
    {
        var session = Automation.Session;
        if (closed || session.IsLate(now) || session.Phase == FlightPhase.Parked) return null;
        var control = Automation.Clearances;
        // Separate from Poll/Publish. No controller frame, ordinary clear picture
        // or pilot report is an exit observation for an abandoned occupation.
        var recovered = recoveryBound && control.RunwayRecoveryPending && control.TryRecoverRunway(now);
        var seats = Automation.Handoffs;
        var frame = new SimulationFrame(session.Capture(now), session.Navigation, session.Inputs.Observe(now),
            seats.Owner, seats.Target, seats.Id, seats.Pending?.Status, control.Current,
            control.Connected, awaitingReview)
        {
            LastAltitudeId = control.LastAltitudeId,
            VerticalOwner = Automation.CurrentVerticalIssuer(now),
            AwaitingVerticalReentry = Automation.AwaitingVerticalReentryAt(now)
        };
        SimulationInput? input = null;
        verificationFailed = false;
        var promptRoute = false;
        try
        {
            input = source?.Poll(frame);
            if (input is null && frame.State.Phase == FlightPhase.AtStand &&
                frame.Owner == ControllerPosition.Clearance && frame.Target is null &&
                frame.AwaitingReview is null && source?.RouteReviewPending == true)
            {
                awaitingReview = ClearanceKind.Route;
                promptRoute = true;
            }
        }
        catch (Exception)
        {
            // Fail closed; recovery requires an explicit link-up and fresh inputs.
            Automation.SetConnected(false, now);
        }

        FlightContact? movement = null;
        var accepted = true;
        if (input is not null)
        {
            if (!ReferenceEquals(input.Frame, frame))
                accepted = control.DeclineVerticalEnvelope(input, now, ClearanceFailure.OutOfOrder);
            else if (input is SimulationInput.Offer or SimulationInput.Respond or
                SimulationInput.Issue { Instruction.Kind: ClearanceKind.Route } ||
                input is SimulationInput.Finish && frame.Current?.Instruction.Kind == ClearanceKind.Route)
                accepted = DecisionFrameCurrent(frame, now) && Dispatch(input, now);
            else if (input is SimulationInput.Movement observation)
            {
                movement = Automation.Observe(observation.Milestone, now, language);
                accepted = movement is not null;
            }
            else accepted = Dispatch(input, now);
        }

        // Always run the heartbeat, including on provider faults and invalid input.
        var heartbeat = Automation.Tick(now, language);
        var call = movement ?? heartbeat;
        if (promptRoute) call ??= session.Contact(now, language);
        if (movement is not null && heartbeat is not null && movement.Message != heartbeat.Message)
            call = movement with { Message = movement.Message + " " + heartbeat.Message };

        if (input is SimulationInput.Issue { Instruction.Kind: ClearanceKind.Route or ClearanceKind.Approach } issue &&
            ReferenceEquals(issue.Frame, frame) && !accepted && control.Current?.Status is not
                (ClearanceStatus.AwaitingReadback or ClearanceStatus.Active or ClearanceStatus.Executing))
            awaitingReview = issue.Instruction.Kind;
        TrackReview(frame.Current);

        var zh = language == Language.ChineseMandarin;
        string? notice = null;
        if (verificationFailed)
            notice = zh ? "核验服务不可用，请报告位置并重新核验。" :
                "Verification unavailable. Report position and request a fresh review.";
        else if (!accepted)
            notice = input switch
            {
                SimulationInput.IssueRunway => zh ? "跑道许可未签发，请核实跑道和交通后重新申请。" :
                    "Runway clearance withheld. Verify runway and traffic before a new request.",
                SimulationInput.Offer or SimulationInput.Respond => zh ? "移交未生效，请核对当前席位并重新协调。" :
                    "Handoff action declined. Check ownership and coordinate again.",
                _ => zh ? "输入未生效，请核对当前状态后重新提交。" :
                    "Input declined. Check current state and submit fresh input."
            };
        else if (input is SimulationInput.Offer or SimulationInput.Respond)
            notice = zh ? $"当前管制席位：{seats.Owner}。请核对移交状态。" :
                $"Current owner: {seats.Owner}. Check handoff status.";
        if (recovered)
            notice = (notice is null ? "" : notice + " ") + (zh
                ? "已核验遗留占用的脱离证据，仍须重新核实跑道状态。"
                : "Prior runway exit evidence verified. A fresh runway assessment is still required.");
        var pending = control.RunwayRecoveryPending;
        if (pending && !reportedPending) call ??= session.Contact(now, language);
        reportedPending = pending;
        if (notice is not null)
        {
            call ??= session.Contact(now, language);
            call = call with { Message = call.Message + " " + notice };
        }
        Recorder.Observe(Automation, now, call, input: input, accepted: accepted);
        return call is null ? null : Explain(call);
    }

    // Track only the kind to re-request, never a rejected reference. A new
    // review and explicit re-issue are required even after navigation recovers.
    private void TrackReview(ClearanceRecord? previous)
    {
        var phase = Automation.Session.Phase;
        if (Automation.Clearances.Current is { Instruction.Kind: ClearanceKind.Route or ClearanceKind.Approach } item)
        {
            if (item.Status == ClearanceStatus.Interrupted && item != previous)
                awaitingReview = item.Instruction.Kind;
            if (item.Status is ClearanceStatus.AwaitingReadback or ClearanceStatus.Active)
                awaitingReview = null;
        }
        if (awaitingReview == ClearanceKind.Route && phase != FlightPhase.AtStand ||
            awaitingReview == ClearanceKind.Approach && phase is not (FlightPhase.Approach or FlightPhase.Descent))
            awaitingReview = null;
    }

    private FlightContact Explain(FlightContact call)
    {
        var zh = call.Language == Language.ChineseMandarin;
        if (Automation.Clearances.RunwayRecoveryPending)
            call = call with { Message = call.Message + (zh
                ? " 存在未核验的遗留跑道占用，相关跑道仍锁定，需独立脱离证据。"
                : " Unverified prior runway occupancy. Affected strip remains locked pending independent exit evidence.") };
        if (call.Phase == FlightPhase.Parked) return call;
        string? note = null;
        if (source is null)
            note = zh ? "未接入模拟管制器，仅按机组报告跟进；请报告位置和意向。" :
                "No simulation controller. Report position and intentions; advisory only.";
        else if (awaitingReview is not null || call.Navigation != NavigationMode.MatchingLabels &&
            call.Phase is FlightPhase.AtStand or FlightPhase.Descent or FlightPhase.Approach)
        {
            var route = call.Phase == FlightPhase.AtStand;
            note = zh ? (route ? "航路许可暂缓。" : "进近许可暂缓。") + "请报告位置和意向，核对资料后重新申请。" :
                (route ? "Route" : "Approach") + " clearance withheld. Report position and intentions, verify data and request a new review.";
        }
        return note is null ? call : call with { Message = call.Message + " " + note };
    }

    // A callback can return the original frame while its source, navigation
    // or seat has changed during Poll. Never rebase a decision onto that state.
    // Advisory/manual workflows with unchanged empty observations stay valid.
    private bool DecisionFrameCurrent(SimulationFrame frame, DateTimeOffset now)
    {
        var session = Automation.Session;
        var seats = Automation.Handoffs;
        var live = session.Inputs.Observe(now);
        return !closed && !session.IsLate(now) && frame.State.Phase == session.Phase &&
            frame.State.IsHolding == session.IsHolding && frame.State.Unable == session.Unable &&
            frame.State.LastGoAroundAt == session.LastGoAroundAt &&
            ReferenceEquals(frame.Navigation, session.Navigation) &&
            ReferenceEquals(frame.Current, Automation.Clearances.Current) &&
            frame.Connected == Automation.Clearances.Connected && frame.Owner == seats.Owner &&
            frame.Target == seats.Target && frame.HandoffId == seats.Id &&
            frame.HandoffStatus == seats.Pending?.Status && frame.Observation.Mode == live.Mode &&
            frame.Observation.SourceRevision == live.SourceRevision &&
            ReferenceEquals(frame.Observation.Sample, live.Sample) &&
            ReferenceEquals(frame.Observation.Binding, live.Binding);
    }

    private bool Dispatch(SimulationInput input, DateTimeOffset now)
    {
        var control = Automation.Clearances;
        // Frame identity rejects queued callbacks; attribution additionally rejects
        // a command routed from an old seat or old sector on a fresh poll. Never
        // stamp a delayed message with the current frame's owner in the adapter.
        bool Signed(VerticalIssuer? by) =>
            (by is not null && by == input.Frame.VerticalOwner && by == Automation.CurrentVerticalIssuer(now)) ||
            control.DeclineVerticalEnvelope(input, now, ClearanceFailure.Unauthorized);
        bool CanClose(VerticalIssuer? by) => control.Current?.Instruction.AltitudeFeet is null
            ? by is null : Signed(by);
        switch (input)
        {
            case SimulationInput.Issue x:
                return (x.Instruction?.Kind is not (ClearanceKind.Climb or ClearanceKind.Maintain or ClearanceKind.Descend)
                    || Signed(x.By)) && x.Instruction is not null && control.TryIssue(x.Id, x.Instruction, x.Context, now);
            case SimulationInput.AmendAltitude x:
                return Signed(x.By) && control.TryAmendAltitude(x.ExpectedId, x.NewId, x.Instruction, x.Context, now);
            case SimulationInput.ReviewVertical x:
                return Signed(x.By) && Automation.TryReenterVertical(x.By.Seat, x.By.SeatRevision,
                    input.Frame.Observation, now);
            case SimulationInput.IssueRunway x:
                return control.TryIssueRunway(x.Id, x.Kind, x.Runway, Automation.Runway, now);
            case SimulationInput.Readback x: return control.TryReadback(x.Id, x.Callsign, x.Echo, x.Context, now);
            case SimulationInput.Finish x: return CanClose(x.By) && control.TryComplete(x.Id, x.Context, now);
            case SimulationInput.Cancel x: return CanClose(x.By) && control.TryCancel(x.Id, now);
            case SimulationInput.Offer x: return Automation.Offer(x.To, now);
            case SimulationInput.Respond x:
                return x.Response switch
                {
                    AccHandoffStatus.Accepted => Automation.Accept(x.Id, x.By, now),
                    AccHandoffStatus.Completed => Automation.Complete(x.Id, x.By, now),
                    AccHandoffStatus.Rejected => Automation.Reject(x.Id, x.By, now),
                    _ => false
                };
            case SimulationInput.Link x:
                Automation.SetConnected(x.Connected, now);
                return control.Connected == x.Connected;
            case SimulationInput.Publish x: return Automation.Runway.Publish(x.Evidence, now);
            case SimulationInput.Withdraw x:
                Automation.Runway.Withdraw(x.Airport, x.Runway, now);
                return true;
            default: return false;
        }
    }
}
