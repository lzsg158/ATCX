using System.Diagnostics;
using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Threading;
using ATCX.Core.Recording;

namespace ATCX.Desktop;

public partial class FlightReplayWindow : Window
{
    private readonly FlightReplay replay;
    private readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromMilliseconds(100) };
    private long last;
    private bool refreshing;

    public FlightReplayWindow(FlightReplay replay)
    {
        this.replay = replay;
        InitializeComponent();
        Timeline.ItemsSource = replay.Recording.Events;
        PositionSlider.Maximum = replay.Duration.TotalSeconds;
        timer.Tick += Tick;
        Closed += (_, _) => { timer.Stop(); timer.Tick -= Tick; };
        Refresh();
    }

    private void Tick(object? sender, EventArgs e)
    {
        var now = Stopwatch.GetTimestamp();
        replay.Advance(Stopwatch.GetElapsedTime(last, now));
        last = now;
        if (replay.AtEnd) Pause();
        Refresh();
    }

    private void Pause()
    {
        timer.Stop();
        PlayButton.Content = "播放 / Play";
    }

    private void Restart(object sender, RoutedEventArgs e)
    {
        Pause();
        replay.Reset();
        Refresh();
    }

    private void Toggle(object sender, RoutedEventArgs e)
    {
        if (timer.IsEnabled) { Pause(); return; }
        if (replay.AtEnd) replay.Reset();
        if (replay.Recording.Events.Count == 0) return;
        last = Stopwatch.GetTimestamp();
        PlayButton.Content = "暂停 / Pause";
        timer.Start();
    }

    private void Step(object sender, RoutedEventArgs e)
    {
        Pause();
        replay.Step();
        Refresh();
    }

    private void Seek(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (refreshing || !IsLoaded) return;
        Pause();
        replay.Seek(TimeSpan.FromSeconds(e.NewValue));
        Refresh();
    }

    private void Refresh()
    {
        refreshing = true;
        try
        {
            PositionSlider.Value = replay.Position.TotalSeconds;
            Timeline.SelectedItem = replay.Current;
            if (replay.Current is { } row) Timeline.ScrollIntoView(row);
            Status.Text = $"{replay.Position:g} / {replay.Duration:g}   ·   {replay.Index + 1}/{replay.Recording.Events.Count}   ·   已滚出 / Dropped: {replay.Recording.Dropped}";
        }
        finally { refreshing = false; }
    }

    private async void Export(object sender, RoutedEventArgs e)
    {
        var dialog = new Microsoft.Win32.SaveFileDialog
        {
            FileName = "ATCX-Diagnostics.csv", Filter = "CSV (*.csv)|*.csv", AddExtension = true,
            OverwritePrompt = true
        };
        if (dialog.ShowDialog(this) != true) return;
        var path = dialog.FileName;
        try
        {
            await Task.Run(() =>
            {
                var temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
                try
                {
                    using (var writer = new StreamWriter(new FileStream(temp, FileMode.CreateNew,
                        FileAccess.Write, FileShare.None), new UTF8Encoding(false)))
                        replay.WriteDiagnostics(writer);
                    File.Move(temp, path, overwrite: true);
                }
                finally { File.Delete(temp); }
            });
            Feedback.Text = "诊断已导出，不含原始对话。 / Diagnostics exported without raw dialogue.";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Feedback.Text = "导出失败，请检查文件位置。 / Export failed. Check the selected location.";
        }
    }
}
