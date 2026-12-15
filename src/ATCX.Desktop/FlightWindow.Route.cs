using System.Windows;
using ATCX.Core.Continuity;
using ATCX.Core.Vertical;

namespace ATCX.Desktop;

public partial class FlightWindow
{
    internal Func<long, bool> CurrentRouteGeneration { get; init; } = _ => false;
    private NativeRoutePosition? routePosition;
    private ReviewedRouteDistance? reviewedRoute;
    private sealed record RouteScope(FlightContinuityEngine Flight, NavigationEvidence Navigation,
        FlightPlanImportResult Plan, NavigationSnapshot Snapshot, FlightPhase Phase,
        ATCX.Core.Domain.ControllerPosition Seat, long Transfer, bool Pending);
    private RouteScope? routeScope;

    private bool SameRouteScope() => routeScope is { } scope && driver is not null &&
        ReferenceEquals(session, scope.Flight) && ReferenceEquals(session!.Navigation, scope.Navigation) &&
        ReferenceEquals(SelectedPlan, scope.Plan) && ReferenceEquals(comparison, scope.Snapshot) &&
        session.Phase == scope.Phase && driver.Automation.Handoffs.Owner == scope.Seat &&
        driver.Automation.Handoffs.Id == scope.Transfer && driver.Automation.Handoffs.IsPending == scope.Pending;

    private void WithdrawRoute()
    {
        reviewedRoute = null;
        routeScope = null;
        RouteDistanceStatus.Text = "";
        RouteDistanceStatus.ToolTip = null;
        ReviewRouteButton.Content = "核对航程";
    }

    private void ReviewRoute(object sender, RoutedEventArgs e)
    {
        if (reviewedRoute is not null) { WithdrawRoute(); return; }
        if (session is not { } current || driver is null || SelectedPlan is not { FixEvidence.Count: >= 2 } plan ||
            comparison is not { } snapshot || !ReferenceEquals(comparedPlan, plan) || routePosition is null)
        {
            Feedback.Text = "需要本机 GPS、完整航班计划和当前机载核对快照。";
            return;
        }
        var opened = DateTimeOffset.UtcNow;
        var decision = AssessNavigation(opened, current.Inputs.Observe(opened));
        if (decision.Status is not (CompatibilityStatus.MatchingRoute or CompatibilityStatus.MatchingLegs) ||
            decision.AircraftCycleSource != NavigationSource.ImportedSnapshot ||
            current.Navigation != decision.Review.Evidence)
        {
            Feedback.Text = "请先核对计划与机载快照的周期及全部航路点坐标。";
            return;
        }
        var handoff = driver.Automation.Handoffs;
        routeScope = new(current, current.Navigation, plan, snapshot, current.Phase, handoff.Owner, handoff.Id,
            handoff.IsPending);
        var review = new RouteReviewWindow(current.Flight, plan) { Owner = this };
        if (review.ShowDialog() != true || review.Reference is not { } data) { WithdrawRoute(); return; }
        var now = DateTimeOffset.UtcNow;
        // A modal dialog still pumps dispatch, including aircraft reloads and plan replacements.
        if (!SameRouteScope() || !ReferenceEquals(current.Navigation, CurrentPlan()) || !SameRouteScope() ||
            ReviewedRouteDistance.Confirm(current, plan, snapshot, data, now, confirmed: true) is not { } route)
        {
            WithdrawRoute();
            Feedback.Text = "航班、航路或资料时效未通过核对，请重新检查。";
            return;
        }
        reviewedRoute = route;
        ReviewRouteButton.Content = "撤销航程";
        ShowRouteDistance(now);
    }

    private void ShowRouteDistance(DateTimeOffset now)
    {
        if (reviewedRoute is null) return;
        var zh = Selected == ATCX.Core.Domain.Language.ChineseMandarin;
        var result = SameRouteScope() ? reviewedRoute.Measure(routePosition, now, CurrentRouteGeneration) : null;
        if (result is null)
        {
            WithdrawRoute();
            Feedback.Text = zh ? "本机定位或航段未核实，航程估算已撤销。"
                : "Position or active leg unverified. Route estimate withdrawn.";
            return;
        }
        RouteDistanceStatus.ToolTip = $"{result.Reference.Source} · {result.Reference.Revision} · AIRAC {result.Reference.Cycle}\n" +
            $"SIM {result.SampleUtc:HH:mm:ss} UTC · GPS {result.GpsUtc:HH:mm:ss} UTC";
        RouteDistanceStatus.Text = zh
            ? $"模拟直线航段估算 · 下一点 {result.NextFix} · 剩余 {result.RemainingNm:F1} NM · 目的地标高 {result.Reference.ElevationFeet:F0} ft（非许可）"
            : $"Simulation, straight legs · Next {result.NextFix} · {result.RemainingNm:F1} NM left · Field elevation {result.Reference.ElevationFeet:F0} ft (not a clearance)";
    }
}
