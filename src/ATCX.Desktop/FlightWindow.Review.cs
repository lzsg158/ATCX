using System.IO;
using System.Windows;
using ATCX.Core.Continuity;

namespace ATCX.Desktop;

public partial class FlightWindow
{
    private bool familySelected;
    private long appliedRevision;
    private DateTimeOffset? reviewNotBefore;
    private SimulatorNavigation? latestGps;
    private bool latestPhaseHint;
    private FlightCheckpoint? checkpoint;
    private NavigationSnapshot? comparison;
    private FlightPlanImportResult? comparedPlan;
    private int comparisonRequest;

    private void ResetReview(object sender, RoutedEventArgs e)
    {
        comparisonRequest++;
        comparison = null;
        comparedPlan = null;
        ReviewStatus.Text = "未加载机载快照";
        Pulse();
    }

    private async void LoadReview(object sender, RoutedEventArgs e)
    {
        var current = session;
        var selected = SelectedPlan;
        if (current is null || selected is null)
        { Feedback.Text = "请先开始航班并选择飞行计划。"; return; }
        var dialog = new Microsoft.Win32.OpenFileDialog { Filter = "ATCX 导航核对快照|*.json" };
        if (dialog.ShowDialog(this) != true) return;
        var revision = ++comparisonRequest;
        comparison = null;
        comparedPlan = null;
        var path = dialog.FileName;
        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            var token = timeout.Token;
            var loaded = await Task.Run(async () =>
            {
                await using var file = File.OpenRead(path);
                if (file.Length > 1048576) throw new InvalidDataException();
                using var reader = new StreamReader(file);
                return NavigationSnapshot.Parse(await reader.ReadToEndAsync(token));
            }, token).WaitAsync(token);
            if (revision != comparisonRequest || session != current || !ReferenceEquals(selected, SelectedPlan)) return;
            if (loaded.CapturedUtc < reviewNotBefore || !loaded.Applies(current.Flight, DateTimeOffset.UtcNow))
                throw new InvalidDataException();
            comparison = loaded;
            comparedPlan = selected;
            Feedback.Text = "已加载只读快照，仅作核对。";
        }
        catch (Exception)
        {
            if (revision != comparisonRequest) return;
            Feedback.Text = "快照读取失败、航班不符或已过期。继续通话。";
        }
        Pulse();
    }

    private async void ExportDiagnostic(object sender, RoutedEventArgs e)
    {
        if (session is null) { Feedback.Text = "请先开始航班。"; return; }
        var now = DateTimeOffset.UtcNow;
        var observation = session.Inputs.Observe(now);
        var decision = AssessNavigation(now, observation);
        var json = NavigationDiagnostic.Export(now, session.Phase, observation, decision,
            SelectedPlan?.Format ?? FlightPlanFormat.Unknown, activeDraft?.IsManual == true,
            latestGps, latestPhaseHint, familySelected);
        var dialog = new Microsoft.Win32.SaveFileDialog
        {
            Filter = "ATCX 诊断 JSON|*.json", FileName = $"ATCX-nav-{now:yyyyMMdd-HHmmss}.json"
        };
        if (dialog.ShowDialog(this) != true) return;
        try
        {
            await File.WriteAllTextAsync(dialog.FileName, json);
            Feedback.Text = "已保存本地诊断记录。";
        }
        catch (Exception) { Feedback.Text = "诊断保存失败，请检查目录。航班继续。"; }
    }

    private NavigationEvidence CurrentPlan()
    {
        var now = DateTimeOffset.UtcNow;
        var decision = AssessNavigation(now, session!.Inputs.Observe(now));
        // Assess builds a fresh record every tick. Keep the original identity only
        // within the exact same review, source revision, seat and session.
        if (SameRouteScope() && decision.Review.Evidence == session.Navigation &&
            decision.Status is CompatibilityStatus.MatchingRoute or CompatibilityStatus.MatchingLegs)
            decision = decision with { Review = decision.Review with { Evidence = session.Navigation } };
        if (verticalEvidenceSource is ATCX.Core.Vertical.SimulatorVerticalSource live) live.Review(decision);
        return decision.Review.Evidence;
    }

    private NavigationCompatibility AssessNavigation(DateTimeOffset now, FlightObservation observation)
    {
        SyncSimulator(session!.Inputs, now);
        var flight = session.Flight;
        if (!ReferenceEquals(SelectedPlan, comparedPlan) || comparison?.Applies(flight, now) != true)
            comparison = null;
        var decision = NavigationCompatibility.Assess(flight, SelectedPlan, comparison,
            ModelCycle.Text, MissingFix.IsChecked == true, now, observation.Mode,
            planRevision: appliedRevision, snapshotRevision: comparisonRequest, simulatorRevision: observedRevision);
        var caps = decision.Capabilities;
        if (observation.Mode == TrackingMode.Simulator && latest?.IsUsable(now) == true)
        {
            if (latestGps?.Fresh(now) == true) caps |= NavigationCapabilities.GpsObservation;
            if (latestPhaseHint) caps |= NavigationCapabilities.PhaseHint;
        }
        var review = decision.Review;
        ReviewStatus.Text = $"{decision.Reason} · {decision.NextAction}";
        ReviewStatus.ToolTip = $"机载周期来源 {decision.AircraftCycleSource} · {caps}\n" +
            $"顺序 {review.Sequence.Status} · 坐标 {review.Identity.Status}\n" +
            string.Join("\n", review.Procedures.Select(p => $"{p.Key}   {p.Value.Status}"));
        return decision with { Capabilities = caps };
    }
}
