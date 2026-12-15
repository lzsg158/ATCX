using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using ATCX.Core.Continuity;

namespace ATCX.Desktop;

public partial class MainWindow
{
    // Snapshot only the host that owns this exact flight. Do not request new telemetry.
    internal (long? Generation, FlightSample? Native, bool LocalWeather, bool Package) RuntimeHost(FlightWindow window)
    {
        if (!ReferenceEquals(flightWindow, window)) return default;
        if (simConnectClient is not { IsConnected: true } client)
            return (null, null, false, approvedGround is not null);
        var id = client.Generation;
        var weather = client.ReadLocalAtmosphere();
        var fresh = weather?.Fresh(id, DateTimeOffset.UtcNow) == true;
        return client.IsConnected && id == client.Generation && ReferenceEquals(client, simConnectClient)
            ? (id, latestGroundSample, fresh, approvedGround is not null)
            : (null, null, false, approvedGround is not null);
    }
}

public partial class FlightWindow
{
    private Window? sourceInspector;

    private void ShowRuntimeSources(object sender, RoutedEventArgs e)
    {
        if (sourceInspector is { } existing) { existing.Activate(); return; }
        var output = new TextBox
        {
            IsReadOnly = true, IsReadOnlyCaretVisible = false, TextWrapping = TextWrapping.Wrap,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto, FontSize = 15, Padding = new Thickness(20)
        };
        var panel = new Window
        {
            Title = "ATCX · MSFS 2024 · 数据源检查 / Runtime sources", Width = 760, Height = 620,
            Owner = this, WindowStartupLocation = WindowStartupLocation.CenterOwner, Content = output
        };
        sourceInspector = panel;
        var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        void Refresh()
        {
            var text = DescribeRuntimeSources();
            if (output.Text != text) output.Text = text;
        }
        timer.Tick += (_, _) => Refresh();
        panel.Closed += (_, _) => { timer.Stop(); sourceInspector = null; };
        Refresh();
        panel.Show();
        timer.Start();
    }

    private string DescribeRuntimeSources()
    {
        var host = (Owner as MainWindow)?.RuntimeHost(this) ?? default;
        var phase = session?.Phase ?? FlightPhase.AtStand;
        var report = RuntimeSourceReport.Inspect(session?.Inputs ?? standbyInputs, DateTimeOffset.UtcNow,
            phase, host.Generation, host.Native, routePosition, verticalEvidenceSource);
        var b = new StringBuilder();
        string L(string zh, string en) => Cn ? zh : en;
        string Signal(RuntimeSignal signal) => signal switch
        {
            RuntimeSignal.Current => L("当前观测", "Current observation"),
            RuntimeSignal.Disconnected => L("请连接 MSFS 2024", "Connect MSFS 2024"),
            RuntimeSignal.Conflict => L("数据冲突，核对主备源", "Conflicting feeds; compare primary and backup"),
            RuntimeSignal.Stale => L("过期或时间错位，等待新帧", "Stale or time mismatch; wait for new data"),
            RuntimeSignal.Unbound => L("来源不符，核对换机及重连", "Unbound; check aircraft reload and reconnect"),
            RuntimeSignal.Ground => L("地面阶段不适用", "Airborne only"),
            _ => L("无同帧数据，检查输入", "No matching sample; check input")
        };
        void Service(string name, bool registered) => b.AppendLine(name + "   ·   " +
            (registered ? L("已注册，时效未核验", "Registered, currency unverified") : L("未注册", "Not registered")));

        b.AppendLine(L("模拟训练 · 只读检查，不签发许可", "Simulation only · Read-only, never a clearance"));
        b.AppendLine(session is null ? L("航前检查", "Preflight") : phase.ToString());
        b.AppendLine(report.Focus switch
        {
            RuntimeFocus.Clearance => L("放行：需独立签发和复核，并接入受监督的接收席。导入计划不能授权。",
                "Clearance: separate issuer, reviewer and supervised receiving desk required. Imports grant nothing."),
            RuntimeFocus.Taxi => L("地面：先核验当前地景、滑行许可和等待点。离线包不能确认实景。",
                "Ground: verify active scenery, taxi clearance and hold points. An offline package is insufficient."),
            RuntimeFocus.Runway => L("塔台：需独立核验跑道占用及脱离。附近交通不能证明跑道空闲。",
                "Tower: verify occupancy and exit independently. Nearby traffic cannot prove a clear runway."),
            RuntimeFocus.Vertical => L("离场 / 区调：核对航路、目的地标高、性能和气象。空速并非高度许可。",
                "Departure / Center: check route, field elevation, performance and weather. IAS is not altitude authority."),
            RuntimeFocus.Arrival => L("进近：核验程序限制和跑道状态；复飞后重新协调，不沿用原下降。",
                "Approach: check restrictions and runway status; re-coordinate after go-around, not the old descent."),
            RuntimeFocus.Parked => L("停妥：下次飞行重新核对数据和许可。", "Parked: recheck sources and clearances next flight."),
            _ => L("阶段未知，请核对航班。", "Unknown phase; check flight.")
        });
        b.AppendLine().AppendLine("SimConnect   ·   " + Signal(report.Primary));
        b.AppendLine(L("GPS 下一点（非完整航路）", "GPS next fix (not full route)") + "   ·   " + Signal(report.Gps));
        b.AppendLine("IAS   ·   " + Signal(report.Ias));
        b.AppendLine(L("本机气象（非航路预报）", "Local weather (not route forecast)") + "   ·   " +
            (host.LocalWeather ? L("当前独立观测", "Current separate observation") : L("无有效观测", "No current observation")));
        b.AppendLine().AppendLine(L("注册状态 · 不调用签发或复核接口", "Wiring only · No authorizations or reviews requested"));
        Service(L("模拟控制器", "Simulation controller"), controller is not null);
        b.AppendLine(L("受监督接收席", "Supervised receiving desk") + "   ·   " +
            (receivingStation?.IsVisible == true ? L("已打开，非已接收", "Open, not acceptance") : L("未打开", "Not open")));
        Service(L("航路签发", "Route issuer"), routeServices?.Authority is not null);
        Service(L("独立复核", "Independent reviewer"), routeServices?.Reviewer is not null);
        Service(L("机型适配器", "Aircraft adapter"), aircraftAdapters.Count != 0);
        Service(L("垂直规划", "Vertical planning"), report.HasVerticalPlanner);
        Service(L("交通图（非全覆盖证明）", "Traffic picture (not coverage)"), Traffic is not null);
        Service(L("跑道身份和脱离", "Runway identity and exit"), runwayProvider is not null);
        Service(L("地面离线审核服务", "Offline ground package service"), host.Package);
        b.AppendLine(L("实时地景身份未核验。缺少独立来源时保持人工协调。",
            "Live scenery identity unverified. Use manual coordination if sources are missing."));
        return b.ToString();
    }
}
