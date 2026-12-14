using ATCX.Core.Control;
using ATCX.Core.Domain;

namespace ATCX.Core.Continuity;

public sealed partial class FlightAutomation
{
    private void ObserveRunway(FlightPhase before, FlightMilestone? milestone, DateTimeOffset now,
        Language language, ref FlightContact? call)
    {
        var live = milestone?.Observation ?? Session.Inputs.Observe(now);
        if (live.Sample is not { } sample) return;
        var phase = Session.Phase;
        var taxi = before is FlightPhase.TaxiIn or FlightPhase.TaxiOut;
        var warning = false;
        switch (milestone?.Kind)
        {
            case FlightMilestoneKind.TakeoffRoll when phase == FlightPhase.Takeoff &&
                sample.OnGround && sample.GroundSpeedKnots > 1:
                warning = !Clearances.BeginRunway(Runway, ClearanceKind.Takeoff, live,
                    milestone.Airport, milestone.Runway, now);
                break;
            case FlightMilestoneKind.CrossingStarted when taxi && sample.OnGround && sample.GroundSpeedKnots > 1:
                warning = !Clearances.BeginRunway(Runway, ClearanceKind.Cross, live,
                    milestone.Airport, milestone.Runway, now);
                call = Session.Contact(now, language, "已记录开始穿越。", "Crossing started.");
                break;
            case FlightMilestoneKind.CrossingCompleted when taxi && sample.OnGround:
                if (Clearances.EndRunway(ClearanceKind.Cross, sample, now, milestone.Airport, milestone.Runway))
                    call = Session.Contact(now, language, "已记录穿越完成。", "Crossing finished.");
                else warning = true;
                break;
            case FlightMilestoneKind.RejectedTakeoff when before == FlightPhase.Takeoff && phase == FlightPhase.TaxiOut:
                Clearances.InterruptRunway(now);
                break;
            case FlightMilestoneKind.RunwayVacated when sample.OnGround &&
                phase is FlightPhase.TaxiIn or FlightPhase.TaxiOut:
                var kind = phase == FlightPhase.TaxiIn ? ClearanceKind.Land : ClearanceKind.Takeoff;
                if (Clearances.EndRunway(kind, sample, now, milestone.Airport, milestone.Runway))
                    call ??= Session.Contact(now, language, "已记录脱离跑道。", "Runway exit observed.");
                else warning = true;
                break;
            case FlightMilestoneKind.RunwayVacated when phase == FlightPhase.Climb && !sample.OnGround &&
                Clearances.Moving is ClearanceKind.Takeoff or ClearanceKind.Land:
                // Recovery after a pilot "airborne" report or a go-around during
                // touchdown debounce. Require a new, identified physical exit.
                if (Clearances.EndRunway(Clearances.Moving.Value, sample, now, milestone.Airport, milestone.Runway))
                    call = Session.Contact(now, language, "已核实脱离跑道。", "Runway exit verified.");
                else warning = true;
                break;
            case null when before == FlightPhase.Takeoff && phase == FlightPhase.Climb && !sample.OnGround:
                // Only Tick's sustained climb evidence, never a pilot "airborne" report.
                warning = !Clearances.EndRunway(ClearanceKind.Takeoff, sample, now, airborne: true) ||
                    Clearances.Current?.Status != ClearanceStatus.Completed;
                break;
            case FlightMilestoneKind.Touchdown when sample.OnGround &&
                before is FlightPhase.Approach or FlightPhase.Final or FlightPhase.Landing:
                // Observe has checked flight, source binding, sample and sequence.
                // Only this independent position can match a landing reservation.
                warning = !Clearances.BeginRunway(Runway, ClearanceKind.Land, live,
                    milestone.Airport, milestone.Runway, now);
                if (!warning)
                    call = Session.Contact(now, language, "已核实接地跑道。", "Touchdown runway verified.");
                break;
            case var _ when before is FlightPhase.Approach or FlightPhase.Final && sample.OnGround:
                // OnGround alone proves no location. Protect the assigned strip
                // immediately, but never supply the assignment as physical evidence.
                if (Clearances.Moving == null && Clearances.Current is
                    { Status: ClearanceStatus.Active or ClearanceStatus.AwaitingReadback,
                      Instruction.Kind: ClearanceKind.Land } &&
                    (phase == FlightPhase.Landing || !Session.PredatesPhase(sample)))
                    warning = !Clearances.BeginRunway(Runway, ClearanceKind.Land, live,
                        null, null, now);
                if (phase == FlightPhase.Landing && Clearances.Current?.Status != ClearanceStatus.Executing)
                    warning = true;
                break;
        }
        if (!warning) return;
        call ??= Session.Contact(now, language);
        call = call with { Message = call.Message + (language == Language.ChineseMandarin
            ? " 警告：未授权或未经核实的跑道运动，请核对位置和许可。"
            : " Warning: Unauthorized or unverified runway movement. Verify position and clearance.") };
    }

    // Dialogue may advance the rehearsal, but cannot grant authority or prove
    // vacancy. Protect any assigned strip pending a physical observation.
    private void ReportRunway(FlightPhase before, DateTimeOffset now, Language language, ref FlightContact call)
    {
        if (before == Session.Phase) return;
        if (Session.Phase is FlightPhase.Takeoff or FlightPhase.Landing)
        {
            var kind = Session.Phase == FlightPhase.Takeoff ? ClearanceKind.Takeoff : ClearanceKind.Land;
            Clearances.BeginRunway(Runway, kind, Session.Inputs.Observe(now), null, null, now, reported: true);
        }
        else if (before is not (FlightPhase.Takeoff or FlightPhase.Landing)) return;
        Clearances.InterruptRunway(now);
        call = call with { Message = call.Message + (language == Language.ChineseMandarin
            ? " 仅记录报告，未核实跑道运动，不构成授权或脱离证据。"
            : " Report only. Runway movement unverified; no authority or vacancy established.") };
    }
}
