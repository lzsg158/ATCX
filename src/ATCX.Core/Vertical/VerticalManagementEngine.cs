namespace ATCX.Core.Vertical;

public enum VerticalFlightPhase { Unknown, Climb, Cruise, Descent, Approach, GoAround, OnGround }
public enum VerticalAdvisoryStatus { Ready, NeedsData, HoldCurrentClearance, NotApplicable }

public sealed record VerticalPlanInput(
    string Callsign,
    VerticalFlightPhase Phase,
    double? CurrentAltitudeFeet,
    double? PlannedCruiseAltitudeFeet,
    double? ClearedAltitudeFeet,
    double? DestinationElevationFeet,
    double? DistanceToDestinationNm,
    double? GroundSpeedKnots,
    double? VerticalSpeedFpm,
    bool PositionFresh,
    bool NavigationRouteVerified,
    bool TrafficPictureFresh,
    bool WeatherCurrent,
    bool HasControllerClearance);

public sealed record VerticalPlanAdvisory(
    string Callsign,
    VerticalAdvisoryStatus Status,
    double? EstimatedTopOfDescentNm,
    double? EstimatedMinutesToTod,
    double? EstimatedDescentRateFpm,
    double? RemainingAltitudeToLoseFeet,
    string Message,
    bool IsClearance = false);

/// <summary>
/// Training-oriented vertical profile estimator. It never issues or implies an ATC clearance.
/// The 3:1 rule is a planning heuristic only; actual descent planning must account for aircraft,
/// winds, speed restrictions, procedures, terrain, pressure setting and controller instructions.
/// </summary>
public sealed class VerticalManagementEngine
{
    private const double FeetPerNmAtThreeToOne = 1000d / 3d;
    private const double MinimumGroundSpeedKnots = 60d;
    private const double MaximumGroundSpeedKnots = 650d;
    private const double MaximumAltitudeFeet = 60000d;
    private const double MaximumVerticalSpeedFpm = 8000d;

    public VerticalPlanAdvisory Evaluate(VerticalPlanInput input)
    {
        ArgumentNullException.ThrowIfNull(input);
        var callsign = string.IsNullOrWhiteSpace(input.Callsign) ? "UNKNOWN" : input.Callsign.Trim();

        if (input.Phase is VerticalFlightPhase.Unknown or VerticalFlightPhase.OnGround or VerticalFlightPhase.GoAround)
            return NotApplicable(callsign, "当前飞行阶段不适合生成常规下降剖面建议。");

        if (!ValidAltitude(input.CurrentAltitudeFeet) ||
            !ValidAltitude(input.DestinationElevationFeet) ||
            !ValidDistance(input.DistanceToDestinationNm) ||
            !ValidSpeed(input.GroundSpeedKnots))
            return NeedsData(callsign, "缺少或存在无效的高度、目的地距离或地速数据。");

        if (!input.PositionFresh || !input.NavigationRouteVerified)
            return NeedsData(callsign, "位置或航路数据未验证；不计算可执行的下降建议。");

        if (input.Phase == VerticalFlightPhase.Climb)
            return NotApplicable(callsign, "飞机仍处于爬升阶段；继续监控，不生成常规下降建议。");

        var currentAltitude = input.CurrentAltitudeFeet!.Value;
        var destinationElevation = input.DestinationElevationFeet!.Value;
        var distance = input.DistanceToDestinationNm!.Value;
        var groundSpeed = input.GroundSpeedKnots!.Value;
        var altitudeToLose = Math.Max(0, currentAltitude - destinationElevation);

        if (altitudeToLose <= 0)
            return NotApplicable(callsign, "当前高度不高于目的地标高，无常规下降高度需求。");

        var todDistance = altitudeToLose / 1000d * 3d;
        var distanceUntilTod = distance - todDistance;
        var minutesToTod = distanceUntilTod <= 0 ? 0 : distanceUntilTod / groundSpeed * 60d;

        if (input.ClearedAltitudeFeet is not double cleared || !ValidAltitude(cleared))
            return new VerticalPlanAdvisory(callsign, VerticalAdvisoryStatus.HoldCurrentClearance,
                Round(todDistance), Round(minutesToTod), null, Round(altitudeToLose),
                "已估算下降剖面，但没有有效的管制许可高度。保持当前许可；不得因到达 TOD 自动下降。");

        var remainingToCleared = Math.Max(0, currentAltitude - cleared);
        var estimatedRate = distance > 0
            ? remainingToCleared / Math.Max(distance / groundSpeed * 60d, 0.1d)
            : (double?)null;

        if (!input.HasControllerClearance)
            return new VerticalPlanAdvisory(callsign, VerticalAdvisoryStatus.HoldCurrentClearance,
                Round(todDistance), Round(minutesToTod), RoundNullable(estimatedRate), Round(remainingToCleared),
                "已计算参考下降剖面，但没有当前有效的管制许可。保持当前许可，不得自动开始下降。");

        if (!input.TrafficPictureFresh || !input.WeatherCurrent)
            return new VerticalPlanAdvisory(callsign, VerticalAdvisoryStatus.NeedsData,
                Round(todDistance), Round(minutesToTod), RoundNullable(estimatedRate), Round(remainingToCleared),
                "交通态势或天气数据已过期；下降剖面仅供参考，需补齐数据并由管制员重新评估。");

        return new VerticalPlanAdvisory(callsign, VerticalAdvisoryStatus.Ready,
            Round(todDistance), Round(minutesToTod), RoundNullable(estimatedRate), Round(remainingToCleared),
            distanceUntilTod <= 0
                ? "已进入估算 TOD 区域；仅在现有下降许可范围内执行，并持续监控。"
                : "尚未到达估算 TOD；继续监控，并等待管制员按交通和程序发布许可。");
    }

    private static bool ValidAltitude(double? value) =>
        value is double v && double.IsFinite(v) && v >= -2000 && v <= MaximumAltitudeFeet;

    private static bool ValidDistance(double? value) =>
        value is double v && double.IsFinite(v) && v >= 0 && v <= 10000;

    private static bool ValidSpeed(double? value) =>
        value is double v && double.IsFinite(v) && v >= MinimumGroundSpeedKnots && v <= MaximumGroundSpeedKnots;

    private static VerticalPlanAdvisory NeedsData(string callsign, string message) =>
        new(callsign, VerticalAdvisoryStatus.NeedsData, null, null, null, null, message);

    private static VerticalPlanAdvisory NotApplicable(string callsign, string message) =>
        new(callsign, VerticalAdvisoryStatus.NotApplicable, null, null, null, null, message);

    private static double Round(double value) => Math.Round(value, 1, MidpointRounding.AwayFromZero);
    private static double? RoundNullable(double? value) => value is double v && double.IsFinite(v) ? Round(v) : null;
}
