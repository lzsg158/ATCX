using ATCX.Core.Continuity;
using ATCX.Core.Control;

namespace ATCX.Core.Vertical;

[Flags]
public enum VerticalComplianceAlert
{
    None = 0,
    TelemetryUnavailable = 1,
    NoClearance = 2,
    UnauthorizedDescent = 4,
    BelowClearedAltitude = 8,
    AboveClearedAltitude = 16,
    ConstraintsUnavailable = 32,
    AltitudeViolation = 64,
    SpeedViolation = 128,
    IndicatedSpeedUnavailable = 256,
    NavigationUnverified = 512,
    ReentryRequired = 1024
}

public sealed record VerticalComplianceReport(VerticalPlanAdvisory Plan, CruiseAltitudeAdvisory? Cruise,
    VerticalComplianceAlert Alerts, string Message)
{
    public bool IsClearance => false;
}

/// <summary>
/// Observation only. Neither pilot input, planned levels, rate, TOD nor procedure limits
/// confer authority. No targets or samples are cached between evaluations.
/// </summary>
public sealed partial class VerticalComplianceMonitor
{
    private readonly VerticalManagementEngine engine = new();
    private readonly CruiseAltitudeMonitor cruise = new();

    // No active procedure crossing has been supplied.
    public VerticalComplianceReport Evaluate(ClearanceSession session, DateTimeOffset now, VerticalPlanInput input) =>
        Assess(Read(session, now, input), VerticalComplianceAlert.None, null);

    private sealed record Observation(VerticalPlanInput Plan, FlightSample? Sample, ClearanceInstruction? Instruction);

    private static Observation Read(ClearanceSession session, DateTimeOffset now, VerticalPlanInput input)
    {
        ArgumentNullException.ThrowIfNull(session);
        ArgumentNullException.ThrowIfNull(input);
        var flight = session.ObservedFlight;
        var late = session.IsLateObservation(now);
        var before = flight.Inputs.Observe(now);
        var record = session.GetVerifiedAltitude(now);
        var after = flight.Inputs.Observe(now);
        // A concurrent adapter update during authority validation must not splice two frames.
        var sample = !late && ReferenceEquals(before.Binding, after.Binding) &&
            ReferenceEquals(before.Sample, after.Sample) && after.Sample is { OnGround: false, AltitudeFeet: <= 60000 }
            ? after.Sample : null;
        var phase = flight.Phase switch
        {
            FlightPhase.Climb => VerticalFlightPhase.Climb,
            FlightPhase.Cruise => VerticalFlightPhase.Cruise,
            FlightPhase.Descent => VerticalFlightPhase.Descent,
            FlightPhase.Approach or FlightPhase.Final => VerticalFlightPhase.Approach,
            _ => VerticalFlightPhase.OnGround
        };
        if (phase != VerticalFlightPhase.OnGround &&
            (flight.InGoAround || flight.LastGoAroundAt.HasValue &&
                session.VerticalReentryValid?.Invoke(ClearanceKind.Descend, now) != true))
            phase = VerticalFlightPhase.GoAround;

        // A new readback cannot retroactively clear a descent already observed.
        var instruction = record is not null && sample?.At >= record.UpdatedAt &&
            phase != VerticalFlightPhase.OnGround && (phase != VerticalFlightPhase.GoAround ||
                record.Instruction.Kind is ClearanceKind.Climb or ClearanceKind.Maintain)
            ? record.Instruction : null;
        var target = instruction?.AltitudeFeet;
        var towardTarget = instruction?.Kind switch
        {
            ClearanceKind.Climb => phase == VerticalFlightPhase.Climb && sample!.AltitudeFeet < target,
            ClearanceKind.Descend => phase != VerticalFlightPhase.Climb && sample!.AltitudeFeet > target,
            _ => false
        };
        var verifiedRoute = input.NavigationRouteVerified &&
            string.Equals(input.Callsign, flight.Flight.Callsign, StringComparison.OrdinalIgnoreCase) &&
            flight.Navigation?.Compare(flight.Flight) == NavigationMode.MatchingLabels;
        return new(input with
        {
            Callsign = flight.Flight.Callsign, Phase = phase, CurrentAltitudeFeet = sample?.AltitudeFeet,
            GroundSpeedKnots = sample?.GroundSpeedKnots, VerticalSpeedFpm = sample?.VerticalSpeedFpm,
            PositionFresh = sample is not null, NavigationRouteVerified = verifiedRoute,
            ClearedAltitudeFeet = towardTarget ? target : null, HasControllerClearance = towardTarget
        }, sample, instruction);
    }

