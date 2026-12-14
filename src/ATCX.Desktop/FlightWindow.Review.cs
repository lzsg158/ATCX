using System.IO;
using System.Windows;
using ATCX.Core.Continuity;

namespace ATCX.Desktop;

public partial class FlightWindow
{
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
            if (!loaded.Applies(current.Flight, DateTimeOffset.UtcNow))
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

    private NavigationEvidence CurrentPlan()
    {
        var now = DateTimeOffset.UtcNow;
        var flight = session!.Flight;
        if (!ReferenceEquals(SelectedPlan, comparedPlan) || comparison?.Applies(flight, now) != true)
            comparison = null;
        var decision = NavigationCompatibility.Assess(flight, SelectedPlan, comparison,
            ModelCycle.Text, MissingFix.IsChecked == true, now, session.Inputs.Observe(now).Mode,
            planRevision: planRevision, snapshotRevision: comparisonRequest);
        var caps = decision.Capabilities;
        if (latest?.IsUsable(now) == true)
        {
            if (latestGps?.Fresh(now) == true) caps |= NavigationCapabilities.GpsObservation;
            if (latestPhaseHint) caps |= NavigationCapabilities.PhaseHint;
        }
        var review = decision.Review;
        ReviewStatus.Text = $"{decision.Reason} · {decision.NextAction}";
        ReviewStatus.ToolTip = $"机载周期来源 {decision.AircraftCycleSource} · {caps}\n" +
            $"顺序 {review.Sequence.Status} · 坐标 {review.Identity.Status}\n" +
            string.Join("\n", review.Procedures.Select(p => $"{p.Key}   {p.Value.Status}"));
        return review.Evidence;
    }
}
