using ATCX.Core.Traffic;
using ATCX.Core.Control;
using ATCX.Core.Domain;
using ATCX.Core.Radio;

namespace ATCX.Core.Continuity;

public enum FlightPhase
{
    AtStand, Pushback, TaxiOut, Takeoff, Climb, Cruise, Descent, Approach, Final, Landing, TaxiIn, Parked
}

public sealed record FlightContact(FlightPhase Phase, ControllerPosition Seat, Language Language,
    TrackingMode Tracking, NavigationMode Navigation, string Message)
{
    public bool IsOperationalClearance => false;
}

/// <summary>One training flight on one event loop. Observations and pilot reports never grant clearances.</summary>
public sealed class FlightContinuityEngine
{
    public ITrafficPicture? Traffic { get; set; }

    public SeatTraffic? ObserveTraffic(DateTimeOffset now) => Traffic is null ? null :
        SeatTraffic.Read(Traffic, holdingPoint ? ControllerPosition.Tower : Prompts[Phase].Item1, now);

    public FlightIdentity Flight { get; }
    public FlightPhase Phase { get; private set; }
    public bool IsHolding { get; private set; }
    public bool Unable { get; private set; }
    public bool InGoAround { get; private set; }
    public DateTimeOffset? LastGoAroundAt { get; private set; }
    internal AltitudeJournal AltitudeHistory { get; set; } = AltitudeJournal.Empty;
    internal Guid AltitudeSession { get; set; }
    public TrainingLevels? Levels { get; init; }
    private TrainingLevels? ApplicableLevels => LastGoAroundAt.HasValue ? null : Levels;
    public FlightInputs Inputs { get; } = new();
    public NavigationEvidence Navigation { get; set; } = new();
    private readonly CallsignPronunciation callsign;
    private DateTimeOffset? lastContact, lastSample, entered, lastTick, progressReminder;
    private static readonly TimeSpan ReminderInterval = TimeSpan.FromMinutes(1);
    internal bool IsLate(DateTimeOffset now) => now < lastContact || now < entered || now < lastTick || now < AltitudeHistory.AsOf;
    internal bool PredatesPhase(FlightSample sample) => sample.At <= entered;
    private (TrackingMode, NavigationMode, Language, bool)? previous;
    private FlightPhase? candidate;
    private bool holdingPoint;
    private bool pushbackComplete;
    private int confirmations;
    private DateTimeOffset? candidateSince;
    private TrackingMode? evidenceSource;
    private long evidenceRevision;

    public FlightContinuityEngine(FlightIdentity flight)
    {
        Flight = flight;
        callsign = new CallsignEngine().Pronounce(flight.Callsign);
    }

    public FlightCheckpoint Capture(DateTimeOffset now)
    {
        if (IsLate(now) || now < lastSample)
            throw new ArgumentOutOfRangeException(nameof(now), "Cannot backdate a flight checkpoint.");
        return new(Flight, Phase, now, IsHolding, Unable, InGoAround, holdingPoint, pushbackComplete,
            LastGoAroundAt, AltitudeHistory);
    }

    // Resume only on explicit confirmation, into a fresh engine. An active flight cannot be rewound.
    public bool TryResume(FlightCheckpoint? checkpoint, DateTimeOffset now, bool confirmed)
    {
        if (!confirmed || checkpoint is null || checkpoint.Flight != Flight ||
            now < checkpoint.CapturedAt || checkpoint.Phase == FlightPhase.Parked ||
            lastContact.HasValue || entered.HasValue || AltitudeSession != Guid.Empty) return false;
        var observation = Inputs.Observe(now);
        if (observation.Mode == TrackingMode.Conflicting ||
            (observation.Sample is { } live && live.OnGround == Airborne(checkpoint.Phase)))
            return false;
        Enter(checkpoint.Phase, now);
        IsHolding = checkpoint.IsHolding;
        Unable = checkpoint.Unable;
        InGoAround = checkpoint.InGoAround;
        // Reentry requires new evidence even if the saved phase had returned to Approach.
        if (checkpoint.LastGoAroundAt.HasValue) LastGoAroundAt = now;
        AltitudeHistory = checkpoint.AltitudeHistory with { AsOf = now };
        holdingPoint = checkpoint.AtHoldingPoint;
        pushbackComplete = checkpoint.PushbackComplete;
        return true;
    }

    private static bool Airborne(FlightPhase phase) =>
        phase is FlightPhase.Climb or FlightPhase.Cruise or FlightPhase.Descent or FlightPhase.Approach or FlightPhase.Final;

