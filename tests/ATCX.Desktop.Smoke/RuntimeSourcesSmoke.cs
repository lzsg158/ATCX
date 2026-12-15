using System.Windows;
using System.Windows.Controls;
using ATCX.Core.Continuity;
using ATCX.Core.Vertical;
using ATCX.Desktop;

internal static class RuntimeSourcesSmoke
{
    private sealed class Probe : ISimulationRouteAuthority, ISimulationRouteReviewer, IVerticalSimulationSource
    {
        public int Calls { get; private set; }
        public RouteOrder? Authorize(RouteCheck check) { Calls++; return null; }
        public RouteProof? Review(RouteCheck check) { Calls++; return null; }
        public VerticalSimulationEvidence? Observe(VerticalSimulationFrame frame) { Calls++; return null; }
    }

    internal static void Check()
    {
        var flight = new FlightWindow(Array.Empty<SeatRow>());
        var issuer = new Probe();
        var reviewer = new Probe();
        Window Open()
        {
            ((Button)flight.FindName("OpenRuntimeSources")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            return flight.OwnedWindows.OfType<Window>().Single();
        }
        try
        {
            flight.Show();
            var first = Open();
            if (first != Open() || first.Content is not TextBox { IsReadOnly: true } status ||
                !status.Text.Contains("请连接 MSFS 2024") || !status.Text.Contains("航路签发   ·   未注册") ||
                !status.Text.Contains("垂直规划   ·   未注册")) throw new Exception("Default source check was misleading");
            first.Close();
            flight.RegisterReviewedRouteServices(issuer, reviewer);
            flight.RegisterVerticalEvidence(new SimulatorVerticalSource(_ => false, _ => null, issuer));
            ((ComboBox)flight.FindName("Locale")).SelectedIndex = 1;
            var second = Open();
            if (second == first || second.Content is not TextBox probe ||
                !probe.Text.Contains("Route issuer   ·   Registered, currency unverified") ||
                !probe.Text.Contains("Independent reviewer   ·   Registered, currency unverified") ||
                !probe.Text.Contains("Vertical planning   ·   Registered, currency unverified") ||
                issuer.Calls + reviewer.Calls != 0) throw new Exception("Source inspection invoked or endorsed a provider");
            second.Close();
        }
        finally { flight.Close(); }
        Console.WriteLine("PASS: runtime source registrations, isolation and advisory-only preflight.");
    }
}
