using System.Windows;
using ATCX.Core.Acc;
using ATCX.Core.Continuity;
using ATCX.Core.Domain;

namespace ATCX.Desktop;

// Separate from InstructorStation. Deployment must isolate the receiving
// operator from both the issuer and pilot; this is not remote authentication.
public partial class ReceiverStation : Window
{
    private readonly SupervisedSeatDesk desk;
    private readonly Action pulse;
    private SimulationFrame? shown;
    private bool retired;

    internal ReceiverStation(SupervisedSeatDesk desk, Action pulse)
    {
        InitializeComponent();
        this.desk = desk;
        this.pulse = pulse;
        Actor.ItemsSource = Enum.GetValues<ControllerPosition>();
        Closed += (_, _) => { retired = true; shown = null; desk.Close(); };
    }

    internal void Retire()
    {
        desk.Close();
        if (!retired) Close();
    }

    internal void Present(FlightAutomation live, SimulationFrame? polled, DateTimeOffset now)
    {
        if (retired) return;
        var seats = live.Handoffs;
        var next = desk.Displayed;
        if (next is null || !ReferenceEquals(next, polled) || !live.Clearances.Connected ||
            next.State.CapturedAt > now || now - next.State.CapturedAt > TimeSpan.FromSeconds(5) ||
            next.HandoffId != seats.Id || next.Target != seats.Target || next.Owner != seats.Owner ||
            next.HandoffStatus != seats.Pending?.Status || next.State.Phase != live.Session.Phase ||
            next.Navigation != live.Session.Navigation || live.Session.IsHolding || live.Session.Unable)
            next = null;
        if (shown?.HandoffId != next?.HandoffId || shown?.HandoffStatus != next?.HandoffStatus ||
            shown?.Observation.SourceRevision != next?.Observation.SourceRevision ||
            shown?.Navigation != next?.Navigation || shown?.State.Phase != next?.State.Phase)
            Actor.SelectedIndex = -1;
        shown = next;
        Accept.IsEnabled = shown?.HandoffStatus == AccHandoffStatus.Pending;
        Complete.IsEnabled = shown?.HandoffStatus == AccHandoffStatus.Accepted;
        Reject.IsEnabled = shown is not null;
        Situation.Text = shown is { } f
            ? $"{f.State.Flight.Callsign} · {f.State.Phase} · #{f.HandoffId}\n{f.Owner} → {f.Target} · {f.HandoffStatus}"
            : $"当前席位 / Owner: {seats.Owner} · 等待有效移交 / Waiting";
    }

    private void AcceptOffer(object sender, RoutedEventArgs e) => Submit(AccHandoffStatus.Accepted);
    private void CompleteOffer(object sender, RoutedEventArgs e) => Submit(AccHandoffStatus.Completed);
    private void RejectOffer(object sender, RoutedEventArgs e) => Submit(AccHandoffStatus.Rejected);

    private void Submit(AccHandoffStatus response)
    {
        if (retired || shown is not { } frame || Actor.SelectedItem is not ControllerPosition by || by != frame.Target)
        {
            Outcome.Text = "请核对当前接收席。 / Verify the receiving station.";
            return;
        }
        desk.Dispatch(frame, by, response, pulse);
        Outcome.Text = "以核心管制席状态为准。 / Check Core ownership before proceeding.";
    }
}
