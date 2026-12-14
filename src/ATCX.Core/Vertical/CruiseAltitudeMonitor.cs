namespace ATCX.Core.Vertical;

public enum CruiseAltitudeStatus
{
    OnTarget,
    AboveClearedAltitude,
    BelowClearedAltitude,
    NeedsData,
    HoldCurrentClearance
}

public sealed record CruiseAltitudeInput(
    string Callsign,
    double? CurrentAltitudeFeet,
    double? ClearedAltitudeFeet,
    bool PositionFresh,
    bool HasControllerClearance,
    double ToleranceFeet = 300);

public sealed record CruiseAltitudeAdvisory(
    string Callsign,
    CruiseAltitudeStatus Status,
    double? DeviationFeet,
    string Message);

/// <summary>
/// Advisory-only monitor comparing fresh observed altitude with an explicit active ATC
/// cleared altitude. Planned cruise altitude is never treated as a clearance.
/// </summary>
public sealed class CruiseAltitudeMonitor
{
    private const double MinimumAltitudeFeet = -2000;
    private const double MaximumAltitudeFeet = 60000;
    private const double MaximumToleranceFeet = 2000;

    public CruiseAltitudeAdvisory Evaluate(CruiseAltitudeInput input)
    {
        ArgumentNullException.ThrowIfNull(input);
        var callsign = string.IsNullOrWhiteSpace(input.Callsign) ? "UNKNOWN" : input.Callsign.Trim();

        if (!input.HasControllerClearance ||
            input.ClearedAltitudeFeet is not double cleared ||
            !ValidAltitude(cleared))
        {
            return new(callsign, CruiseAltitudeStatus.HoldCurrentClearance, null,
                "没有有效的当前管制高度许可；不得依据计划巡航高度自行改变高度。");
        }

        if (!input.PositionFresh ||
            input.CurrentAltitudeFeet is not double current ||
            !ValidAltitude(current) ||
            !double.IsFinite(input.ToleranceFeet) ||
            input.ToleranceFeet < 0 ||
            input.ToleranceFeet > MaximumToleranceFeet)
        {
            return new(callsign, CruiseAltitudeStatus.NeedsData, null,
                "当前高度数据过期或无效；暂停巡航高度偏差判断。");
        }

        var deviation = current - cleared;
        if (Math.Abs(deviation) <= input.ToleranceFeet)
        {
            return new(callsign, CruiseAltitudeStatus.OnTarget, Round(deviation),
                "当前高度处于许可高度监控容差范围内；继续监控。");
        }

        return deviation > 0
            ? new(callsign, CruiseAltitudeStatus.AboveClearedAltitude, Round(deviation),
                "当前高度高于许可高度及监控容差；提示管制员核查，不自动下达高度指令。")
            : new(callsign, CruiseAltitudeStatus.BelowClearedAltitude, Round(deviation),
                "当前高度低于许可高度及监控容差；提示管制员核查，不自动下达高度指令。");
    }

    private static bool ValidAltitude(double value) =>
        double.IsFinite(value) && value >= MinimumAltitudeFeet && value <= MaximumAltitudeFeet;

    private static double Round(double value) =>
        Math.Round(value, 1, MidpointRounding.AwayFromZero);
}
