using System.Windows;
using System.Windows.Controls;
using ATCX.Core.Continuity;
using ATCX.Core.Plans;
using ATCX.Desktop;

internal static class Program
{
    [STAThread]
    private static void Main()
    {
        // In-process WPF control events only. Do not open the microphone, network or simulator.
        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        var flight = new FlightWindow(Array.Empty<SeatRow>());
        var radar = new RadarWindow();
        ConflictReviewSmoke.Check(radar);
        ControllerDriverSmoke.Check();
        VoiceHostSmoke.Check();
        InstructorStationSmoke.Check();
        var identity = new FlightIdentity("ZBAD", "ZSJN", "CCA1234", "A320");
        var manager = new PlanWindow(identity, PlanDraft.Manual(identity, "TRAINING"));
        if (((TextBox)manager.FindName("RouteBox")).Text != "TRAINING") throw new Exception("Editor binding");
        var pilot = (ComboBox)flight.FindName("Pilot");
        var status = (TextBlock)flight.FindName("Summary");
        void Click(string id) => ((Button)flight.FindName(id)).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        void Check(string expected)
        {
            if (!status.Text.Contains(expected, StringComparison.Ordinal))
                throw new Exception($"Expected {expected}, got {status.Text}");
        }
        void Report(string words, string expected)
        {
            pilot.Text = words;
            Click("SendButton");
            Check(expected);
        }
        Click("StartButton");
        Check("AtStand");
        var vertical = (TextBlock)flight.FindName("VerticalStatus");
        if (!vertical.Text.Contains("非许可", StringComparison.Ordinal))
            throw new Exception("Vertical UI must declare simulation advisory-only output.");
        Report("国航幺两三四，正在推出", "Pushback");
        Report("正在滑出", "TaxiOut");
        Report("到达等待点", "Tower");
        Report("开始起飞滑跑", "Takeoff");
        Report("已离地", "Climb");
        Click("EndButton");
        Click("ResumeButton");
        Check("Climb");
        ((ComboBox)flight.FindName("Locale")).SelectedIndex = 1;
        Report("established in cruise", "Cruise");
        Report("established in hold", "等待");
        Report("leaving hold", "Cruise");
        Report("descending", "Descent");
        Report("on approach", "Approach");
        Report("on final", "Final");
        Report("touchdown", "Landing");
        Report("runway vacated", "TaxiIn");
        Report("parked", "Parked");
        Click("EndButton");
        if (((Button)flight.FindName("ResumeButton")).IsEnabled) throw new Exception("Parked session reopened");
        manager.Close();
        radar.Close();
        flight.Close();
        app.Shutdown();
        Console.WriteLine("PASS: WPF session, plan editor, radar initialization and bilingual gate-to-gate control events.");
    }
}