    private bool NearTarget(FlightObservation observation) =>
        ApplicableLevels is { Valid: true } levels && observation.Sample is { } sample &&
        Phase is FlightPhase.Climb or FlightPhase.Descent &&
        Math.Abs(sample.AltitudeFeet - (Phase == FlightPhase.Climb ? levels.CruiseFeet : levels.DescentFeet)) <= 100;

    public FlightContact? Tick(DateTimeOffset now, Language language)
    {
        if (Phase == FlightPhase.Parked || IsLate(now)) return null;
        lastTick = now;
        var observation = Inputs.Observe(now);
        var mode = (observation.Mode, Navigation.Compare(Flight), language, NearTarget(observation));
        var reconnected = evidenceSource == observation.Mode && evidenceRevision != observation.SourceRevision;
        if (evidenceSource != observation.Mode || reconnected || observation.Sample is null)
        {
            ResetEvidence();
            // Each source has its own timestamp stream. Never require a replacement
            // adapter's clock/sample sequence to be newer than the failed source's last frame.
            // The phase-entry timestamp still rejects evidence predating the current phase.
            lastSample = null;
        }
        evidenceSource = observation.Mode;
        evidenceRevision = observation.SourceRevision;
        // A hold or "unable" blocks normal advance, but must not hide observed liftoff
        // or touchdown. These transitions record motion; they never authorize it.
        var runwayObservation = Phase is FlightPhase.Takeoff or FlightPhase.Approach or FlightPhase.Final;
        var changed = !InGoAround && (runwayObservation || (!IsHolding && !Unable)) &&
            observation.Sample is { } sample && AutoAdvance(sample, now);
        // A stream of repeated "roger" or malformed reports must not postpone
        // the progress reminder. Only a real milestone or the reminder resets it.
        if (!changed && progressReminder is { } since && now - since >= ReminderInterval)
        {
            progressReminder = now;
            return Contact(now, language, "请核对当前进展及意向。", "Confirm progress and intentions.");
        }
        if (!changed && !reconnected && mode == previous && lastContact.HasValue) return null;
        return Contact(now, language);
    }

    // Only sustained, distinct fresh samples advance unambiguous airborne transitions.
    private bool AutoAdvance(FlightSample sample, DateTimeOffset now)
    {
        if (sample.At <= lastSample || sample.At <= entered) return false;
        if (lastSample is { } last && (sample.At - last).TotalSeconds > 5) ResetEvidence();
        lastSample = sample.At;
        FlightPhase? next = Phase switch
        {
            FlightPhase.Takeoff when !sample.OnGround && sample.VerticalSpeedFpm > 250 => FlightPhase.Climb,
            FlightPhase.Climb when !sample.OnGround && ApplicableLevels is { Valid: true } levels &&
                Math.Abs(sample.AltitudeFeet - levels.CruiseFeet) <= 100 &&
                Math.Abs(sample.VerticalSpeedFpm) <= 100 => FlightPhase.Cruise,
            FlightPhase.Cruise when !sample.OnGround && sample.VerticalSpeedFpm < -300 => FlightPhase.Descent,
            FlightPhase.Approach or FlightPhase.Final when sample.OnGround => FlightPhase.Landing,
            _ => null
        };
        if (next is null) { ResetEvidence(); return false; }
        if (candidate != next) { candidate = next; candidateSince = sample.At; confirmations = 0; }
        if (++confirmations < 3 || sample.At - candidateSince!.Value <
            TimeSpan.FromSeconds(next == FlightPhase.Cruise ? 15 : 2)) return false;
        Enter(next.Value, now);
        return true;
    }

    private void ResetEvidence() { candidate = null; candidateSince = null; confirmations = 0; }
    private void Enter(FlightPhase phase, DateTimeOffset now)
    {
        InGoAround = phase == FlightPhase.Climb && Phase is FlightPhase.Approach or FlightPhase.Final;
        if (InGoAround) LastGoAroundAt = now;
        IsHolding = false;
        holdingPoint = pushbackComplete = false;
        Phase = phase;
        progressReminder = entered = now;
        ResetEvidence();
    }

    // Holding is orthogonal to flight phase. Discard all pre-hold evidence on both edges.
    internal FlightContact SetHolding(bool holding, DateTimeOffset now, Language language)
    {
        if (IsLate(now) || Phase is not
            (FlightPhase.Climb or FlightPhase.Cruise or FlightPhase.Descent or FlightPhase.Approach) ||
            (holding && Inputs.Observe(now).Sample is { OnGround: true }))
            return Contact(now, language, "请核对等待报告。", "Verify holding report. ");
        if (IsHolding != holding)
        {
            IsHolding = holding;
            progressReminder = entered = now;
            ResetEvidence();
        }
        return Contact(now, language);
    }

