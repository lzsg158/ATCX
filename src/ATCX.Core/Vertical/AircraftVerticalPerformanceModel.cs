namespace ATCX.Core.Vertical;

public sealed record AircraftVerticalPerformancePoint(
    double AltitudeFeet,
    double GrossWeightKg,
    double ClimbRateFpm,
    double DescentRateFpm);

public enum PerformanceUnits { Unknown, FeetKgKnotsFpm }
public enum PerformanceSource { Unknown, Synthetic, External }
public enum SpeedReference { Unknown, GroundSpeed, IndicatedAirspeed, TrueAirspeed }

/// <summary>Source and usage rights are metadata, not proof of authorization.</summary>
public sealed record PerformanceProvenance(
    string Source, string License, string Version, PerformanceUnits Units, PerformanceSource Kind);

public sealed record AircraftVerticalPerformanceProfile(
    string AircraftType,
    double MinimumGrossWeightKg,
    double MaximumGrossWeightKg,
    IReadOnlyList<AircraftVerticalPerformancePoint> Points,
    PerformanceProvenance? Provenance = null);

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
    bool TelemetryFresh,
    string? AircraftType = null,
    SpeedReference SpeedReference = SpeedReference.GroundSpeed);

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
    string Message)
{
    public bool IsClearance => false;
    public PerformanceProvenance? Provenance { get; init; }
}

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

    // No external performance data ships with the simulator. A trusted host must verify
    // the exact aircraft, grid contents, usage rights and version against its own registry.
    private readonly Func<AircraftVerticalPerformanceProfile, bool>? _verifyExternal;

    public AircraftVerticalPerformanceModel(Func<AircraftVerticalPerformanceProfile, bool>? verifyExternal = null)
        => _verifyExternal = verifyExternal;

    public AircraftVerticalPerformanceEstimate Evaluate(
        AircraftVerticalPerformanceProfile? profile,
        AircraftVerticalPerformanceInput input) =>
        EstimatePath(profile, input, planningOnly: false, out _);

    // The planner needs unrounded time, not a rounded distance or a made-up clearance.
    internal AircraftVerticalPerformanceEstimate EstimatePath(
        AircraftVerticalPerformanceProfile? profile, AircraftVerticalPerformanceInput input,
        bool planningOnly, out double? pathMinutes)
    {
        pathMinutes = null;
        ArgumentNullException.ThrowIfNull(input);
        var callsign = string.IsNullOrWhiteSpace(input.Callsign) ? "UNKNOWN" : input.Callsign.Trim();

        if (input.Phase is not (VerticalFlightPhase.Climb or VerticalFlightPhase.Descent))
            return Result(callsign, profile?.AircraftType ?? "UNKNOWN", AircraftPerformanceStatus.NotApplicable,
                null, null, null, null, null, "当前飞行阶段不适用常规爬升/下降性能估算。");

        if (profile?.Points is not null)
            profile = profile with { Points = Array.AsReadOnly(profile.Points.ToArray()) };

        if (!TryValidateProfile(profile, out var profileError))
            return Result(callsign, profile?.AircraftType ?? "UNKNOWN", AircraftPerformanceStatus.NeedsData,
                null, null, null, null, null, profileError);

        if (callsign.Equals("UNKNOWN", StringComparison.OrdinalIgnoreCase) || string.IsNullOrWhiteSpace(input.AircraftType) ||
            !string.Equals(input.AircraftType.Trim(), profile!.AircraftType.Trim(), StringComparison.OrdinalIgnoreCase) ||
            input.SpeedReference != SpeedReference.GroundSpeed)
            return Result(callsign, profile!.AircraftType, AircraftPerformanceStatus.NeedsData,
                null, null, null, null, null, "请核对呼号、机型和实测地速；不得用指示空速或真空速替代地速。");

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

        if (!planningOnly && (!input.HasControllerClearance ||
            input.ClearedAltitudeFeet is not double cleared ||
            !double.IsFinite(cleared) ||
            cleared != target))
            return Result(callsign, profile!.AircraftType, AircraftPerformanceStatus.HoldCurrentClearance,
                null, null, null, null, null, "目标高度未与当前有效管制许可一致；仅保持现行许可，不提供可执行高度建议。");

        var grid = new Grid(profile!);
        var estimatedRate = InterpolateRate(grid, current, weight, input.Phase);
        if (estimatedRate is not double rate || !double.IsFinite(rate) || rate <= 0 || rate > MaxVerticalRateFpm)
            return Result(callsign, profile!.AircraftType, AircraftPerformanceStatus.NeedsData,
                null, null, null, null, null, "机型性能表无法覆盖当前高度和重量，或插值结果无效。");

        var currentVs = input.CurrentVerticalSpeedFpm;
        if (currentVs is double observed &&
            (!double.IsFinite(observed) || Math.Abs(observed) > MaxVerticalRateFpm))
            return Result(callsign, profile!.AircraftType, AircraftPerformanceStatus.NeedsData,
                null, null, null, null, null, "当前垂直速度遥测无效。");

        var minutes = IntegrateMinutes(grid, current, target, weight, input.Phase, rate);
        var alongTrackGs = input.GroundSpeedKnots!.Value; // Measured GS already includes wind.
        var distanceNm = alongTrackGs * minutes / 60d;
        if (!double.IsFinite(minutes) || minutes <= 0 || !double.IsFinite(distanceNm))
            return Result(callsign, profile!.AircraftType, AircraftPerformanceStatus.NeedsData,
                null, null, null, null, null, "机型性能表未覆盖全程高度，或分段估算无效。");

        pathMinutes = minutes;
        double? descentNm = input.Phase == VerticalFlightPhase.Descent
            ? Math.Round(distanceNm, 1, MidpointRounding.AwayFromZero) : null;
        var label = profile!.Provenance!.Kind == PerformanceSource.Synthetic ? "合成测试" : "已核验配置";
        return Result(callsign, profile.AircraftType, AircraftPerformanceStatus.Estimated,
            Math.Round(rate, 1, MidpointRounding.AwayFromZero),
            Math.Round(minutes, 1, MidpointRounding.AwayFromZero), descentNm, null,
            Math.Round(alongTrackGs, 1, MidpointRounding.AwayFromZero),
            $"{label}：垂直速度仅为当前高度估值；按固定重量逐段积分，距离按实测地速估算。不是管制许可。")
            with { Provenance = profile.Provenance };
    }

    // At a fixed weight the interpolated rate is linear between adjacent altitude rows.
    // Integrate |dh| / rate(h) over every crossed interval, including partial endpoints.
    private static double IntegrateMinutes(Grid grid, double current,
        double target, double weight, VerticalFlightPhase phase, double rate)
    {
        var rows = grid.Altitudes.Where(h => h > Math.Min(current, target) && h < Math.Max(current, target));
        var boundaries = current < target ? rows : rows.Reverse();
        double minutes = 0;
        foreach (var next in boundaries.Append(target))
        {
            if (InterpolateRate(grid, next, weight, phase) is not double nextRate || nextRate <= 0)
                return double.NaN;
            var delta = nextRate - rate;
            var height = Math.Abs(next - current);
            minutes += Math.Abs(delta) <= rate * 1e-8
                ? height / ((rate + nextRate) / 2)
                : height * Math.Log(nextRate / rate) / delta;
            current = next;
            rate = nextRate;
        }
        return minutes;
    }

    private sealed class Grid(AircraftVerticalPerformanceProfile profile)
    {
        public readonly double[] Altitudes = profile.Points.Select(p => p.AltitudeFeet).Distinct().Order().ToArray();
        public readonly double[] Weights = profile.Points.Select(p => p.GrossWeightKg).Distinct().Order().ToArray();
        public readonly Dictionary<(double, double), AircraftVerticalPerformancePoint> Points =
            profile.Points.ToDictionary(p => (p.AltitudeFeet, p.GrossWeightKg));
    }

    private static double? InterpolateRate(
        Grid grid,
        double altitude,
        double weight,
        VerticalFlightPhase phase)
    {
        if (!TryBracket(grid.Altitudes, altitude, out var a0, out var a1) ||
            !TryBracket(grid.Weights, weight, out var w0, out var w1))
            return null;

        double Value(double a, double w)
        {
            var point = grid.Points[(a, w)];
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
        var hi = Array.BinarySearch(values, target);
        if (hi < 0) hi = ~hi;
        else
        {
            lower = upper = values[hi];
            return true;
        }
        upper = values[hi];
        lower = hi == 0 ? upper : values[hi - 1];
        return true;
    }

    private bool TryValidateProfile(AircraftVerticalPerformanceProfile? profile, out string error)
    {
        error = "机型性能配置缺失或无效；禁止使用通用固定爬升率替代。";
        if (profile is null || string.IsNullOrWhiteSpace(profile.AircraftType) ||
            profile.Points is null || profile.Points.Count < 4 ||
            !double.IsFinite(profile.MinimumGrossWeightKg) ||
            !double.IsFinite(profile.MaximumGrossWeightKg) ||
            profile.MinimumGrossWeightKg <= 0 ||
            profile.MaximumGrossWeightKg <= profile.MinimumGrossWeightKg)
            return false;

        error = "请核验机型性能数据的来源、使用授权、版本和单位（ft/kg/kt/ft·min⁻¹）。";
        if (profile.Provenance is not { Units: PerformanceUnits.FeetKgKnotsFpm } source ||
            string.IsNullOrWhiteSpace(source.Source) || string.IsNullOrWhiteSpace(source.License) ||
            string.IsNullOrWhiteSpace(source.Version) ||
            source.Kind is not (PerformanceSource.Synthetic or PerformanceSource.External) ||
            string.Equals(profile.AircraftType.Trim(), "UNKNOWN", StringComparison.OrdinalIgnoreCase))
            return false;

        error = "机型性能表不完整、超出范围或坐标重复。";
        if (profile.Points.Any(p => p is null ||
            !double.IsFinite(p.AltitudeFeet) || p.AltitudeFeet < MinAltitudeFeet || p.AltitudeFeet > MaxAltitudeFeet ||
            !double.IsFinite(p.GrossWeightKg) || p.GrossWeightKg < profile.MinimumGrossWeightKg ||
            p.GrossWeightKg > profile.MaximumGrossWeightKg ||
            !double.IsFinite(p.ClimbRateFpm) || p.ClimbRateFpm <= 0 || p.ClimbRateFpm > MaxVerticalRateFpm ||
            !double.IsFinite(p.DescentRateFpm) || p.DescentRateFpm <= 0 || p.DescentRateFpm > MaxVerticalRateFpm))
            return false;

        var altitudes = profile.Points.Select(x => x.AltitudeFeet).Distinct().ToArray();
        var weights = profile.Points.Select(x => x.GrossWeightKg).Distinct().ToArray();
        if (altitudes.Length < 2 || weights.Length < 2 ||
            weights.Min() != profile.MinimumGrossWeightKg || weights.Max() != profile.MaximumGrossWeightKg ||
            profile.Points.Count != (long)altitudes.Length * weights.Length ||
            profile.Points.GroupBy(x => (x.AltitudeFeet, x.GrossWeightKg)).Any(g => g.Count() != 1))
            return false;

        if (source.Kind == PerformanceSource.Synthetic) return true;
        error = "外部性能数据未通过来源、授权及版本核验；请协调确认。";
        try { return _verifyExternal?.Invoke(profile) == true; }
        catch (Exception ex) when (ex is not OutOfMemoryException and not OperationCanceledException)
        {
            error = "外部性能数据核验服务不可用；请报告并重新核验。";
            return false;
        }
    }

    private static bool ValidRange(double? value, double min, double max) =>
        value is double v && double.IsFinite(v) && v >= min && v <= max;

    private static AircraftVerticalPerformanceEstimate Result(
        string callsign, string aircraft, AircraftPerformanceStatus status,
        double? rate, double? minutes, double? descentDistance, double? minutesToTod, double? gs, string message) =>
        new(callsign, aircraft, status, rate, minutes, descentDistance, minutesToTod, gs, message);
}