    private VerticalComplianceReport Assess(Observation frame, VerticalComplianceAlert alerts, string? crossingMessage)
    {
        var (input, sample, instruction) = frame;
        if (input.Phase == VerticalFlightPhase.OnGround)
            return new(engine.Evaluate(input), null, VerticalComplianceAlert.None, "地面阶段不评估空中垂直剖面。");

        var notes = new List<string>();
        var missed = input.Phase == VerticalFlightPhase.GoAround;
        if (missed)
        {
            // No inherited crossing or descent plan. A *new* read-back climb or
            // level restriction is still monitored independently of reentry.
            alerts = VerticalComplianceAlert.ReentryRequired;
            if (instruction is null)
                return new(engine.Evaluate(input), null, alerts, "复飞后原下降目标不再适用，请报告位置和高度并重新协调。");
            notes.Add("正在监控新的复飞高度许可，重新下降前仍须核验进近。");
        }
        else if (crossingMessage is not null) notes.Add(crossingMessage);
        else if (input.Phase == VerticalFlightPhase.Approach)
        {
            alerts |= VerticalComplianceAlert.ConstraintsUnavailable;
            notes.Add("没有已核验的进近过点限制。");
        }
        if (!missed && !input.NavigationRouteVerified)
        {
            alerts |= VerticalComplianceAlert.NavigationUnverified;
            notes.Add("航路或 AIRAC 未核验。");
        }
        if (sample is null)
        {
            alerts |= VerticalComplianceAlert.TelemetryUnavailable;
            notes.Add("遥测缺失、过期或不一致，暂停偏差判断。");
        }
        if (instruction is null)
        {
            alerts |= VerticalComplianceAlert.NoClearance;
            notes.Add("没有适用于本次观测的已核验高度许可。");
        }

        // Do not report an en-route level change as a cruise-level deviation.
        CruiseAltitudeAdvisory? level = null;
        if ((input.Phase == VerticalFlightPhase.Cruise && instruction?.Kind is null or ClearanceKind.Maintain) ||
            (missed && instruction?.Kind == ClearanceKind.Maintain))
        {
            var check = cruise.Evaluate(new(input.Callsign, sample?.AltitudeFeet, instruction?.AltitudeFeet,
                sample is not null, instruction is not null));
            if (!missed) level = check;
            if (check.Status is CruiseAltitudeStatus.BelowClearedAltitude or CruiseAltitudeStatus.AboveClearedAltitude)
            {
                alerts |= check.Status == CruiseAltitudeStatus.BelowClearedAltitude
                    ? VerticalComplianceAlert.BelowClearedAltitude : VerticalComplianceAlert.AboveClearedAltitude;
                notes.Add(check.Message);
            }
        }
        if (sample is not null)
        {
            // A negative observation is a reason to verify, not a command or a change of phase.
            if (sample.VerticalSpeedFpm < 0 && (instruction?.Kind != ClearanceKind.Descend ||
                sample.AltitudeFeet <= instruction.AltitudeFeet))
            {
                alerts |= VerticalComplianceAlert.UnauthorizedDescent;
                notes.Add("检测到未获许可或越过许可边界的下降趋势。");
            }
            if (instruction?.Kind == ClearanceKind.Descend && sample.AltitudeFeet < instruction.AltitudeFeet)
            {
                alerts |= VerticalComplianceAlert.BelowClearedAltitude;
                notes.Add("低于下降许可下限。");
            }
            if (instruction?.Kind == ClearanceKind.Climb && sample.AltitudeFeet > instruction.AltitudeFeet)
            {
                alerts |= VerticalComplianceAlert.AboveClearedAltitude;
                notes.Add("高于爬升许可上限。");
            }
        }

        // Preserve observations but never offer a rate through an unresolved crossing.
        var plan = engine.Evaluate(alerts == VerticalComplianceAlert.None ? input :
            input with { ClearedAltitudeFeet = null, HasControllerClearance = false });
        var message = alerts == VerticalComplianceAlert.None ? level?.Message ?? plan.Message :
            string.Concat(notes) + "请报告位置、高度和指示空速，与当前席位核对。";
        return new(plan, level, alerts, message);
    }
}
