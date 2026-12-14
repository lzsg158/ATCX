namespace ATCX.Core.Vertical;

public sealed record AircraftVerticalPerformancePoint(
    double AltitudeFeet,
    double GrossWeightKg,
    double ClimbRateFpm,
    double DescentRateFpm);

public sealed record AircraftVerticalPerformanceProfile(
    string AircraftType,
    double MinimumGrossWeightKg,
    double MaximumGrossWeightKg,
    IReadOnlyList<AircraftVerticalPerformancePoint> Points);

public sealed record AircraftVerticalPerformanceInput(
    string Callsign,
    VerticalFlightPhase Phase,
    double? CurrentAltitudeFeet,
    double? TargetAltitudeFeet,
    double? GrossWeightKg,
    double? GroundSpeedKnots,
    double? AlongTrackWindKnots,
    double? CurrentVerticalSpeedFpm,
    double? ClearedAltitudeFeet,
    bool HasControllerClearance,
    bool TelemetryFresh);

public enum AircraftPerformanceStatus
{
    Estimated,
    NeedsData,
    HoldCurrentClearance,
    NotApplicable
}

public sealed record AircraftVerticalPerformanceEstimate(
    string Callsign,
    string AircraftType,
    AircraftPerformanceStatus Status,
    double? EstimatedVerticalSpeedFpm,
    double? EstimatedMinutesToTargetAltitude,
    double? EstimatedDescentDistanceNm,
    double? EstimatedMinutesToTod,
    double? AlongTrackGroundSpeedKnots,
    bool IsClearance,
    string Message);

/// <summary>
/// Aircraft-profile-based vertical performance estimator. It interpolates a supplied,
/// validated aircraft performance grid by altitude and gross weight. Results are advisory
/// estimates only; they never create, amend or execute ATC clearances.
/// </summary>
public sealed class AircraftVerticalPerformanceModel
{
    private const double MinAltitudeFeet = -2000;
    private const double MaxAltitudeFeet = 60000;
    private const double MinGroundSpeedKnots = 60;
    private const double MaxGroundSpeedKnots = 650;
    private const double MaxWindKnots = 200;
    private const double MaxVerticalRateFpm = 8000;

    public AircraftVerticalPerformanceEstimate Evaluate(
        AircraftVerticalPerformanceProfile? profile,
        AircraftVerticalPerformanceInput input)
    {
        ArgumentNullException.ThrowIfNull(input);
        var callsign = string.IsNullOrWhiteSpace(input.Callsign) ? "UNKNOWN" : input.Callsign.Trim();

        if (input.Phase is not (VerticalFlightPhase.Climb or VerticalFlightPhase.Descent))
            return Result(callsign, profile?.AircraftType ?? "UNKNOWN", AircraftPerformanceStatus.NotApplicable,
                null, null, null, null, null, "当前飞行阶段不适用常规爬升/下降性能估算。");

        if (!TryValidateProfile(profile, out var profileError))
            return Result(callsign, profile?.AircraftType ?? "UNKNOWN", AircraftPerformanceStatus.NeedsData,
                null, null, null, null, null, profileError);

        if (!input.TelemetryFresh ||
            !ValidRange(input.CurrentAltitudeFeet, MinAltitudeFeet, MaxAltitudeFeet) ||
            !ValidRange(input.TargetAltitudeFeet, MinAltitudeFeet, MaxAltitudeFeet) ||
            !ValidRange(input.GrossWeightKg, profile!.MinimumGrossWeightKg, profile.MaximumGrossWeightKg))
            return Result(callsign, profile!.AircraftType, AircraftPerformanceStatus.NeedsData,
                null, null, null, null, null, "遥测过期或高度/重量数据缺失、无效；不生成性能估算。");

        if (!ValidRange(input.GroundSpeedKnots, MinGroundSpeedKnots, MaxGroundSpeedKnots) ||
            input.AlongTrackWindKnots is not double wind || !double.IsFinite(wind) ||
            Math.Abs(wind) > MaxWindKnots)
            return Result(callsign, profile!.AircraftType, AircraftPerformanceStatus.NeedsData,
                null, null, null, null, null, "地速或沿航迹风数据无效；不计算时间及 TOD 估算。");

        var current = input.CurrentAltitudeFeet!.Value;
        var target = input.TargetAltitudeFeet!.Value;
        var weight = input.GrossWeightKg!.Value;
        if (input.Phase == VerticalFlightPhase.Climb && target <= current ||
            input.Phase == VerticalFlightPhase.Descent && target >= current)
            return Result(callsign, profile!.AircraftType, AircraftPerformanceStatus.NotApplicable,
                null, null, null, null, null, "目标高度方向与当前飞行阶段不一致。");

        if (!input.HasControllerClearance ||
            input.ClearedAltitudeFeet is not double cleared ||
            !double.IsFinite(cleared) ||
            Math.Abs(cleared - target) > 1)
            return Result(callsign, profile!.AircraftType, AircraftPerformanceStatus.HoldCurrentClearance,
                null, null, null, null, null, "目标高度未与当前有效管制许可一致；仅保持现行许可，不提供可执行高度建议。");

        var estimatedRate = InterpolateRate(profile!, current, weight, input.Phase);
        if (estimatedRate is not double rate || !double.IsFinite(rate) || rate <= 0 || rate > MaxVerticalRateFpm)
            return Result(callsign, profile!.AircraftType, AircraftPerformanceStatus.NeedsData,
                null, null, null, null, null, "机型性能表无法覆盖当前高度和重量，或插值结果无效。");

        var currentVs = input.CurrentVerticalSpeedFpm;
        if (currentVs is double observed &&
            (!double.IsFinite(observed) || Math.Abs(observed) > MaxVerticalRateFpm))
            return Result(callsign, profile!.AircraftType, AircraftPerformanceStatus.NeedsData,
                null, null, null, null, null, "当前垂直速度遥测无效。");

        var remaining = Math.Abs(target - current);
        var minutes = remaining / rate;
        var alongTrackGs = input.GroundSpeedKnots!.Value + wind;
        if (alongTrackGs < MinGroundSpeedKnots || alongTrackGs > MaxGroundSpeedKnots)
            return Result(callsign, profile!.AircraftType, AircraftPerformanceStatus.NeedsData,
                null, null, null, null, null, "风修正后的沿航迹地速超出可信范围。");

        double? todNm = null;
        double? minutesToTod = null;
        if (input.Phase == VerticalFlightPhase.Descent)
        {
            // A performance-based descent-distance estimate: distance = groundspeed * time / 60.
            // This is a level-wind, constant-rate planning approximation, not a procedure constraint.
            todNm = Math.Round(alongTrackGs * minutes / 60d, 1, MidpointRounding.AwayFromZero);
            minutesToTod = 0;
        }

        return Result(callsign, profile!.AircraftType, AircraftPerformanceStatus.Estimated,
            Math.Round(rate, 1, MidpointRounding.AwayFromZero),
            Math.Round(minutes, 1, MidpointRounding.AwayFromZero), todNm, minutesToTod,
            Math.Round(alongTrackGs, 1, MidpointRounding.AwayFromZero),
            "基于机型性能表、当前高度和重量的参考估算；不替代飞行手册、FMS、程序限制或管制许可。");
    }

