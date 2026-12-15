using System.IO;
using System.Windows;
using System.Windows.Controls;
using ATCX.Core.Acc;
using ATCX.Core.Continuity;
using ATCX.Desktop;

// WPF only. Synthetic location and resumed center, no live simulator, TTS, microphone or network.
internal static class SimulatedCityEntrySmoke
{
    public static void Check()
    {
        var window = new FlightWindow(Array.Empty<SeatRow>(), new DoubaoCredentialSettings(), null,
            allowAltitudeAuditRestorePrompt: false);
        void Click(string name) => ((Button)window.FindName(name)).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        var status = (TextBlock)window.FindName("CityStatus");
        var transcript = (TextBox)window.FindName("Transcript");
        var pilot = (ComboBox)window.FindName("Pilot");
        const string phrase = "CCA1234，请联系衡水区调，频率160.775。";
        int Calls() => transcript.Text.Split(phrase, StringSplitOptions.None).Length - 1;
        void Frame(long generation, double longitude = 116.5)
        {
            // Simulate distinct timestamps on low-resolution Windows clocks.
            Thread.Sleep(30);
            var sample = new FlightSample(DateTimeOffset.UtcNow, false, 25000, 0, 400)
                { Simulator = new(generation, null, "A320") };
            window.PublishPositionedSample(sample, 39.5, longitude);
        }
        try
        {
            using var stream = new MemoryStream("""
                {"type":"FeatureCollection","atcx":{"source":"https://example.org/test","license":"Synthetic",
                 "version":"test","effectiveUtc":"2020-01-01T00:00:00Z","expiresUtc":"2099-01-01T00:00:00Z","crs":"WGS84"},
                 "features":[{"type":"Feature","properties":{"city_id":"CN-131100"},"geometry":{"type":"Polygon",
                 "coordinates":[[[116,39],[116.50001,39],[116.50001,40],[116,40],[116,39]]]}},
                 {"type":"Feature","properties":{"city_id":"CN-370100"},"geometry":{"type":"Polygon",
                 "coordinates":[[[116.50001,39],[116.50003,39],[116.50003,40],[116.50001,40],[116.50001,39]]]}},
                 {"type":"Feature","properties":{"city_id":"CN-430100"},"geometry":{"type":"Polygon",
                 "coordinates":[[[116.50003,39],[117,39],[117,40],[116.50003,40],[116.50003,39]]]}}]}
                """u8.ToArray());
            window.RegisterSimulatedCityBoundaries(SimulatedCityBoundaryIndex.Load(stream));
            Click("StartButton");
            foreach (var report in new[] { "正在推出", "正在滑出", "到达等待点", "开始起飞滑跑", "已离地", "进入巡航" })
            {
                pilot.Text = report;
                Click("SendButton");
            }
            Click("EndButton");
            Click("ResumeButton");
            Frame(1);
            if (Calls() != 0) throw new Exception("Single fix triggered city contact.");
            Frame(1);
            if (Calls() != 1 || !status.Text.Contains("SIM-160.775"))
                throw new Exception("Missing confirmed city call on the text-only flight.");
            window.Publish(null);
            Frame(2);
            Frame(2);
            if (Calls() != 1 || !status.Text.Contains("SIM-160.775"))
                throw new Exception("Reconnect repeated or lost the confirmed city.");
            Frame(2, 116.50004);
            if (!transcript.Text.Contains("估算途经") || !transcript.Text.Contains("济南区调（SIM-192.125）") ||
                transcript.Text.Contains("请联系济南区调") || transcript.Text.Contains("请联系长沙区调"))
                throw new Exception("A fully crossed SIM city must be history only, not a late contact.");
            Frame(2, 116.50004);
            if (!transcript.Text.Contains("请联系长沙区调") || !status.Text.Contains("SIM-193.175"))
                throw new Exception("Destination needs its own second fix after a transit.");
            Click("CityClear");
            if (status.Text.Contains("160.775") || status.Text.Contains("193.175")) throw new Exception("Disabled city still active.");
            Click("EndButton");
        }
        finally { window.Close(); }
        Console.WriteLine("PASS: synthetic SIM city text entry and reconnect without voice.");
    }
}
