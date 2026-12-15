using System.Windows;
using System.IO;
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
        CredentialStoreSmoke.Check();
        AltitudeAuditStoreSmoke.Check();
        // In-process WPF control events only. Do not open the microphone, network or simulator.
        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        var auditRoot = Path.Combine(Path.GetTempPath(), "ATCX-Desktop-Audit-Host-" + Guid.NewGuid().ToString("N"));
        var flight = new FlightWindow(Array.Empty<SeatRow>(), new DoubaoCredentialSettings(),
            new AltitudeAuditStore(auditRoot), allowAltitudeAuditRestorePrompt: false) { Traffic = new TrafficPicture() };
        var picture = new TrafficPicture(out var registry);
        var provider = registry.Register("Training", AccTrafficSource.MultiplayerAircraft, TrafficAccess.Evidence);
        var client = picture.OpenSimConnectSession();
        var now = DateTimeOffset.UtcNow;
        var nearby = SimConnectAccTrackAdapter.FromNearbyAircraft(12, "CCA1234", 1, 1, 18000, 300, 90, now);
        client.ReplaceNearby(now, [new(nearby, "A320")]);
        client.PublishOwn(SimConnectAccTrackAdapter.FromOwnAircraft(1, 1, 18000, 250, 90, now, "CCA1234"));
        var radar = new RadarWindow(picture);
        var count = (TextBlock)radar.FindName("TrafficCountText");
        var sources = (TextBlock)radar.FindName("TrafficSources");
        if (count.Text != "2 TARGETS" || !sources.Text.Contains("未确认 1")) throw new Exception("Traffic before open");
        var proof = new TrafficEvidence("SIM-12", "CCA1234", AccTrafficSource.MultiplayerAircraft, "Training", now);
        var binding = client.Capture(provider, proof.TrackId) ?? throw new Exception("Missing observation");
        var main = new MainWindow();
        SimulatedChannelSmoke.Check(main);
        if (main.FindName("TtsApiKey") is not PasswordBox || main.FindName("AsrApiKey") is not PasswordBox ||
            main.FindName("SaveDoubaoCredentialsButton") is not Button || main.FindName("TestTtsButton") is not Button ||
            main.FindName("TestAsrButton") is not Button)
            throw new Exception("Doubao credential controls missing from Desktop settings.");
        if (main.Traffic is TrafficPicture || main.UpdateTrafficEvidence([proof]) ||
            main.UpdateTrafficEvidence(provider, binding, proof) ||
            main.UpdateTrafficProvider("Training", now, [new(nearby, LinkedSimObjectId: 12)]) ||
            radar.UpdateTrafficEvidence([proof]) || !sources.Text.Contains("未确认 1"))
            throw new Exception("Unauthenticated evidence accepted by Desktop");
        main.Close();
        if (!picture.TryPublishEvidence(provider, binding, proof)) throw new Exception("Trusted proof rejected");
        radar.Close();
        radar = new RadarWindow(picture);
        if (!((TextBlock)radar.FindName("TrafficSources")).Text.Contains("多人 1"))
            throw new Exception("Authenticated traffic lost on reopen");
        Console.WriteLine("PASS: Desktop rejects anonymous and foreign evidence, accepts registered source.");
        radar.Close();
        radar = new RadarWindow(picture);
        if (((TextBlock)radar.FindName("TrafficCountText")).Text != "2 TARGETS") throw new Exception("Traffic reopen");
        radar.ResetSimulatorTracks();
        if (((TextBlock)radar.FindName("TrafficCountText")).Text != "0 TARGETS") throw new Exception("Traffic reset");
        var live = new TrafficPicture(out var liveRegistry);
        var other = liveRegistry.Register("other", AccTrafficSource.MultiplayerAircraft, TrafficAccess.Evidence);
        var liveClient = live.OpenSimConnectSession();
        var stamp = DateTimeOffset.UtcNow;
        liveClient.PublishOwn(SimConnectAccTrackAdapter.FromOwnAircraft(0, 0, 12000, 210, 90, stamp, "OWN", 0)
            with { GroundSpeedKnots = 250 });
        var ai = SimConnectAccTrackAdapter.FromNearbyAircraft(1, "AI1", 0, .01, 12000, 210, 270, stamp, 0);
        liveClient.ReplaceNearby(stamp, [new(ai) { AiTrafficState = "enroute" }]);
        var monitor = new RadarWindow(live);
        var conflict = (TextBlock)monitor.FindName("ConflictStatusText");
        if (!conflict.Text.Contains("紧急 1") && !conflict.Text.Contains("警告 1"))
            throw new Exception("Missing proximity alert without a sector file: " + conflict.Text);
        if (!live.TryPublishEvidence(other, liveClient.Capture(other, "SIM-1"),
            new("SIM-1", "AI1", AccTrafficSource.MultiplayerAircraft, "other", stamp)))
            throw new Exception("Missing authenticated second source");
        monitor.Close();
        monitor = new RadarWindow(live);
        conflict = (TextBlock)monitor.FindName("ConflictStatusText");
        if (!conflict.Text.Contains("降级") || !conflict.Text.Contains("紧急 0 · 警告 0"))
            throw new Exception("Conflicting identity retained a warning: " + conflict.Text);
        monitor.Close();
        Console.WriteLine("PASS: offline mixed traffic warning and downgrade.");
        Console.WriteLine("PASS: offline traffic before opening radar, attribution, reopen and reset.");
        ConflictReviewSmoke.Check(radar);
        ControllerDriverSmoke.Check();
        VoiceHostSmoke.Check();
        InstructorStationSmoke.Check();
        VerticalRegistrationSmoke.Check();
        RuntimeSourcesSmoke.Check();
        GroundMapIsolationSmoke.Check();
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
        if (string.IsNullOrWhiteSpace(((TextBlock)flight.FindName("TrafficStatus")).Text))
            throw new Exception("Missing six-seat traffic status");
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
        if (Directory.Exists(auditRoot)) Directory.Delete(auditRoot, recursive: true);
        app.Shutdown();
        Console.WriteLine("PASS: WPF session, plan editor, radar initialization and bilingual gate-to-gate control events.");
    }
}
