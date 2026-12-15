using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using ATCX.SimConnect.Windows;

namespace ATCX.Desktop;

public partial class MainWindow
{
    private readonly Button compareFacility = new()
    {
        Content = "人工对照已复核地景（不授权）", Margin = new Thickness(0,6,0,0),
        Padding = new Thickness(8,4,8,4), HorizontalAlignment = HorizontalAlignment.Left
    };
    private Action? endComparison;
    protected override void OnContentRendered(EventArgs e)
    {
        base.OnContentRendered(e);
        if (compareFacility.Parent != null || FacilityStatus.Parent is not StackPanel panel) return;
        panel.Children.Insert(panel.Children.IndexOf(FacilityStatus), compareFacility);
        compareFacility.Click += CompareFacility;
        FacilityIcao.TextChanged += (_,_) => endComparison?.Invoke();
        Closed += (_,_) => endComparison?.Invoke();
    }

    private async void CompareFacility(object sender, RoutedEventArgs e)
    {
        endComparison?.Invoke();
        if (simConnectClient is not { IsConnected: true } client)
        {
            FacilityStatus.Text = "请先连接 MSFS 2024；不使用历史资料回退。";
            return;
        }
        var generation = client.Generation;
        var icao = FacilityIcao.Text.Trim().ToUpperInvariant();
        var panel = new StackPanel { Margin = new Thickness(18) };
        var form = new Window
        {
            Title = "仅供模拟 · 人工地景对照", Owner = this, Width = 520,
            SizeToContent = SizeToContent.Height, WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Content = panel
        };
        panel.Children.Add(new TextBlock { TextWrapping = TextWrapping.Wrap,
            Text = "请使用与游戏内画面逐项核对过的独立记录。地景包身份由你提供，不能通过设施回包自动验证。仅比较，不授予滑行、占用或穿越许可。" });
        TextBox Field(string prompt, int limit)
        {
            panel.Children.Add(new TextBlock { Text = prompt, Margin = new Thickness(0,10,0,2) });
            var input = new TextBox { MaxLength = limit };
            panel.Children.Add(input);
            return input;
        }
        var airport = Field("复核记录中的机场 ICAO",4);
        var reference = Field("记录中的地景包 ID|版本|加载优先级",192);
        var observed = Field("当前游戏中的地景包 ID|版本|加载优先级",192);
        var hash = Field("独立复核记录的 Fingerprint（SHA-256）",64);
        var counts = Field("GroundReviewCounts：跑道数/滑行点数/路径数/停机位数/等待点数",48);
        var apply = new Button { Content = "已人工核对，重新采集并比较", Margin = new Thickness(0,16,0,0) };
        apply.Click += (_,_) => form.DialogResult = true;
        panel.Children.Add(apply);
        bool SameSource() => IsLoaded && ReferenceEquals(simConnectClient,client) && client.IsConnected &&
            !client.Completion.IsCompleted && generation == client.Generation &&
            icao == FacilityIcao.Text.Trim().ToUpperInvariant();
        if (form.ShowDialog() != true || !SameSource()) return;
        CaptureFacilityButton.IsEnabled = FacilityIcao.IsEnabled = compareFacility.IsEnabled = false;
        try
        {
            FacilityStatus.Text = "正在重新采集机场设施……";
            var result = await client.CaptureAirportFacilitiesAsync(icao);
            if (!SameSource() || result.Snapshot is not { } snapshot)
            {
                FacilityStatus.Text = "未获得当前来源完整采集；未对照，不回退 CSV。";
                return;
            }
            var package = observed.Text;
            var outcome = client.CompareAirportReference(snapshot, airport.Text, reference.Text,
                package, hash.Text.ToUpperInvariant(), counts.Text);
            FacilityStatus.Text = outcome switch
            {
                FacilityComparison.MatchesOperatorReference =>
                    $"{icao} 设施指纹与人工记录相符（最长 5 分钟）。地景身份未经独立验证，无管制授权。",
                FacilityComparison.IdentityMismatch => "机场或地景包身份不符，请复核名称、版本和加载优先级。",
                FacilityComparison.ContentMismatch => "设施指纹或五项数量不符，需重新检查地景。",
                FacilityComparison.IncompleteGround => "缺少可关联的跑道、滑行道、停机位或等待点证据。",
                _ => "来源已失效或无法监测重载，不能对照。"
            };
            if (outcome != FacilityComparison.MatchesOperatorReference) return;
            var monitor = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
            endComparison = () =>
            {
                monitor.Stop();
                client.ClearAirportComparison();
                endComparison = null;
                FacilityStatus.Text = "地景对照已清除，请重新核对。";
            };
            monitor.Tick += (_,_) =>
            {
                if (!SameSource() || !client.HasCurrentAirportComparison(snapshot,icao,package))
                    endComparison?.Invoke();
            };
            monitor.Start();
        }
        finally { CaptureFacilityButton.IsEnabled = FacilityIcao.IsEnabled = compareFacility.IsEnabled = true; }
    }

    private async void CaptureSceneryFacility(object sender, RoutedEventArgs e)
    {
        endComparison?.Invoke();
        if (simConnectClient is not { IsConnected: true } client)
        {
            FacilityStatus.Text = "请先连接 MSFS 2024；没有机场设施数据，不会回退 CSV。";
            return;
        }

        var generation = client.Generation;
        var icao = FacilityIcao.Text.Trim();
        FacilityStatus.Text = $"正在读取 {icao}；不启用滑行或跑道引导。";
        if (sender is System.Windows.Controls.Button button) button.IsEnabled = false;
        compareFacility.IsEnabled = FacilityIcao.IsEnabled = false;
        try
        {
            var result = await client.CaptureAirportFacilitiesAsync(icao);
            bool Current() => IsLoaded && ReferenceEquals(simConnectClient, client) && client.IsConnected &&
                !client.Completion.IsCompleted &&
                client.Generation == generation && FacilityIcao.Text.Trim().Equals(icao, StringComparison.OrdinalIgnoreCase);
            if (!Current() || result.Snapshot is not { } snapshot)
            {
                FacilityStatus.Text = !Current() ? "机场或模拟器来源已改变，请重新读取。" :
                    $"未取得完整设施：{result.Status}；不回退 CSV。";
                return;
            }

            var dialog = new Microsoft.Win32.SaveFileDialog
            {
                Title = "保存 SimConnect 机场诊断（未核验地景）",
                Filter = "机场诊断 (*.json)|*.json", FileName = $"{snapshot.Icao}-simconnect-unverified.json"
            };
            if (dialog.ShowDialog(this) == true)
            {
                if (!Current())
                {
                    FacilityStatus.Text = "机场或模拟器来源已改变，没有导出旧数据。";
                    return;
                }
                await using var stream = File.Create(dialog.FileName);
                await JsonSerializer.SerializeAsync(stream, snapshot, new JsonSerializerOptions { WriteIndented = true });
                FacilityStatus.Text = $"{snapshot.Icao} 已导出诊断。地景未核验，不能用于管制许可。";
            }
            else FacilityStatus.Text = "取消导出；地景仍未核验。";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            FacilityStatus.Text = "无法保存机场设施诊断。";
        }
        finally
        {
            compareFacility.IsEnabled = FacilityIcao.IsEnabled = true;
            if (sender is System.Windows.Controls.Button reset) reset.IsEnabled = true;
        }
    }
}
