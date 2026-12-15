using ATCX.Core.Control;
using ATCX.Core.Domain;
using ATCX.Core.Engine;

namespace ATCX.Core.Continuity;

// These are observations, not instructions. They must come from an explicit
// simulator/airport event; speed or proximity alone cannot identify a runway,
// approach, parking stand or taxi clearance. If unavailable use pilot reports.
public enum FlightMilestoneKind
{
    PushbackStarted, PushbackStopped, TaxiOutStarted, HoldingPoint, TakeoffRoll,
    RejectedTakeoff, ApproachEstablished, FinalEstablished, GoAround, RunwayVacated, ParkedAtStand,
    CrossingStarted, CrossingCompleted,
    // Physical airport + runway direction from the simulation provider, never
    // copied from the clearance. Deliver before Tick on the first ground frame.
    Touchdown,
    // Independent destination-stand observation before closing taxi-in. Not a parking report.
    StandReached
}

public sealed record FlightMilestone(FlightIdentity Flight, long Sequence, FlightObservation Observation,
    FlightMilestoneKind Kind, string? Airport = null, string? Runway = null);

/// <summary>
/// One simulation flight event loop. Call Tick even while idle. FlightContact.Seat
/// names the reporting channel; only Handoffs.Owner can authorize a simulation
/// instruction. Neither reports nor telemetry accept readbacks or transfer control.
/// </summary>
public sealed partial class FlightAutomation
{
    private readonly FlightDialogue dialogue;
    private DateTimeOffset? lastEvent, lastMilestone;
    // Pilot reports can update rehearsal state, never substitute for this physical stop.
    private FlightObservation? pushbackStop;
    private readonly Dictionary<TrackingMode, (long Revision, long Last)> counters = new();

    public FlightContinuityEngine Session { get; }
    public SeatHandoff Handoffs { get; }
    public ClearanceSession Clearances { get; }
    public RunwaySafetyGate Runway { get; }

    // Optional integration with the sector coordinator. Never infer a sector
    // from a flight phase or use a pending transfer as a new clearance owner.
    private bool SectorTransferPending { get; set; }
    partial void InterruptAirspace(DateTimeOffset now);
    partial void AnnounceAirspace(Language language, ref string message);
    partial void CoordinateAirspace(DateTimeOffset now, ref bool managed);
    partial void CheckSectorGate(DateTimeOffset now, ref bool blocked);

    public FlightAutomation(FlightContinuityEngine session,
        Func<ClearanceInstruction, bool>? routeVerified = null,
        RunwaySafetyGate? runway = null, DateTimeOffset? resumedAt = null)
    {
        Session = session ?? throw new ArgumentNullException(nameof(session));
        dialogue = new(session);
        Runway = runway ?? new();
        Handoffs = resumedAt is { } at ? SeatHandoff.Restore(session, at) : new(session.Flight);
        Clearances = new(session, () => Handoffs.Owner,
            () => Handoffs.IsPending || SectorTransferPending, () => Handoffs.Id, routeVerified, Runway);
        Clearances.VerticalOwnerValid = VerticalOwnerValid;
        Clearances.VerticalReentryValid = VerticalReentryValid;
        lastEvent = lastMilestone = resumedAt;
    }

    // Losing the telemetry feed is not a loss of the communications channel.
    public void SetConnected(bool connected, DateTimeOffset now)
    {
        if (!InOrder(now) || Clearances.Connected == connected) return;
        Clearances.SetConnected(connected, now);
        if (Clearances.Connected != connected) return;
        if (!connected)
        {
            reentry = null;
            InterruptAirspace(now);
        }
        Handoffs.Check(now, Clearances.BlocksHandoff, Clearances.Connected);
    }

    public bool Offer(ControllerPosition target, DateTimeOffset now) =>
        CanTransfer(target, now) && Handoffs.Offer(Handoffs.Owner, target, Session.Phase, now,
            Clearances.BlocksHandoff, Clearances.Connected);

    public bool Reject(long id, ControllerPosition by, DateTimeOffset now) =>
        id == Handoffs.Id && Handoffs.Target == by && InOrder(now) && Handoffs.Reject(id, by, now);

    public bool Accept(long id, ControllerPosition by, DateTimeOffset now) =>
        id == Handoffs.Id && Handoffs.Target == by && CanTransfer(by, now) &&
        Handoffs.Accept(id, by, now, Clearances.BlocksHandoff, Clearances.Connected);

    public bool Complete(long id, ControllerPosition by, DateTimeOffset now) =>
        id == Handoffs.Id && Handoffs.Target == by && CanTransfer(by, now) &&
        Handoffs.Complete(id, by, now, Clearances.BlocksHandoff, Clearances.Connected);

