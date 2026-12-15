using System.Windows;
using ATCX.Core.Continuity;
using ATCX.Core.Control;
using ATCX.Core.Domain;
using ATCX.Speech.VoicePro;

namespace ATCX.Desktop;

// Local, supervised simulation only. The deployment operator must physically separate
// instructor and pilot control; the opt-in flag is not remote authentication.
public partial class InstructorStation : Window
{
    private readonly InstructorSimulationController source;
    private readonly Action pulse;
    private SimulationFrame? shown;

    public InstructorStation(InstructorSimulationController source, Action pulse)
    {
        InitializeComponent();
        this.source = source;
        this.pulse = pulse;
        Actor.ItemsSource = Enum.GetValues<ControllerPosition>();
        Receiver.ItemsSource = Enum.GetValues<ControllerPosition>();
        Operation.ItemsSource = Enum.GetValues<InstructorAction>();
        Instruction.ItemsSource = new[] { ClearanceKind.HoldPosition, ClearanceKind.Climb,
            ClearanceKind.Maintain, ClearanceKind.Descend };
        Closed += (_, _) => source.Close(pulse);
    }

    internal void UseReceivingDesk(bool separate)
    {
        shown = null;
        Operation.ItemsSource = Enum.GetValues<InstructorAction>().Where(action => !separate ||
            action is not (InstructorAction.Accept or InstructorAction.CompleteHandoff)).ToArray();
    }

    private void Refresh(object sender, RoutedEventArgs e)
    {
        pulse();
        shown = source.Latest;
        Runway.IsChecked = Weather.IsChecked = Traffic.IsChecked = false;
        Situation.Text = shown is not { } f ? "无当前快照 / No live frame" :
            $"{f.State.Flight.Callsign} / {f.State.Flight.Origin} → {f.State.Flight.Destination}  " +
            $"{f.State.Phase} · {f.Owner} → {f.Target} #{f.HandoffId} {f.HandoffStatus}\n" +
            $"{f.Observation.Mode} / {f.Observation.Sample?.AltitudeFeet:F0} ft · " +
            $"#{f.Current?.Id} {f.Current?.Instruction.Kind} {f.Current?.Instruction.AltitudeFeet} {f.Current?.Status}";
        Outcome.Text = "本次须用新鲜遥测，5 秒内确认。 / Confirm within 5 seconds of live data.";
    }

    private void Apply(object sender, RoutedEventArgs e)
    {
        if (shown is not { } frame || Actor.SelectedItem is not ControllerPosition actor ||
            Operation.SelectedItem is not InstructorAction action)
        {
            Outcome.Text = "请更新快照并指定席位及操作。 / Refresh and select seat and action.";
            return;
        }
        ClearanceInstruction? instruction = null;
        if (action == InstructorAction.Issue)
        {
            if (Instruction.SelectedItem is not ClearanceKind kind) return;
            if (kind == ClearanceKind.HoldPosition) instruction = new(kind);
            else if (int.TryParse(Feet.Text, out var feet)) instruction = new(kind, AltitudeFeet: feet);
            else { Outcome.Text = "请填写英尺高度。 / Enter altitude in feet."; return; }
        }
        var context = new OperationalContext(Airport.Text, null, Runway.IsChecked == true, null, false,
            Traffic.IsChecked == true, Weather.IsChecked == true, AuthorityMode.AuthorizedSimulation);
        var command = new InstructorReview(frame, action, actor, context, instruction,
            Receiver.SelectedItem as ControllerPosition?);
        source.Dispatch(command, pulse);
        shown = null;
        Runway.IsChecked = Weather.IsChecked = Traffic.IsChecked = false;
        Outcome.Text = "须在核心窗口核实执行结果，过期或证据不足不执行。 / Verify result in the flight window.";
    }
}
