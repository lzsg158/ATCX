using System.Windows;
using System.Windows.Controls;
using ATCX.Core.Continuity;
using ATCX.Core.Control;
using ATCX.Core.Domain;
using ATCX.Desktop;

// Synthetic only: exercise actual Start/Pulse/locale events with no navigation
// or operational evidence. No simulator, network, microphone or radio.
internal sealed class ControllerDriverSmoke : ISimulationController
{
    private SimulationFrame? latest;
    public SimulationInput? Poll(SimulationFrame frame)
    {
        latest = frame;
        return frame.AwaitingReview is null
            ? new SimulationInput.Issue(frame, 1, new(ClearanceKind.Route, "TEST"), null)
            : null;
    }

    public bool VerifyReference(FlightIdentity flight, NavigationEvidence navigation,
        ClearanceInstruction instruction) => false;

    public static void Check()
    {
        var window = new FlightWindow(Array.Empty<SeatRow>());
        var adapter = new ControllerDriverSmoke();
        window.RegisterSimulationController(adapter);
        void Click(string id) => ((Button)window.FindName(id)).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Click("StartButton");
        ((ComboBox)window.FindName("Locale")).SelectedIndex = 1;
        var log = ((TextBox)window.FindName("Transcript")).Text;
        if (adapter.latest is not { AwaitingReview: ClearanceKind.Route, Current: null } ||
            !log.Contains("重新申请", StringComparison.Ordinal) ||
            !log.Contains("request a new review", StringComparison.Ordinal))
            throw new Exception("Controller driver did not preserve a denied route request on the WPF clock.");
        // No simulator: exercise the actual WPF navigation withdrawal on same-title reload.
        // StartFlight establishes a withdrawal barrier at its start time. Samples must
        // be timestamped at/after that barrier and no later than publication, otherwise
        // the mailbox correctly rejects them as delayed pre-session telemetry.
        var cycle = (TextBox)window.FindName("ModelCycle");
        var at = DateTimeOffset.UtcNow;
        FlightSample Sample(int offset, long generation)
        {
            var sampleAt = at.AddMilliseconds(offset);
            // Sleep(TimeSpan) can round down to whole milliseconds. Never
            // publish a future sample: the real mailbox must reject it.
            var wait = System.Diagnostics.Stopwatch.StartNew();
            while (sampleAt > DateTimeOffset.UtcNow)
            {
                if (wait.Elapsed > TimeSpan.FromMilliseconds(500))
                    throw new TimeoutException("System clock did not reach the scheduled sample time.");
                System.Threading.Thread.Sleep(1);
            }
            return new(sampleAt, true, 0, 0, 0)
            {
                Simulator = new(generation, "FENIX", "Fenix A320")
            };
        }
        window.Publish(Sample(0, 1));
        cycle.Text = "2001";
        window.Publish(Sample(100, 1));
        if (cycle.Text != "2001") throw new Exception("Continuous source lost its cycle.");
        window.Publish(Sample(200, 2));
        if (cycle.Text != "") throw new Exception("Reload retained an old cycle.");
        cycle.Text = "2612";
        window.Publish(Sample(300, 1));
        if (cycle.Text != "2612") throw new Exception("Late callback changed the current cycle.");
        window.Publish(Sample(200, 2) with { AltitudeFeet = 100 });
        if (cycle.Text != "") throw new Exception("Same-time dispute retained a cycle.");
        Click("EndButton");
        window.Close();
    }
}
