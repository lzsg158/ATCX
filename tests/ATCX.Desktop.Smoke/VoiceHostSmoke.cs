using System.Windows;
using System.Windows.Controls;
using ATCX.Desktop;

internal static class VoiceHostSmoke
{
    // Actual WPF route, deliberately no microphone, network, or device.
    public static void Check()
    {
        var flight = new FlightWindow(Array.Empty<SeatRow>());
        void Click(string id) => ((Button)flight.FindName(id)).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        var speak = (CheckBox)flight.FindName("Speak");
        var pilot = (ComboBox)flight.FindName("Pilot");
        var audio = (TextBlock)flight.FindName("AudioInfo");
        var transcript = (TextBox)flight.FindName("Transcript");
        var ack = (Button)flight.FindName("AckEmergency");
        Click("StartButton");
        speak.IsChecked = true;
        if (!audio.Text.Contains("语音已启用", StringComparison.Ordinal))
            throw new Exception("Enabling voice did not expose its mode.");
        speak.IsChecked = false;
        if (audio.Text != "仅文字") throw new Exception("Voice opt-out did not switch to text.");
        void Text(string value) { pilot.Text = value; Click("SendButton"); }
        Text("CCA1234 紧急情况");
        if (!transcript.Text.Contains("收到模拟遇险通话", StringComparison.Ordinal) || !ack.IsEnabled)
            throw new Exception("Text takeover lost the simulation distress handoff.");
        Click("AckEmergency");
        if (ack.IsEnabled) throw new Exception("Explicit acknowledgement did not settle the emergency receipt.");
        Text("正在推出");
        if (!((TextBlock)flight.FindName("Summary")).Text.Contains("Pushback", StringComparison.Ordinal))
            throw new Exception("Text communication did not preserve the flight loop.");
        Click("EndButton");
        flight.Close();
    }
}
