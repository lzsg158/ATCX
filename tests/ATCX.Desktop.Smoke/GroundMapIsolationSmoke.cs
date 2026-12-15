using System.Windows;
using System.Windows.Controls;
using ATCX.Core.Airports;
using ATCX.Desktop;

internal static class GroundMapIsolationSmoke
{
    // The actual map button must stay fail-closed even before a simulator or driver exists.
    private static GroundPackage ApprovedPackage(DateTimeOffset now)
    {
        var Start = new ATCX.Core.Acc.GeoPoint(0, 0);
        var Mid = new ATCX.Core.Acc.GeoPoint(0, .001);
        var Hold = new ATCX.Core.Acc.GeoPoint(0, .002);
        const string json = """
        {"type":"FeatureCollection","features":[
        {"type":"Feature","id":"A","properties":{"kind":"Taxiway"},"geometry":{"type":"LineString","coordinates":[[0,0],[0.001,0],[0.002,0]]}},
        {"type":"Feature","id":"S","properties":{"kind":"Stand"},"geometry":{"type":"Point","coordinates":[0,0]}},
        {"type":"Feature","id":"H","properties":{"kind":"HoldShortPoint"},"geometry":{"type":"Point","coordinates":[0.002,0]}},
        {"type":"Feature","id":"R","properties":{"kind":"Runway","name":"17L"},"geometry":{"type":"Polygon","coordinates":[[[0.0025,-0.01],[0.003,-0.01],[0.003,0.01],[0.0025,0.01],[0.0025,-0.01]]]}},
        {"type":"Feature","id":"X","properties":{"kind":"RestrictedArea"},"geometry":{"type":"Polygon","coordinates":[[[0.0004,0.0001],[0.0006,0.0001],[0.0006,0.0003],[0.0004,0.0003],[0.0004,0.0001]]]}}
        ]}
        """;
        return new("CN","2612","Synthetic fixture only","local://fixture",now.AddDays(-1),now.AddDays(1),json,
            new("TEST","V1",[new("S",Start),new("M",Mid),new("H",Hold,true,"17L")],
                [new("S","M","A"),new("M","H","A")]),
            [new("P1",GroundLeg.Pushback,["S","M"]),new("A1",GroundLeg.TaxiOut,["S","M","H"]),
              new("A2",GroundLeg.TaxiOut,["M","H"]),new("I1",GroundLeg.TaxiIn,["M","S"])]);
    }

    public static void Check()
    {
        var main = new MainWindow();
        try
        {
            var stamp = DateTimeOffset.UtcNow;
            var reviewed = new GroundDeployment((_, _, _, _, _, _) => true);
            if (!reviewed.Activate(System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(ApprovedPackage(stamp)), stamp) ||
                reviewed.Current(stamp)?.AirportIcao != "TEST")
                throw new Exception("Synthetic reviewed package fixture did not activate.");
            main.RegisterGroundDeployment(reviewed);
            main.Show();
            ((Button)main.FindName("CaptureFacilityButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            if (!((TextBlock)main.FindName("FacilityStatus")).Text.Contains("不会回退 CSV"))
                throw new Exception("Facility diagnostics without a native connection must not open a save dialog or fall back.");
            var now = DateTimeOffset.UtcNow;
            var geometry = new AirportGroundDataset("ZBAD",
                new("SMOKE", "legacy", "training", now, now, now.AddDays(1), AirportDataTrust.VerifiedOfficial),
                [new("test", AirportFeatureKind.Stand, "STAND", [new(1, 1)])]);
            var sample = new AircraftGroundSnapshot(new(1, 1), 90, 10, true, now);
            var result = new GroundGuidanceResult(GroundMovementState.Taxiing, null, 42, [], true, "STALE");
            for (var i = 0; i < 2; i++)
            {
                ((Button)main.FindName("OpenGroundMapButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                var map = main.OwnedWindows.OfType<AirportGroundMapWindow>().Single();
                if (((TextBlock)map.FindName("AirportText")).Text.Contains("TEST") ||
                    ((Canvas)map.FindName("MapCanvas")).Children.Count != 0)
                    throw new Exception("Live view fell back to a reviewed package without any active scenery.");
                map.UpdateScene(geometry, null, sample, result);
                map.ConfigureAirportScene(geometry, null, result);
                map.UpdateAircraftSnapshot(sample);
                if (((WrapPanel)map.FindName("PackageControls")).Visibility != Visibility.Collapsed ||
                    ((TextBlock)map.FindName("AirportText")).Text.Contains("ZBAD") ||
                    ((TextBlock)map.FindName("AircraftText")).Text.Contains("90°") ||
                    ((TextBlock)map.FindName("InstructionText")).Text.Contains("STALE") ||
                    ((ProgressBar)map.FindName("ProgressBar")).Value != 0 ||
                    ((Canvas)map.FindName("MapCanvas")).Children.Count != 0)
                    throw new Exception("Unverified data reached a live airport map");
                map.Close();
            }
            Console.WriteLine("PASS: live airport map ignores offline geometry, guidance and synthetic position before connection and after reopen.");
        }
        finally { main.Close(); }
    }
}
