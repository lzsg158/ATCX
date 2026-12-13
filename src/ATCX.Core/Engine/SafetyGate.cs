using ATCX.Core.Domain;

namespace ATCX.Core.Engine;

/// <summary>
/// Fail-closed simulation safety gate. Never authorizes real-world ATC actions.
/// AI-generated text is not an authority source.
/// </summary>
public static class SafetyGate
{
    private static readonly HashSet<PilotIntent> ClearanceIntents =
    [
        PilotIntent.RequestPushback, PilotIntent.RequestTaxi, PilotIntent.RequestTakeoff,
        PilotIntent.RequestLanding, PilotIntent.RequestApproach, PilotIntent.RequestDescent
    ];

    public static (DecisionStatus Status, string Reason) Evaluate(
        PilotIntent intent, AircraftState aircraft, OperationalContext context)
    {
        if (!ClearanceIntents.Contains(intent))
            return (DecisionStatus.InformationOnly, "信息类请求，不构成运行许可。");

        if (context.Authority != AuthorityMode.AuthorizedSimulation)
            return (DecisionStatus.Blocked, "当前为模拟/在线只读权限，不允许发送管制许可。");

        if (!aircraft.Connected)
            return (DecisionStatus.NeedsData, "模拟器未连接，无法核实飞机状态。");

        if (string.IsNullOrWhiteSpace(context.AirportIcao) ||
            !context.RunwayStatusVerified || !context.TrafficPictureFresh || !context.WeatherCurrent)
            return (DecisionStatus.NeedsData, "机场、跑道、交通或天气数据缺失/过期。");

        if ((intent is PilotIntent.RequestTaxi or PilotIntent.RequestPushback) &&
            !context.TaxiRouteVerified)
            return (DecisionStatus.NeedsData, "滑行路线或停机位数据未验证。");

        if ((intent is PilotIntent.RequestTakeoff or PilotIntent.RequestLanding) &&
            (string.IsNullOrWhiteSpace(context.ActiveRunway) || context.RunwayOccupied != false))
            return (DecisionStatus.Blocked, "跑道未确认空闲或未指定有效跑道。");

        return (DecisionStatus.TrainingAdvisory,
            "基础数据检查通过；此版本仍只生成训练提示，不签发真实或在线许可。");
    }
}
