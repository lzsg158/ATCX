using System.Windows;
using ATCX.Core.Continuity;
using ATCX.Core.Plans;

namespace ATCX.Desktop;

public partial class FlightWindow
{
    private PlanWindow? planWindow;
    private PlanDraft? activeDraft;
    public FlightPlanImportResult? SelectedPlan => activeDraft?.Plan;
    public string? SelectedRouteText => activeDraft?.Route;

    private void ManagePlans(object sender, RoutedEventArgs e)
    {
        if (planWindow is not null) { planWindow.Activate(); return; }
        var revision = planRevision;
        var identity = new FlightIdentity(OriginCode.Text, DestinationCode.Text, Callsign.Text, Aircraft.Text);
        var window = new PlanWindow(identity, activeDraft) { Owner = this };
        planWindow = window;
        window.Closed += (_, _) =>
        {
            planWindow = null;
            if (window.Selected is not { } selected) return;
            if (revision != planRevision)
            {
                PlanInfo.Text = "航班计划已变化，未应用旧窗口内容。请重新打开航路管理。";
                return;
            }
            ApplyDraft(selected);
        };
        window.Show();
    }

    private void ApplyDraft(PlanDraft selected)
    {
        planRevision++;
        activeDraft = selected;
        appliedRevision++;
        plan = selected.Plan.Navigation;
        if (session is null)
        {
            OriginCode.Text = plan.Origin ?? "";
            DestinationCode.Text = plan.Destination ?? "";
            Callsign.Text = selected.Plan.Callsign ?? "";
            Aircraft.Text = selected.Plan.Aircraft ?? "";
        }
        PlanCycle.Text = plan.PlanCycle ?? "";
        PlanInfo.Text = $"{plan.Origin} → {plan.Destination}  ·  " +
            (selected.IsManual ? "手动训练航路，无坐标证据" : $"导入航路点 {selected.Plan.FixIdents.Count} 个") +
            (session is null ? "" : "  ·  当前航班身份保持不变");
        Pulse();
    }
}