    private bool CanTransfer(ControllerPosition to, DateTimeOffset now)
    {
        if (!InOrder(now) || !SeatHandoff.Permitted(Handoffs.Owner, to, Session.Phase)) return false;
        if (Handoffs.Owner == ControllerPosition.Ground && to == ControllerPosition.Tower &&
            Session.Phase == FlightPhase.TaxiOut && !Session.Capture(now).AtHoldingPoint) return false;
        Clearances.Refresh(now);
        var blocked = SectorTransferPending;
        CheckSectorGate(now, ref blocked);
        return !blocked;
    }

    private bool InOrder(DateTimeOffset now)
    {
        if (now < lastEvent || Session.IsLate(now) || Session.Phase == FlightPhase.Parked) return false;
        lastEvent = now;
        return true;
    }

    public FlightContact? Tick(DateTimeOffset now, Language language)
    {
        if (!InOrder(now)) return null;
        var before = Session.Phase;
        var report = Session.Tick(now, language);
        ObserveRunway(before, null, now, language, ref report);
        return Coordinate(report, before != Session.Phase, now, language);
    }

    public FlightContact Receive(string text, Language language, DateTimeOffset now)
    {
        if (!InOrder(now))
            return Session.Contact(lastEvent ?? now, language, "本次报告已忽略。", "Report ignored.");
        var before = Session.Capture(now);
        if (Clearances.Current is { Status: ClearanceStatus.AwaitingReadback or ClearanceStatus.Active or ClearanceStatus.Executing } current)
        {
            var id = Session.Flight.Callsign;
            var words = PilotSpeech.Recognize(text, 1f, language, id);
            if (words is "无法执行" or "unable") Clearances.TryReject(current.Id, id, now);
            if (words is "重复" or "say again") Clearances.TryRequestRepeat(current.Id, id, now);
        }
        var call = dialogue.Receive(text ?? string.Empty, language, now);
        var proposal = before.Phase != Session.Phase ||
            (!before.AtHoldingPoint && Session.Capture(now).AtHoldingPoint);
        ReportRunway(before.Phase, now, language, ref call);
        return Coordinate(call, proposal, now, language)!;
    }

    /// <summary>
    /// Capture Inputs.Observe at event production, not when dispatching a queued
    /// callback. Counters restart per source revision. The mailbox binding prevents
    /// old callbacks crossing a reconnect even if a sample instance is reused.
    /// Touchdown identifies a strip; it does not bypass Tick's multi-frame
    /// confirmation of the landing phase or establish runway vacancy.
    /// </summary>
    public FlightContact? Observe(FlightMilestone? e, DateTimeOffset now, Language language)
    {
        if (e is null || e.Flight != Session.Flight || e.Sequence <= 0 ||
            e.Observation is not { Sample: { } sample, Binding: not null } observed ||
            sample.At <= lastMilestone || !sample.IsUsable(now) || Session.PredatesPhase(sample))
            return null;

        var live = Session.Inputs.Observe(now);
        if (!ReferenceEquals(live.Binding, observed.Binding) || live.Mode != observed.Mode ||
            live.SourceRevision != observed.SourceRevision || !ReferenceEquals(live.Sample, sample) ||
            (counters.TryGetValue(live.Mode, out var previous) &&
                previous.Revision == live.SourceRevision && e.Sequence <= previous.Last) || !InOrder(now))
            return null;

        counters[live.Mode] = (live.SourceRevision, e.Sequence);
        lastMilestone = sample.At;
        var before = Session.Capture(now);
        var moving = sample.GroundSpeedKnots > 1;
        FlightContact? call = null;
        if ((!before.IsHolding && !before.Unable) ||
            e.Kind is FlightMilestoneKind.GoAround or FlightMilestoneKind.RejectedTakeoff
                or FlightMilestoneKind.TakeoffRoll or FlightMilestoneKind.RunwayVacated)
        {
            call = (before.Phase, e.Kind, sample.OnGround) switch
            {
                (FlightPhase.AtStand, FlightMilestoneKind.PushbackStarted, true) when moving =>
                    Session.Report(FlightPhase.Pushback, now, language),
                (FlightPhase.Pushback, FlightMilestoneKind.PushbackStopped, true) when !moving =>
                    Session.GroundReport(false, now, language),
                (FlightPhase.Pushback, FlightMilestoneKind.TaxiOutStarted, true)
                    when before.PushbackComplete && moving =>
                    Session.Report(FlightPhase.TaxiOut, now, language),
                (FlightPhase.TaxiOut, FlightMilestoneKind.HoldingPoint, true) when !moving =>
                    Session.GroundReport(true, now, language),
                (FlightPhase.TaxiOut, FlightMilestoneKind.TakeoffRoll, true)
                    when moving =>
                    Session.Report(FlightPhase.Takeoff, now, language),
                (FlightPhase.Takeoff, FlightMilestoneKind.RejectedTakeoff, true) =>
                    Session.Report(FlightPhase.TaxiOut, now, language),
                (FlightPhase.Descent or FlightPhase.Climb, FlightMilestoneKind.ApproachEstablished, false)
                    when before.Phase == FlightPhase.Descent || before.InGoAround =>
                    Session.Report(FlightPhase.Approach, now, language),
                (FlightPhase.Approach, FlightMilestoneKind.FinalEstablished, false) =>
                    Session.Report(FlightPhase.Final, now, language),
                (FlightPhase.Approach or FlightPhase.Final, FlightMilestoneKind.GoAround, false) =>
                    Session.Report(FlightPhase.Climb, now, language),
                (FlightPhase.Landing, FlightMilestoneKind.RunwayVacated, true) =>
                    Session.Report(FlightPhase.TaxiIn, now, language),
                (FlightPhase.TaxiIn, FlightMilestoneKind.StandReached, true) when !moving =>
                    Session.Contact(now, language),
                (FlightPhase.TaxiIn, FlightMilestoneKind.ParkedAtStand, true) when !moving =>
                    Session.Report(FlightPhase.Parked, now, language),
                _ => null
            };
        }
        if (e.Kind is FlightMilestoneKind.PushbackStopped or FlightMilestoneKind.HoldingPoint or FlightMilestoneKind.StandReached)
            Clearances.ObserveGroundEndpoint(call is null ? null : e, now);
        if (call != null && e.Kind == FlightMilestoneKind.PushbackStopped)
            // Independent stop for a subsequent taxi start (including resumed flights),
            // not authority to complete any previous pushback clearance.
            pushbackStop = live.Mode == TrackingMode.Simulator && sample.Simulator?.CanCorrelate == true &&
                now - sample.At <= TimeSpan.FromSeconds(3) &&
                e.Airport == Session.Flight.Origin && e.Runway is null ? live : null;
        if (before.Phase != Session.Phase && e.Kind is
            FlightMilestoneKind.PushbackStarted or FlightMilestoneKind.TaxiOutStarted)
        {
            if (e.Kind == FlightMilestoneKind.PushbackStarted ||
                (pushbackStop is { Sample: { } stopped } && ReferenceEquals(pushbackStop.Binding, live.Binding) &&
                 pushbackStop.SourceRevision == live.SourceRevision && stopped.At < sample.At &&
                 Clearances.Current is { } taxi && stopped.At <= taxi.IssuedAt))
                Clearances.ObserveGroundStart(e, now);
            pushbackStop = null;
        }
        ObserveRunway(before.Phase, e, now, language, ref call);
        call ??= Session.Contact(now, language, "阶段证据不符，请核对。", "Verify phase evidence.");
        return Coordinate(call, before.Phase != Session.Phase ||
            (!before.AtHoldingPoint && Session.Capture(now).AtHoldingPoint), now, language);
    }

