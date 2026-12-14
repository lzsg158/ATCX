using ATCX.Core.Control;

namespace ATCX.Core.Vertical;

public sealed partial class VerticalComplianceMonitor
{
    /// <summary>
    /// Supply a freshly resolved restriction at the current crossing only, not a future leg.
    /// IAS must come from the same observation. Never substitute ground speed or a planned speed.
    /// A crossing is not a new target, nor a permanent floor for the rest of the descent.
    /// </summary>
    public VerticalComplianceReport Evaluate(ClearanceSession session, DateTimeOffset now,
        VerticalPlanInput input, ProcedureConstraintResult? crossing, double? indicatedSpeedKnots = null)
    {
        var frame = Read(session, now, input);
        if (crossing is null) return Assess(frame, VerticalComplianceAlert.None, null);
        if (!frame.Plan.NavigationRouteVerified ||
            !crossing.Applies(session.Flight, session.ObservedFlight.Navigation, now))
            return Assess(frame, VerticalComplianceAlert.ConstraintsUnavailable,
                crossing.IsVerified ? "过点限制已过期或与当前航班、航路或 AIRAC 不符。" : crossing.Message);

        var alerts = VerticalComplianceAlert.None;
        var message = crossing.Message;
        if (frame.Sample is { } sample)
        {
            if (!crossing.AllowsAltitude(sample.AltitudeFeet))
            {
                alerts |= VerticalComplianceAlert.AltitudeViolation;
                message += "过点高度超出已核验限制。";
            }
            if (crossing.MinSpeedKnots.HasValue || crossing.MaxSpeedKnots.HasValue)
            {
                if (indicatedSpeedKnots is not (> 0 and <= 1500))
                {
                    alerts |= VerticalComplianceAlert.IndicatedSpeedUnavailable;
                    message += "指示空速缺失或无效，无法判断速度符合性。";
                }
                else if (!crossing.AllowsSpeed(indicatedSpeedKnots.Value))
                {
                    alerts |= VerticalComplianceAlert.SpeedViolation;
                    message += "过点指示空速超出已核验限制。";
                }
            }
        }
        return Assess(frame, alerts, message);
    }
}
