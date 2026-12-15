using System.Globalization;
using System.Windows;
using ATCX.Core.Continuity;
using ATCX.Core.Vertical;

namespace ATCX.Desktop;

public partial class RouteReviewWindow : Window
{
    private readonly string cycle;
    public RouteProvenance? Reference { get; private set; }

    public RouteReviewWindow(FlightIdentity flight, FlightPlanImportResult plan)
    {
        InitializeComponent();
        cycle = plan.Navigation.PlanCycle ?? "";
        Identity.Text = $"{flight.Callsign} · {flight.Aircraft} · {flight.Origin} → {flight.Destination} · AIRAC {cycle}";
        Chain.Text = string.Join(Environment.NewLine, plan.FixEvidence!.Select((fix, i) =>
            FormattableString.Invariant($"{i + 1,3}  {fix.Ident,-10}  {fix.Latitude,11:F6}  {fix.Longitude,12:F6}")));
    }

    private void Confirm(object sender, RoutedEventArgs e)
    {
        static bool Parse(string value, out DateTimeOffset time) => DateTimeOffset.TryParseExact(
            value.Trim(), "yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture,
            DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out time);
        if (Confirmed.IsChecked != true || string.IsNullOrWhiteSpace(SourceName.Text) ||
            string.IsNullOrWhiteSpace(SourceVersion.Text) || Airport.Text.Length != 4 ||
            !int.TryParse(Elevation.Text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var elevation) ||
            elevation is < -2000 or > 20000 || !Parse(Effective.Text, out var start) ||
            !Parse(Expires.Text, out var end) || start > DateTimeOffset.UtcNow || end <= DateTimeOffset.UtcNow)
        {
            Problem.Text = "请填写并核对全部来源信息、当前有效的 UTC 时间与标高。";
            return;
        }
        Reference = new(Airport.Text, cycle, elevation, SourceName.Text.Trim(), SourceVersion.Text.Trim(), start, end);
        DialogResult = true;
    }
}