    private FlightContact? Coordinate(FlightContact? call, bool propose, DateTimeOffset now, Language language)
    {
        // Refresh after physical motion, unable or hold. A phase-changing pilot
        // report invalidates a pending permission; it never completes it.
        var message = Clearances.Tick(now, language) ?? string.Empty;
        var hadOffer = Handoffs.IsPending;
        Handoffs.Check(now, Clearances.BlocksHandoff, Clearances.Connected);
        if (Handoffs.Target is { } target && !SeatHandoff.Permitted(Handoffs.Owner, target, Session.Phase))
            Handoffs.Cancel(now);
        var withdrawn = hadOffer && !Handoffs.IsPending;
        bool managed = false;
        CoordinateAirspace(now, ref managed);
        AnnounceAirspace(language, ref message);

        if (propose && !managed && !Handoffs.IsPending && call is not null && Handoffs.Owner != call.Seat)
            Offer(call.Seat, now);
        RecoverHandoff(managed, now, language, ref message);
        if (Session.LastGoAroundAt.HasValue && !VerticalReentryValid(ClearanceKind.Descend, now) &&
            call is not null && Session.Phase is FlightPhase.Climb or FlightPhase.Descent or FlightPhase.Approach)
            message += language == Language.ChineseMandarin
                ? " 复飞前的垂直剖面已取消。报告位置和高度，重新协调，不沿用原下降许可。"
                : " Previous vertical profile withdrawn. Report position and altitude; coordinate again. No prior descent authority.";

        if (call is null && !withdrawn && string.IsNullOrWhiteSpace(message)) return null;
        call ??= Session.Contact(now, language);
        bool zh = language == Language.ChineseMandarin;
        if (!Clearances.Connected && string.IsNullOrWhiteSpace(message))
            message = zh ? "通信中断，保留文字跟进。" : "Communication lost. Continue by text.";
        if (withdrawn)
            message += zh ? " 移交已撤回，原席位保持管制，请重新协调。" :
                " Handoff withdrawn. Original owner retained. Coordinate again.";
        return string.IsNullOrWhiteSpace(message) ? call : call with { Message = call.Message + " " + message.Trim() };
    }
}
