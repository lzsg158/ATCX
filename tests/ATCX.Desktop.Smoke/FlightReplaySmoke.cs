using System.Windows;
using System.Windows.Controls;
using ATCX.Core.Continuity;
using ATCX.Core.Domain;
using ATCX.Core.Recording;
using ATCX.Desktop;

internal static class FlightReplaySmoke
{
    public static void Check()
    {
        var at = DateTimeOffset.UnixEpoch;
        var driver = new SimulationControllerDriver(new(new("ZBAD", "ZSJN", "CCA1234", "A320")));
        driver.Receive("pushing back", Language.InternationalEnglish, at);
        driver.Close(at.AddSeconds(2));
        var recording = driver.Recorder.Snapshot();
        using var file = new System.IO.MemoryStream(FlightArchive.Export(recording));
        var replay = FlightReplay.Load(file);
        var viewer = new FlightReplayWindow(replay);
        var timeline = (DataGrid)viewer.FindName("Timeline");
        if (!timeline.IsReadOnly || timeline.Items.Count != recording.Events.Count ||
            !((TextBlock)viewer.FindName("Status")).Text.Contains("Dropped", StringComparison.Ordinal))
            throw new Exception("The offline event viewer did not expose its read-only history.");
        var toggle = (Button)viewer.FindName("PlayButton");
        toggle.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        if (!(toggle.Content as string ?? "").Contains("Pause", StringComparison.Ordinal))
            throw new Exception("Replay did not begin playback.");
        toggle.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        if (!(toggle.Content as string ?? "").Contains("Play", StringComparison.Ordinal))
            throw new Exception("Replay did not pause.");
        viewer.Close();
    }
}
