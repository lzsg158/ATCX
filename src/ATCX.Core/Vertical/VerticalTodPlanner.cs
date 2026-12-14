namespace ATCX.Core.Vertical;

/// <summary>
/// Snapshot of one verified along-route distance solution. Wind components are positive
/// for tailwind. They must correspond to measured GS now and the forecast descent path.
/// </summary>
public sealed record TodRouteContext(
    string AircraftType, string RouteRevision, string Destination, string NavigationVersion,
    double GrossWeightKg, double CurrentWindKnots, double ForecastWindKnots)
{
    public SpeedReference SpeedReference { get; init; } = SpeedReference.GroundSpeed;
}

public sealed record TodInputs(
    string Callsign, VerticalFlightPhase Phase, double? CurrentAltitudeFeet,
    double? DestinationElevationFeet, double? DistanceToDestinationNm, double? GroundSpeedKnots,
    TodRouteContext? Route, PerformanceProvenance? Provenance);

/// <summary>Distance is measured back from the destination, not forward from the aircraft.</summary>
public sealed record TodPlan(
    TodInputs Inputs, VerticalAdvisoryStatus Status, double? EstimatedTopOfDescentNm,
    double? EstimatedMinutesToTod, double? ForecastDescentGroundSpeedKnots, string Message)
{
    public bool IsClearance => false;
}

/// <summary>
/// Recalculate from a fresh snapshot on every update, including changes to the route,
/// destination, aircraft, weather and data versions. No cached plan survives data loss.
/// Does not read or alter the issued clearance, or assume a planned cruise altitude was reached.
/// </summary>
public sealed class VerticalTodPlanner
{
    private readonly AircraftVerticalPerformanceModel _model;

    public VerticalTodPlanner(AircraftVerticalPerformanceModel? model = null)
        => _model = model ?? new AircraftVerticalPerformanceModel();

    public TodPlan Recalculate(AircraftVerticalPerformanceProfile? profile,
        VerticalPlanInput telemetry, TodRouteContext? route)
    {
        ArgumentNullException.ThrowIfNull(telemetry);
        var inputs = new TodInputs(telemetry.Callsign, telemetry.Phase, telemetry.CurrentAltitudeFeet,
            telemetry.DestinationElevationFeet, telemetry.DistanceToDestinationNm, telemetry.GroundSpeedKnots,
            route, profile?.Provenance);

        TodPlan Unavailable(string message, VerticalAdvisoryStatus status = VerticalAdvisoryStatus.NeedsData) =>
            new(inputs, status, null, null, null, message);

        if (telemetry.Phase is not (VerticalFlightPhase.Cruise or VerticalFlightPhase.Descent))
            return Unavailable("当前阶段不适用航路 TOD 估算。", VerticalAdvisoryStatus.NotApplicable);

        if (!telemetry.NavigationRouteVerified || !telemetry.PositionFresh || !telemetry.WeatherCurrent ||
            route is null || string.IsNullOrWhiteSpace(route.RouteRevision) ||
            string.IsNullOrWhiteSpace(route.Destination) || string.IsNullOrWhiteSpace(route.NavigationVersion) ||
            telemetry.DistanceToDestinationNm is not double distance || !double.IsFinite(distance) ||
            distance is < 0 or > 10000 || !double.IsFinite(route.ForecastWindKnots) ||
            Math.Abs(route.ForecastWindKnots) > 200)
            return Unavailable("航路、目的地、数据版本、距离、风或位置未核实；暂停 TOD 估算并报告协调。");

        // Use a hypothetical descent leg for integration. Do not assert that a controller
        // authorized the leg, or convert the selected altitude into observed telemetry.
        var leg = new AircraftVerticalPerformanceInput(telemetry.Callsign, VerticalFlightPhase.Descent,
            telemetry.CurrentAltitudeFeet, telemetry.DestinationElevationFeet, route.GrossWeightKg,
            telemetry.GroundSpeedKnots, route.CurrentWindKnots, telemetry.VerticalSpeedFpm,
            null, false, telemetry.PositionFresh, route.AircraftType, route.SpeedReference);
        var estimate = _model.EstimatePath(profile, leg, planningOnly: true, out var descentMinutes);
        if (estimate.Status != AircraftPerformanceStatus.Estimated || descentMinutes is not double minutes)
            return Unavailable(estimate.Message, estimate.Status == AircraftPerformanceStatus.NotApplicable
                ? VerticalAdvisoryStatus.NotApplicable : VerticalAdvisoryStatus.NeedsData);

        // Approximate constant along-track air component. The measured GS already
        // contains the current wind. Replace that component, don't add it twice.
        var measuredGs = telemetry.GroundSpeedKnots!.Value;
        var airComponent = measuredGs - route.CurrentWindKnots;
        var forecastGs = airComponent + route.ForecastWindKnots;
        var todNm = forecastGs * minutes / 60d;
        if (airComponent <= 0 || forecastGs is < 60 or > 650 || !double.IsFinite(todNm) || todNm <= 0)
            return Unavailable("沿航迹风与地速不一致，无法计算 TOD；请核实数据。");

        var minutesUntilTod = Math.Max(0, distance - todNm) * 60d / measuredGs;
        var source = estimate.Provenance!.Kind == PerformanceSource.Synthetic ? "合成测试" : "已核验性能配置";
        return new(inputs, VerticalAdvisoryStatus.Ready, todNm, minutesUntilTod, forecastGs,
            $"{source}：按当前沿航迹空速分量、预报风和固定重量估算至目的地标高；不含程序平飞或减速，不是下降许可。");
    }
}
