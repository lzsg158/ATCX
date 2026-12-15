using System.Windows;
using System.Windows.Threading;

namespace ATCX.Desktop;

public partial class MainWindow
{
    // Expire the display even when no new telemetry or disconnect callback arrives.
    private readonly DispatcherTimer atmosphereTimer = new() { Interval = TimeSpan.FromMilliseconds(500) };

    private void LoadAtmosphere(object sender, RoutedEventArgs e)
    {
        atmosphereTimer.Tick -= RefreshAtmosphere;
        atmosphereTimer.Tick += RefreshAtmosphere;
        RefreshAtmosphere(sender, e);
        atmosphereTimer.Start();
    }

    private void UnloadAtmosphere(object sender, RoutedEventArgs e)
    {
        atmosphereTimer.Stop();
        atmosphereTimer.Tick -= RefreshAtmosphere;
    }

    private void RefreshAtmosphere(object? sender, EventArgs e)
    {
        LocalAtmosphereStatus.Text = simConnectClient?.ReadLocalAtmosphere() is { } sample
            ? $"模拟器本机气象（接收 {sample.ReceivedUtc:HH:mm:ss} UTC，{sample.AltitudeFeet:F0} ft） " +
              $"真风向 {sample.WindDegreesTrue:000}° / {sample.WindKnots:F1} kt  ·  {sample.TemperatureCelsius:F1} °C  ·  " +
              $"环境气压 {sample.PressureInHg:F2} inHg（非 QNH，非航路预报）"
            : "模拟器本机气象暂无有效观测";
    }
}
