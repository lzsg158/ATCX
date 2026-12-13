using System.Collections.ObjectModel;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using ATCX.Core.Domain;
using ATCX.Speech.Doubao;

namespace ATCX.Desktop;

public partial class MainWindow : Window
{
    private readonly string path = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ATCX", "voices.json");
    private readonly List<SeatRow> rows = new();
    private readonly ObservableCollection<VoiceOption> voiceResults = new();
    private readonly List<VoiceOption> knownVoices =
    [
        new("甜美桃子", "zh_female_tianmeitaozi_uranus_bigtts", "中文", "女声"),
        new("大益", "zh_male_dayi_uranus_bigtts", "中文", "男声")
    ];

    public MainWindow() { InitializeComponent(); VoiceResults.ItemsSource = voiceResults; }

    private async void LoadSettings(object sender, RoutedEventArgs e)
    {
        try
        {
            var settings = await ControllerVoiceStore.LoadAsync(path);
            rows.Clear();
            foreach (var position in Enum.GetValues<ControllerPosition>())
            {
                var saved = settings.Selections.FirstOrDefault(s => s.Position == position);
                rows.Add(new SeatRow { Position = position, Chinese = saved?.ChineseVoiceId, English = saved?.EnglishVoiceId });
            }
            Seats.ItemsSource = rows;
            TargetSeat.ItemsSource = rows;
            TargetSeat.DisplayMemberPath = nameof(SeatRow.Name);
            if (rows.Count > 0) TargetSeat.SelectedIndex = 0;
            TargetLanguage.SelectedIndex = 0;
            RefreshVoiceResults();
            Status.Text = "本地音色配置已读取；音色库仅显示已确认的候选 ID。";
        }
        catch (Exception ex) { Status.Text = "读取失败：" + ex.Message; }
    }

    private void SearchVoicesChanged(object sender, TextChangedEventArgs e) => RefreshVoiceResults();

    private void RefreshVoiceResults()
    {
        if (VoiceResults is null) return;
        var query = VoiceSearch?.Text?.Trim() ?? string.Empty;
        voiceResults.Clear();
        foreach (var voice in knownVoices.Where(v =>
            string.IsNullOrWhiteSpace(query) ||
            v.Name.Contains(query, StringComparison.OrdinalIgnoreCase) ||
            v.Id.Contains(query, StringComparison.OrdinalIgnoreCase)))
            voiceResults.Add(voice);
    }

    private void ApplyVoice(object sender, RoutedEventArgs e)
    {
        if (TargetSeat.SelectedItem is not SeatRow seat || VoiceResults.SelectedItem is not VoiceOption voice)
        { Status.Text = "请先选择目标席位和音色。"; return; }
        if (TargetLanguage.SelectedIndex == 0) seat.Chinese = voice.Id;
        else seat.English = voice.Id;
        Seats.Items.Refresh();
        Status.Text = $"已将 {voice.Name} 应用到 {seat.Name} 的{(TargetLanguage.SelectedIndex == 0 ? "中文" : "英文")}音色；请保存配置。";
    }

    private async void SaveSettings(object sender, RoutedEventArgs e)
    {
        if (rows.Count != 6) { Status.Text = "配置未加载，不能保存。"; return; }
        try
        {
            var settings = new ControllerVoiceAssignments();
            foreach (var row in rows)
                settings.SetSelection(new(row.Position, Clean(row.Chinese), Clean(row.English)));
            await ControllerVoiceStore.SaveAsync(path, settings);
            Status.Text = "配置已保存到本机";
        }
        catch (Exception ex) { Status.Text = "保存失败：" + ex.Message; }
    }

    private static string? Clean(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();
}

public sealed class SeatRow
{
    public ControllerPosition Position { get; init; }
    public string Name => Position switch { ControllerPosition.Clearance => "放行", ControllerPosition.Ground => "地面", ControllerPosition.Tower => "塔台", ControllerPosition.Approach => "进近", ControllerPosition.Departure => "离场", _ => "区调" };
    public string? Chinese { get; set; }
    public string? English { get; set; }
}
public sealed record VoiceOption(string Name, string Id, string Language, string Gender);
