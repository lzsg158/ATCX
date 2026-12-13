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
    public MainWindow() { InitializeComponent(); }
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
            Status.Text = "音色配置已读取";
        }
        catch (Exception ex) { Status.Text = "读取失败：" + ex.Message; }
    }
    private async void SaveSettings(object sender, RoutedEventArgs e)
    {
        if (rows.Count != 6) { Status.Text = "配置未加载，不能保存。"; return; }
        try
        {
            Seats.CommitEdit(DataGridEditingUnit.Cell, true);
            Seats.CommitEdit(DataGridEditingUnit.Row, true);
            var settings = new ControllerVoiceAssignments();
            foreach (var row in rows)
                settings.SetSelection(new(row.Position, Clean(row.Chinese), Clean(row.English)));
            await ControllerVoiceStore.SaveAsync(path, settings);
            Status.Text = "配置已保存";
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
