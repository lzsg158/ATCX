using System.IO;
using System.Windows;
using ATCX.Core.Acc;
using ATCX.Core.Recording;

namespace ATCX.Desktop;

public partial class FlightWindow
{
    private FlightRecorder? endedRecorder;

    internal void ObserveNearbyTraffic(AccRadarTrack[] tracks) =>
        driver?.Recorder.Traffic(tracks, DateTimeOffset.UtcNow);

    private async void SaveRecording(object sender, RoutedEventArgs e)
    {
        var recorder = driver?.Recorder ?? endedRecorder;
        if (recorder is null)
        {
            Feedback.Text = "没有可导出的飞行记录。 / No flight recording available.";
            return;
        }
        var dialog = new Microsoft.Win32.SaveFileDialog
        {
            FileName = "ATCX-Training.atcxrec", Filter = "ATCX event recording (*.atcxrec)|*.atcxrec",
            AddExtension = true, OverwritePrompt = true
        };
        if (dialog.ShowDialog(this) != true) return;
        try
        {
            var recording = recorder.Snapshot();
            var path = dialog.FileName;
            await Task.Run(() => WriteRecording(path, recording));
            Feedback.Text = $"事件 / Events: {recording.Events.Count} · 已滚出 / Dropped: {recording.Dropped}";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            Feedback.Text = "记录保存失败，请检查位置和权限。 / Cannot save recording. Check folder and permissions.";
        }
    }

    private static void WriteRecording(string path, FlightRecording recording)
    {
        var bytes = FlightArchive.Export(recording);
        var temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var file = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                file.Write(bytes);
                file.Flush(flushToDisk: true);
            }
            File.Move(temp, path, overwrite: true);
        }
        finally { File.Delete(temp); }
    }
}
