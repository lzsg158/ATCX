using System.IO;
using System.Text.Json;
using System.Windows;
using ATCX.SimConnect.Windows;

namespace ATCX.Desktop;

public partial class MainWindow
{
    private async void CaptureSceneryFacility(object sender, RoutedEventArgs e)
    {
        if (simConnectClient is not { IsConnected: true } client)
        {
            FacilityStatus.Text = "请先连接 MSFS 2024；没有机场设施数据，不会回退 CSV。";
            return;
        }

        var generation = client.Generation;
        var icao = FacilityIcao.Text.Trim();
        FacilityStatus.Text = $"正在读取 {icao}；不启用滑行或跑道引导。";
        if (sender is System.Windows.Controls.Button button) button.IsEnabled = false;
        FacilityIcao.IsEnabled = false;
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
            FacilityIcao.IsEnabled = true;
            if (sender is System.Windows.Controls.Button reset) reset.IsEnabled = true;
        }
    }
}
