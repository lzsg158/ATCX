using System.IO;
using System.Windows;
using ATCX.Core.Recording;

namespace ATCX.Desktop;

public partial class FlightWindow
{
    private async void OpenRecording(object sender, RoutedEventArgs e)
    {
        var dialog = new Microsoft.Win32.OpenFileDialog
        {
            Filter = "ATCX event recording (*.atcxrec)|*.atcxrec",
            CheckFileExists = true, Multiselect = false
        };
        if (dialog.ShowDialog(this) != true) return;
        try
        {
            var path = dialog.FileName;
            var replay = await Task.Run(() =>
            {
                using var input = File.OpenRead(path);
                return FlightReplay.Load(input);
            });
            if (IsLoaded) new FlightReplayWindow(replay) { Owner = this }.Show();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            Feedback.Text = "无法读取或校验记录，未改变当前航班。 / Recording unavailable or invalid. Live flight unchanged.";
        }
    }
}
