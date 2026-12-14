using System.Windows;
using System.Windows.Controls;
using ATCX.Core.Continuity;
using ATCX.Core.Acc;
using ATCX.Core.Traffic;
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
        var picture = new TrafficPicture();
        var now = DateTimeOffset.UtcNow;
        var nearby = SimConnectAccTrackAdapter.FromNearbyAircraft(12, "CCA1234", 1, 1, 18000, 300, 90, now);
        picture.ReplaceNearby(now, [new(nearby, "A320")]);
        picture.PublishOwn(SimConnectAccTrackAdapter.FromOwnAircraft(1, 1, 18000, 250, 90, now, "CCA1234"));
        var radar = new RadarWindow(picture);
        var count = (TextBlock)radar.FindName("TrafficCountText");
        var sources = (TextBlock)radar.FindName("TrafficSources");
        if (count.Text != "2 TARGETS" || !sources.Text.Contains("未确认 1")) throw new Exception("Traffic before open");
        radar.UpdateTrafficEvidence([new("SIM-12", "CCA1234", AccTrafficSource.MultiplayerAircraft, "Training", now)]);
        if (!sources.Text.Contains("多人 1")) throw new Exception("Traffic evidence");
        radar.Close();
        radar = new RadarWindow(picture);
        if (((TextBlock)radar.FindName("TrafficCountText")).Text != "2 TARGETS") throw new Exception("Traffic reopen");
        radar.ResetSimulatorTracks();
        if (((TextBlock)radar.FindName("TrafficCountText")).Text != "0 TARGETS") throw new Exception("Traffic reset");
        Console.WriteLine("PASS: offline traffic before opening radar, attribution, reopen and reset.");
        ConflictReviewSmoke.Check(radar);
        ControllerDriverSmoke.Check();
        VoiceHostSmoke.Check();
        InstructorStationSmoke.Check();
        FlightReplaySmoke.Check();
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
