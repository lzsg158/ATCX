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
        Click("EndButton");
        window.Close();
    }
}