    internal FlightContact SetUnable(bool unable, DateTimeOffset now, Language language)
    {
        if (IsLate(now) || Phase == FlightPhase.Parked)
            return Contact(now, language, "请核对报告。", "Verify report. ");
        if (Unable != unable)
        {
            Unable = unable;
            progressReminder = entered = now;
            ResetEvidence();
        }
        return Contact(now, language);
    }

    internal FlightContact GroundReport(bool atHoldingPoint, DateTimeOffset now, Language language)
    {
        if (IsLate(now))
            return Contact(now, language, "报告时间早于上次记录，已忽略。", "Report timestamp is older than the last event and was ignored.");
        var expected = atHoldingPoint ? FlightPhase.TaxiOut : FlightPhase.Pushback;
        if (Phase != expected || Inputs.Observe(now).Sample is { OnGround: false })
            return Contact(now, language, "请核对地面位置。", "Verify ground position.");
        if (atHoldingPoint ? !holdingPoint : !pushbackComplete) progressReminder = now;
        if (atHoldingPoint) holdingPoint = true;
        else pushbackComplete = true;
        return Contact(now, language);
    }

    public FlightContact Report(FlightPhase reported, DateTimeOffset now, Language language)
    {
        if (IsLate(now))
            return Contact(now, language, "报告时间早于上次记录，已忽略。", "Report timestamp is older than the last event and was ignored.");
        var sample = Inputs.Observe(now).Sample;
        var airborne = Airborne(reported);
        var next = (int)reported == (int)Phase + 1 && Enum.IsDefined(reported);
        var missed = Phase is FlightPhase.Approach or FlightPhase.Final && reported == FlightPhase.Climb;
        var touchdown = Phase == FlightPhase.Approach && reported == FlightPhase.Landing;
        var shortFlight = Phase == FlightPhase.Climb && reported == FlightPhase.Descent;
        var rejectedTakeoff = Phase == FlightPhase.Takeoff && reported == FlightPhase.TaxiOut;
        if (reported == Phase) return Contact(now, language);
        if (IsHolding && !missed && !touchdown)
            return Contact(now, language, "请先确认退出等待。", "Confirm leaving hold first. ");
        var reapproach = InGoAround && reported == FlightPhase.Approach;
        if (!(next || touchdown || missed || shortFlight || rejectedTakeoff || reapproach) ||
            (sample is not null && sample.OnGround == airborne) ||
            (reported == FlightPhase.Parked && sample is { GroundSpeedKnots: > 1 }))
            return Contact(now, language, "阶段与当前记录不符，请核对。", "Check reported phase.");
        Enter(reported, now);
        return Contact(now, language);
    }

    public FlightContact Contact(DateTimeOffset now, Language language) => Contact(now, language, "", "");