    private static double? InterpolateRate(
        AircraftVerticalPerformanceProfile profile,
        double altitude,
        double weight,
        VerticalFlightPhase phase)
    {
        var altitudes = profile.Points.Select(x => x.AltitudeFeet).Distinct().Order().ToArray();
        var weights = profile.Points.Select(x => x.GrossWeightKg).Distinct().Order().ToArray();
        if (!TryBracket(altitudes, altitude, out var a0, out var a1) ||
            !TryBracket(weights, weight, out var w0, out var w1))
            return null;

        double Value(double a, double w)
        {
            var point = profile.Points.Single(x => x.AltitudeFeet == a && x.GrossWeightKg == w);
            return phase == VerticalFlightPhase.Climb ? point.ClimbRateFpm : point.DescentRateFpm;
        }

        var q00 = Value(a0, w0);
        var q01 = Value(a0, w1);
        var q10 = Value(a1, w0);
        var q11 = Value(a1, w1);
        var wt = w0 == w1 ? 0 : (weight - w0) / (w1 - w0);
        var at = a0 == a1 ? 0 : (altitude - a0) / (a1 - a0);
        var low = q00 + (q01 - q00) * wt;
        var high = q10 + (q11 - q10) * wt;
        return low + (high - low) * at;
    }

    private static bool TryBracket(double[] values, double target, out double lower, out double upper)
    {
        lower = upper = 0;
        if (values.Length == 0 || target < values[0] || target > values[^1])
            return false;
        var hi = Array.FindIndex(values, x => x >= target);
        if (hi < 0) return false;
        upper = values[hi];
        lower = hi == 0 ? upper : values[hi - 1];
        return true;
    }

    private static bool TryValidateProfile(AircraftVerticalPerformanceProfile? profile, out string error)
    {
        error = "机型性能配置缺失或无效；禁止使用通用固定爬升率替代。";
        if (profile is null || string.IsNullOrWhiteSpace(profile.AircraftType) ||
            profile.Points is null || profile.Points.Count < 4 ||
            !double.IsFinite(profile.MinimumGrossWeightKg) ||
            !double.IsFinite(profile.MaximumGrossWeightKg) ||
            profile.MinimumGrossWeightKg <= 0 ||
            profile.MaximumGrossWeightKg <= profile.MinimumGrossWeightKg)
            return false;

        if (profile.Points.Any(p =>
            !double.IsFinite(p.AltitudeFeet) || p.AltitudeFeet < MinAltitudeFeet || p.AltitudeFeet > MaxAltitudeFeet ||
            !double.IsFinite(p.GrossWeightKg) || p.GrossWeightKg < profile.MinimumGrossWeightKg ||
            p.GrossWeightKg > profile.MaximumGrossWeightKg ||
            !double.IsFinite(p.ClimbRateFpm) || p.ClimbRateFpm <= 0 || p.ClimbRateFpm > MaxVerticalRateFpm ||
            !double.IsFinite(p.DescentRateFpm) || p.DescentRateFpm <= 0 || p.DescentRateFpm > MaxVerticalRateFpm))
            return false;

        var altitudes = profile.Points.Select(x => x.AltitudeFeet).Distinct().ToArray();
        var weights = profile.Points.Select(x => x.GrossWeightKg).Distinct().ToArray();
        if (altitudes.Length < 2 || weights.Length < 2 ||
            profile.Points.Count != altitudes.Length * weights.Length ||
            profile.Points.GroupBy(x => (x.AltitudeFeet, x.GrossWeightKg)).Any(g => g.Count() != 1))
            return false;

        return true;
    }

    private static bool ValidRange(double? value, double min, double max) =>
        value is double v && double.IsFinite(v) && v >= min && v <= max;

    private static AircraftVerticalPerformanceEstimate Result(
        string callsign, string aircraft, AircraftPerformanceStatus status,
        double? rate, double? minutes, double? descentDistance, double? minutesToTod, double? gs, string message) =>
        new(callsign, aircraft, status, rate, minutes, descentDistance, minutesToTod, gs, false, message);
}
