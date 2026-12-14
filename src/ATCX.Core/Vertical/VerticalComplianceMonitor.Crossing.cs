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
        VerticalPlanInput input, ProcedureConstraintResult? crossing, double? indicatedSpeedKnots = null,
        ProcedureCrossingObservation? observation = null)
    {
        var frame = Read(session, now, input);
        if (crossing is null && observation is null) return Assess(frame, VerticalComplianceAlert.None, null);

        // Compare against the live session again, not just the provider's view. The same
        // timestamp and sample object may reappear after a disconnect with a new binding.
        var flight = session.ObservedFlight;
        var latest = flight.Inputs.Observe(now);
        if (!frame.Plan.NavigationRouteVerified || frame.Sample is null || crossing is null ||
            observation is null || !crossing.Applies(observation) ||
            observation.Frame.EvaluatedAt != now || observation.Frame.Flight != flight.Flight ||
            observation.Frame.Phase != flight.Phase || !ReferenceEquals(observation.Frame.Navigation, flight.Navigation) ||
            !ReferenceEquals(observation.Frame.Observation.Sample, frame.Sample) ||
            !ReferenceEquals(latest.Sample, frame.Sample) ||
            !ReferenceEquals(observation.Frame.Observation.Binding, latest.Binding) ||
            observation.Frame.Observation.SourceRevision != latest.SourceRevision ||
            observation.Frame.Observation.Mode != latest.Mode)
            return Assess(frame, VerticalComplianceAlert.ConstraintsUnavailable,
                crossing is { IsVerified: false } ? crossing.Message : "当前过点、航段或航路版本未核验。");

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