    internal FlightContact Contact(DateTimeOffset now, Language language, string zh, string en)
    {
        if (lastContact is { } previousContact && now < previousContact) now = previousContact;
        if (entered is { } entry && now < entry) now = entry;
        if (lastTick is { } tick && now < tick) now = tick;
        progressReminder ??= now;
        var observation = Inputs.Observe(now);
        var tracking = observation.Mode;
        var nav = Navigation.Compare(Flight);
        previous = (tracking, nav, language, NearTarget(observation));
        lastContact = now;
        var (seat, chinese, english) = Prompts[Phase];
        if (pushbackComplete)
        {
            chinese = "收到推出完成，报告滑行准备情况。";
            english = "Pushback complete, roger. Report ready to taxi.";
        }
        if (holdingPoint)
        {
            seat = ControllerPosition.Tower;
            chinese = "塔台收到等待点报告，此报告本身未签发起飞许可。";
            english = "Tower, holding point report received. No takeoff clearance from this report.";
        }
        bool cn = language == Language.ChineseMandarin;
        string caution = tracking switch
        {
            TrackingMode.PilotReports => cn ? "遥测不可用，按机组报告跟进。" : "Telemetry unavailable. Using pilot reports. ",
            TrackingMode.Conflicting => cn ? "遥测不一致，请核对。" : "Telemetry disagreement. Verify position. ",
            _ => ""
        };
        if (nav == NavigationMode.Mismatch)
            caution += cn ? "导航资料不一致，不指定程序。" : "Navigation mismatch. No procedure assigned. ";
        else if (nav is NavigationMode.Partial or NavigationMode.Unavailable)
            caution += cn ? "导航资料缺失或不完整，不指定程序。" : "Navigation missing or incomplete. No procedure assigned. ";
        if (ApplicableLevels is { } levels && levels.Valid && Phase is FlightPhase.Climb or FlightPhase.Descent)
        {
            var target = Phase == FlightPhase.Climb ? levels.CruiseFeet : levels.DescentFeet;
            var height = observation.Sample?.AltitudeFeet;
            var climb = Phase == FlightPhase.Climb;
            if (height.HasValue && (climb ? height + 100 < target : height - 100 > target))
            {
                chinese = $"模拟{(climb ? "爬升" : "下降")}目标{target}英尺，仅供计划，不是许可，请报告当前高度。";
                english = $"Simulated {(climb ? "climb" : "descent")} target {target} feet. Planning only, not a clearance. Report current altitude.";
            }
            else if (height.HasValue && Math.Abs(height.Value - target) <= 100)
            {
                chinese = climb ? "已接近训练目标高度，确认进入巡航。" : "已接近训练目标高度，报告进近准备情况。";
                english = climb ? "Near training target. Confirm established in cruise." : "Near training target. Report ready for approach.";
            }
        }
        // Brief the next vertical exercise in advance, without asserting the aircraft has started it.
        if (ApplicableLevels is { Valid: true } briefing && observation.Sample is { } live)
        {
            if (Phase == FlightPhase.Takeoff && live.AltitudeFeet < briefing.CruiseFeet)
            {
                chinese = $"离地后模拟爬升目标{briefing.CruiseFeet}英尺，仅供计划，不是许可，报告离地。";
                english = $"After departure, simulated climb target {briefing.CruiseFeet} feet. Planning only, not a clearance. Report airborne.";
            }
            if (Phase == FlightPhase.Cruise && live.AltitudeFeet > briefing.DescentFeet)
            {
                chinese = $"预计模拟下降目标{briefing.DescentFeet}英尺，仅供计划，不是许可，报告下降准备情况。";
                english = $"Expect simulated descent target {briefing.DescentFeet} feet. Planning only, not a clearance. Advise ready for descent.";
            }
        }
        // A go-around must not replay the original departure climb target.
        if (InGoAround)
        {
            chinese = "收到复飞，报告通过高度及再次进近意向。";
            english = "Going around, roger. Report passing altitude and intentions.";
        }
        if (IsHolding)
        {
            chinese = "收到等待报告，退出等待时报告。";
            english = "Holding report received. Report leaving hold.";
        }
        if (Unable && Phase != FlightPhase.Parked)
        {
            chinese = "收到无法执行，报告当前状态和意向。";
            english = "Unable, roger. Report present status and intentions.";
        }
        var text = cn ? $"训练，{callsign.Chinese}，{zh}{caution}{chinese}"
                      : $"Training, {callsign.English}, {en} {caution}{english}";
        return new(Phase, seat, language, tracking, nav, text);
    }

    private static readonly Dictionary<FlightPhase, (ControllerPosition, string, string)> Prompts = new()
    {
        [FlightPhase.AtStand] = (ControllerPosition.Clearance, "核对飞行计划，报告推出准备情况。", "Verify flight plan. Report ready for pushback."),
        [FlightPhase.Pushback] = (ControllerPosition.Ground, "报告推出完成及滑行准备情况。", "Report pushback complete and ready to taxi."),
        [FlightPhase.TaxiOut] = (ControllerPosition.Ground, "报告到达跑道等待点，核实跑道状态。", "Report at the holding point. Verify runway status."),
        [FlightPhase.Takeoff] = (ControllerPosition.Tower, "报告离地及通过高度。", "Report airborne and passing altitude."),
        [FlightPhase.Climb] = (ControllerPosition.Departure, "报告通过高度和预计巡航高度。", "Report passing altitude and planned cruising level."),
        [FlightPhase.Cruise] = (ControllerPosition.Center, "报告预计下降点，准备下降时通知。", "Report estimated top of descent. Advise when ready for descent."),
        [FlightPhase.Descent] = (ControllerPosition.Center, "报告下降通过高度及进近意向。", "Report passing altitude and approach intentions."),
        [FlightPhase.Approach] = (ControllerPosition.Approach, "报告最后进近或复飞。", "Report on final or going around."),
        [FlightPhase.Final] = (ControllerPosition.Tower, "报告接地或复飞，阶段提示不构成着陆许可。", "Report touchdown or go-around. This prompt is not a landing clearance."),
        [FlightPhase.Landing] = (ControllerPosition.Tower, "报告脱离跑道。", "Report runway vacated."),
        [FlightPhase.TaxiIn] = (ControllerPosition.Ground, "核对机位，停稳后报告。", "Verify stand. Report parked."),
        [FlightPhase.Parked] = (ControllerPosition.Ground, "收到到位报告，本次训练结束。", "Parking report received. Training complete.")
    };
}
