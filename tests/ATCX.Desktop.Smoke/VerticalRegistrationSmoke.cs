using System.Windows;
using System.Windows.Controls;
using ATCX.Core.Vertical;
using ATCX.Desktop;

internal static class VerticalRegistrationSmoke
{
    private sealed class Probe : IVerticalSimulationSource
    {
        public int Calls { get; private set; }
        public VerticalSimulationEvidence? Observe(VerticalSimulationFrame frame)
        {
            Calls++;
            return null;
        }
    }

    // WPF composition/lifecycle only: do not open SimConnect, network, or audio.
    public static void Check()
    {
        static void Click(Window window, string name) =>
            ((Button)window.FindName(name)).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        var main = new MainWindow();
        var probe = new Probe();
        try
        {
            main.Show();
            // Both the default and explicitly configured launch must attach
            // the real simulator adapter before the first flight pulse.
            for (var attempt = 0; attempt < 2; attempt++)
            {
                if (attempt == 1) main.RegisterVerticalPlanningSource(probe);
                Click(main, "OpenTraining");
                var flight = main.OwnedWindows.OfType<FlightWindow>().Single();
                try
                {
                    main.RegisterVerticalPlanningSource(new Probe());
                    throw new Exception("An open flight window accepted another planning provider.");
                }
                catch (InvalidOperationException) { }

                Click(flight, "StartButton");
                var status = ((TextBlock)flight.FindName("VerticalStatus")).Text;
                if (!status.Contains("缺少同帧模拟器空中数据", StringComparison.Ordinal) &&
                    !status.Contains("No correlated airborne simulator data", StringComparison.Ordinal))
                    throw new Exception("Expected the registered live source to report absent telemetry: " + status);
                if (probe.Calls != 0) throw new Exception("Planning ran without a simulator sample.");
                Click(flight, "EndButton");
                flight.Close();
            }
        }
        finally { main.Close(); }
        Console.WriteLine("PASS: Desktop vertical source registration, isolation and missing-data warning.");
    }
}
