using System.Collections.ObjectModel;
using System.IO;
using ATCX.Speech;
using ATCX.Speech.Audio;
using ATCX.Audio.Windows;
using System.Windows;
using System.Windows.Controls;
using ATCX.Core.Domain;
using ATCX.Speech.Doubao;
using ATCX.SimConnect.Windows;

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

    private readonly VoicePreviewService preview = new(new DoubaoTtsProvider(DoubaoTtsOptions.FromEnvironment()), new WindowsAudioOutput());
    private CancellationTokenSource? previewCancellation;
    private SimConnectNativeClient? simConnectClient;
    private CancellationTokenSource? simulatorLifetime;
    private Task? simulatorSupervisor;
    private RadarWindow? radarWindow;
    private FlightWindow? flightWindow;

    private AirportGroundMapWindow? airportGroundMapWindow;
    private ATCX.Core.Airports.AircraftGroundSnapshot? latestGroundSnapshot;

    private void OpenAirportGroundMap(object sender, RoutedEventArgs e)
    {
        if (airportGroundMapWindow is not null && airportGroundMapWindow.IsVisible)
        {
            airportGroundMapWindow.Activate();
            return;
        }

        airportGroundMapWindow = new AirportGroundMapWindow { Owner = this };
        airportGroundMapWindow.Closed += (_, _) => airportGroundMapWindow = null;
        airportGroundMapWindow.BindGround(approvedGround, PaintGround);
        PaintGround();
        airportGroundMapWindow.Show();
    }

    private void ResetGroundScene()
    {
        latestGroundSnapshot = null;
        latestGroundSample = null;
        airportGroundMapWindow?.UpdateScene(null, null, null, null);
    }

    private void OpenFlight(object sender, RoutedEventArgs e)
    {
        if (flightWindow is not null) { flightWindow.Activate(); return; }
        flightWindow = new FlightWindow(rows) { Owner = this };
        flightWindow.Closed += (_, _) => flightWindow = null;
        flightWindow.Show();
    }

    private ATCX.Core.Acc.AccSectorDirectory? radarSectors;
    private ATCX.Core.Acc.SimulatedRouteDirectory? simulatedRouteDirectory;

    private async void ImportNationalAirportData(object sender, RoutedEventArgs e)
    {
        string? SelectCsv(string title)
        {
            var dialog = new Microsoft.Win32.OpenFileDialog
            {
                Title = title,
                Filter = "CSV 文件 (*.csv)|*.csv|所有文件 (*.*)|*.*",
                CheckFileExists = true,
                Multiselect = false
            };
            return dialog.ShowDialog(this) == true ? dialog.FileName : null;
        }

        var airportsPath = SelectCsv("选择 airports.csv（机场数据）");
        if (airportsPath is null) { Status.Text = "机场数据导入已取消。"; return; }
        var runwaysPath = SelectCsv("选择 runways.csv（跑道数据）");
        if (runwaysPath is null) { Status.Text = "机场数据导入已取消。"; return; }
        var frequenciesPath = SelectCsv("选择 airport-frequencies.csv（机场频率数据）");
        if (frequenciesPath is null) { Status.Text = "机场数据导入已取消。"; return; }
        var navaidsPath = SelectCsv("选择 navaids.csv（导航设施数据）");
        if (navaidsPath is null) { Status.Text = "机场数据导入已取消。"; return; }

        try
        {
            ((Button)sender).IsEnabled = false;
            Status.Text = "正在后台构建训练航路与扇区…";
            var result = await Task.Run(() =>
            {
                using var airportsReader = File.OpenText(airportsPath);
                using var runwaysReader = File.OpenText(runwaysPath);
                using var frequenciesReader = File.OpenText(frequenciesPath);
                using var navaidsReader = File.OpenText(navaidsPath);
                var dataset = new ATCX.Core.Airports.OurAirportsCsvImporter().Import(
                    airportsReader, runwaysReader, frequenciesReader, navaidsReader);

                if (dataset.Airports.Count == 0)
                    throw new InvalidDataException("所选机场 CSV 中没有可用的 CN/HK/MO/TW 机场坐标记录。");

                var airportPoints = dataset.ToAirspacePoints();
                var grid = new ATCX.Core.Acc.NationalAirspaceBuilder().Build(airportPoints);
                var directory = new ATCX.Core.Acc.AccSectorDirectory(grid.Sectors);

                var network = new ATCX.Core.Acc.NationalRouteNetworkBuilder().Build(airportPoints);
                var routePaths = new ATCX.Core.Acc.NationalRoutePathBuilder().Build(network);
                var routes = new ATCX.Core.Acc.SimulatedRouteDirectory(routePaths.Fixes, routePaths.Airways);
                return (dataset, grid, network, routePaths, directory, routes);
            });
            var (dataset, grid, network, routePaths, directory, routes) = result;
            ConfigureRadarSectors(directory);
            simulatedRouteDirectory = routes;
            radarWindow?.ConfigureRoutes(routes);
            radarWindow?.SetRoutePath(Array.Empty<ATCX.Core.Acc.GeoPoint>(), "训练航路已重新加载，请重新分配");
            RouteSelector.ItemsSource = routePaths.Airways;
            RouteSelector.DisplayMemberPath = nameof(ATCX.Core.Acc.SimulatedAirway.Ident);
            RouteSelector.SelectedIndex = routePaths.Airways.Count > 0 ? 0 : -1;

            Status.Text = $"导入完成：机场 {dataset.Airports.Count}、跑道 {dataset.Runways.Count}、频率 {dataset.Frequencies.Count}、导航设施 {dataset.Navaids.Count}；模拟扇区 {grid.Sectors.Count}、航路 {routePaths.Airways.Count}、中间航路点 {routePaths.IntermediateFixCount}、跨地区连接 {network.CrossRegionLinkCount}、孤立机场 {network.IsolatedAirportIdents.Count}。模拟频率、航路和扇区仅供训练。导入的频率未经核实，不用于调频。";
        }
        catch (Exception ex)
        {
            Status.Text = "全国机场数据导入失败：" + ex.Message;
        }
        finally { ((Button)sender).IsEnabled = true; }
    }

    private void ShowSelectedRoute(object sender, RoutedEventArgs e)
    {
        if (simulatedRouteDirectory is null || RouteSelector.SelectedItem is not ATCX.Core.Acc.SimulatedAirway airway)
        {
            Status.Text = "请先导入全国机场数据并选择一条模拟航路。";
            return;
        }

        var fixes = simulatedRouteDirectory.GetRouteFixes(airway.Ident);
        if (fixes.Count < 2)
        {
            Status.Text = $"模拟航路 {airway.Ident} 缺少有效航路点。";
            return;
        }

        if (radarWindow is null || !radarWindow.IsVisible)
            OpenRadar(this, new RoutedEventArgs());
        radarWindow?.ConfigureRoutes(simulatedRouteDirectory);
        radarWindow?.SetRoutePath(fixes.Select(x => x.Position),
            $"合成航路 {airway.Ident} · {fixes.Count} 点 · 非真实航路");
        var assigned = radarWindow?.AssignRouteToOwnAircraft(airway.Ident) == true;
        Status.Text = assigned
            ? $"已在 ACC 雷达显示并分配模拟航路 {airway.Ident}（{fixes.Count} 个航路点）；本机偏航监控已启用。"
            : $"已显示模拟航路 {airway.Ident}，但尚未完成本机航路分配。";
    }

    public void ConfigureRadarAirspace(ATCX.Core.Airports.NationalAirportDataset dataset, int gridCellDegrees = 5)
    {
        ArgumentNullException.ThrowIfNull(dataset);
        var result = new ATCX.Core.Acc.NationalAirspaceBuilder().Build(dataset.ToAirspacePoints(), gridCellDegrees);
        ConfigureRadarSectors(new ATCX.Core.Acc.AccSectorDirectory(result.Sectors));
        Status.Text = $"已加载 {result.Sectors.Count} 个模拟训练扇区；非真实管制边界。";
    }

    public void ConfigureRadarSectors(ATCX.Core.Acc.AccSectorDirectory sectors)
    {
        radarSectors = sectors ?? throw new ArgumentNullException(nameof(sectors));
        radarWindow?.ConfigureAutomation(radarSectors);
    }

    private void OpenRadar(object sender, RoutedEventArgs e)
    {
        if (radarWindow is null || !radarWindow.IsVisible)
        {
            radarWindow = new RadarWindow();
            if (radarSectors is not null) radarWindow.ConfigureAutomation(radarSectors);
            if (simulatedRouteDirectory is not null) radarWindow.ConfigureRoutes(simulatedRouteDirectory);
            radarWindow.Closed += (_, _) => radarWindow = null;
            radarWindow.Show();
        }
        else
        {
            radarWindow.Activate();
        }
    }

    private async void ConnectSimulator(object sender, RoutedEventArgs e)
    {
        if (simConnectClient?.IsConnected == true)
        {
            Status.Text = "SimConnect 已连接。";
            return;
        }
        if (simulatorSupervisor is { IsCompleted: false })
        {
            Status.Text = "SimConnect 正在连接或自动重连，请稍候。";
            return;
        }

        if (sender is Button button) button.IsEnabled = false;
        simulatorLifetime?.Dispose();
        simulatorLifetime = new CancellationTokenSource();
        try
        {
            simulatorSupervisor = RunSimulatorSupervisorAsync(simulatorLifetime.Token);
            await simulatorSupervisor;
        }
        catch (OperationCanceledException) { }
        finally
        {
            if (sender is Button connectButton) connectButton.IsEnabled = true;
        }
    }

    private async Task RunSimulatorSupervisorAsync(CancellationToken cancellationToken)
    {
        var retrySeconds = 5;
        void IncreaseRetryDelay() => retrySeconds = Math.Min(retrySeconds * 2, 60);
        while (!cancellationToken.IsCancellationRequested)
        {
            SimConnectNativeClient? client = null;
            try
            {
                await ReleaseSimulatorAsync();
                client = new SimConnectNativeClient("ATCX");
                simConnectClient = client;
                client.StatusChanged += (_, message) => Dispatcher.BeginInvoke(new Action(() =>
                {
                    if (!ReferenceEquals(simConnectClient, client)) return;
                    if (message == "Disconnected")
                    {
                        flightWindow?.Publish(null); ResetGroundScene();
                    }
                    Status.Text = message;
                    SimulatorBadge.Text = message.StartsWith("Connected;", StringComparison.Ordinal)
                        ? "●  SimConnect 已连接" : "●  " + message;
                }));
                client.TrafficUpdated += (_, traffic) => Dispatcher.BeginInvoke(new Action(() =>
                {
                    if (!ReferenceEquals(simConnectClient, client)) return;
                    var tracks = traffic.Select(item => ATCX.Core.Acc.SimConnectAccTrackAdapter.FromNearbyAircraft(
                        item.ObjectId, item.Callsign, item.LatitudeDegrees, item.LongitudeDegrees,
                        item.AltitudeFeet, item.GroundSpeedKnots, item.TrueHeadingDegrees,
                        item.ReceivedAtUtc, item.VerticalSpeedFpm)).ToArray();
                    radarWindow?.UpdateNearbyAircraft(tracks);
                    Status.Text = $"已接收模拟器附近飞机目标（来源待核实）：{tracks.Length} 架";
                }));
                client.SourceChanged += (_, _) => Dispatcher.BeginInvoke(new Action(() =>
                {
                    if (!ReferenceEquals(simConnectClient, client)) return;
                    flightWindow?.Publish(null); ResetGroundScene();
                    TelemetryText.Text = "飞机或数据源变更，请重新核对导航资料。";
                }));
                client.TelemetryUpdated += (_, telemetry) => Dispatcher.BeginInvoke(new Action(() =>
                {
                    if (!ReferenceEquals(simConnectClient, client)) return;
                    if (!client.IsConnected || telemetry.Generation != client.Generation ||
                        (DateTimeOffset.UtcNow - telemetry.ReceivedAtUtc).TotalSeconds is < 0 or > 5) return;
                    if (telemetry.OnGround is bool ground && telemetry.GroundSpeedKnots is double speed)
                    {
                        var sample = new ATCX.Core.Continuity.FlightSample(telemetry.ReceivedAtUtc, ground, telemetry.AltitudeFeet,
                            telemetry.VerticalSpeedFpm, speed)
                        {
                            Simulator = new(telemetry.Generation, telemetry.SelectedFamilyId,
                                telemetry.AircraftTitle, telemetry.LoadEventsAvailable)
                        };
                        flightWindow?.Publish(sample, telemetry.Gps, telemetry.FbwPhaseHint.HasValue);
                        if (telemetry.LatitudeDegrees is >= -90 and <= 90 &&
                            telemetry.LongitudeDegrees is >= -180 and <= 180 &&
                            telemetry.TrueHeadingDegrees is >= 0 and < 360 && sample.IsUsable(DateTimeOffset.UtcNow))
                        {
                            latestGroundSnapshot = new(new(telemetry.LatitudeDegrees, telemetry.LongitudeDegrees),
                                telemetry.TrueHeadingDegrees, speed, ground, telemetry.ReceivedAtUtc);
                            latestGroundSample = sample;
                            PaintGround();
                        }
                        else ResetGroundScene();
                    }
                    else ResetGroundScene();
                    TelemetryText.Text = $"位置 {telemetry.LatitudeDegrees:F4}, {telemetry.LongitudeDegrees:F4}  |  高度 {telemetry.AltitudeFeet:F0} ft\n空速 {telemetry.IndicatedAirspeedKnots:F0} kt  |  航向 {telemetry.TrueHeadingDegrees:F0}°  |  垂直速度 {telemetry.VerticalSpeedFpm:F0} fpm\nCOM1 {telemetry.Com1ActiveMhz:F3} / {telemetry.Com1StandbyMhz:F3} MHz  |  COM2 {telemetry.Com2ActiveMhz:F3} / {telemetry.Com2StandbyMhz:F3} MHz";
                    TelemetryText.Text += $"\n标题推断 {telemetry.DetectedFamily} · 适配配置 {telemetry.SelectedFamilyId ?? "通用"}";
                    TelemetryText.Text += telemetry.Gps is { } gps && gps.Fresh(DateTimeOffset.UtcNow)
                        ? $"\n模拟器 GPS 下一点 {gps.Next.Ident} · 共 {gps.WaypointCount} 点 · FMC 周期未知"
                        : "\nGPS 航点不可用 · FMC 周期未知，可人工报告";
                    if (telemetry.FbwPhaseHint is { } hint)
                        TelemetryText.Text += $"\nFBW FMGC · {hint}（仅供诊断）";
                    try
                    {
                        var track = ATCX.Core.Acc.SimConnectAccTrackAdapter.FromOwnAircraft(
                            telemetry.LatitudeDegrees, telemetry.LongitudeDegrees, telemetry.AltitudeFeet,
                            telemetry.IndicatedAirspeedKnots, telemetry.TrueHeadingDegrees, telemetry.ReceivedAtUtc,
                            verticalSpeedFpm: telemetry.VerticalSpeedFpm);
                        radarWindow?.UpdateOwnAircraft(track with { GroundSpeedKnots = telemetry.GroundSpeedKnots });
                    }
                    catch (ArgumentOutOfRangeException)
                    {
                        Status.Text = "收到无效飞机位置，暂不绘制雷达目标。";
                    }
                }));

                Status.Text = "正在启动 SimConnect 连接……请先启动 MSFS 2024 并载入飞机。";
                await client.StartAsync(cancellationToken);
                var connectedAt = DateTimeOffset.UtcNow;
                Status.Text = "SimConnect 已连接；监视连接状态中。";
                await client.Completion;
                if (!cancellationToken.IsCancellationRequested)
                {
                    if ((DateTimeOffset.UtcNow - connectedAt).TotalSeconds >= 30)
                        retrySeconds = 5;
                    else
                        IncreaseRetryDelay();
                    Status.Text = $"SimConnect 已断开，{retrySeconds} 秒后自动重连。";
                }
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                if (!cancellationToken.IsCancellationRequested)
                {
                    IncreaseRetryDelay();
                    Status.Text = $"SimConnect 连接中断：{ex.Message}；{retrySeconds} 秒后自动重连。";
                }
            }
            finally
            {
                if (client is not null)
                {
                    if (ReferenceEquals(simConnectClient, client))
                        await ReleaseSimulatorAsync();
                    else
                    {
                        try { await client.DisposeAsync(); }
                        catch (Exception ex) { System.Diagnostics.Debug.WriteLine(ex.GetType().Name); }
                    }
                }
            }

            if (!cancellationToken.IsCancellationRequested)
                await Task.Delay(TimeSpan.FromSeconds(retrySeconds), cancellationToken);
        }
    }

    private async Task ReleaseSimulatorAsync()
    {
        var client = simConnectClient;
        simConnectClient = null;
        if (client is null) return;
        TelemetryText.Text = "遥测已断开，请人工报告。";
        // Invalidate ownship even when an exceptional disconnect skips StatusChanged.
        flightWindow?.Publish(null); ResetGroundScene();
        radarWindow?.ResetSimulatorTracks();
        try { await client.DisposeAsync(); }
        catch (Exception ex) { System.Diagnostics.Debug.WriteLine(ex.GetType().Name); }
    }

    protected override async void OnClosed(EventArgs e)
    {
        simulatorLifetime?.Cancel();
        if (simulatorSupervisor is not null)
        {
            try { await simulatorSupervisor; }
            catch (OperationCanceledException) { }
        }
        await ReleaseSimulatorAsync();
        airportGroundMapWindow?.Close();
        airportGroundMapWindow = null;
        simulatorLifetime?.Dispose();
        simulatorLifetime = null;
        base.OnClosed(e);
    }

    private async void PreviewVoice(object sender, RoutedEventArgs e) => await RunPreviewAsync(false);
    private async void PreviewSeat(object sender, RoutedEventArgs e) => await RunPreviewAsync(true);
    private void StopPreview(object sender, RoutedEventArgs e) => previewCancellation?.Cancel();

    private async Task RunPreviewAsync(bool seatVoice)
    {
        if (previewCancellation is not null) { Status.Text = "请先停止当前试听。"; return; }
        var language = TargetLanguage.SelectedIndex == 0 ? SpeechLanguage.ChineseMandarin : SpeechLanguage.InternationalEnglish;
        string? id = seatVoice
            ? TargetSeat.SelectedItem is SeatRow row ? (language == SpeechLanguage.ChineseMandarin ? row.Chinese : row.English) : null
            : (VoiceResults.SelectedItem as VoiceOption)?.Id;
        if (string.IsNullOrWhiteSpace(id)) { Status.Text = "请先选择音色。"; return; }
        using var cancellation = new CancellationTokenSource(TimeSpan.FromSeconds(45));
        previewCancellation = cancellation;
        try
        {
            Status.Text = "正在合成及播放试听（可能产生 API 费用）…";
            await preview.PreviewAsync(id.Trim(), language, PreviewSpeed.Value, cancellation.Token);
            Status.Text = "试听完成。";
        }
        catch (OperationCanceledException) { Status.Text = "试听已取消或超时。"; }
        catch (Exception) { Status.Text = "试听失败，请检查 API Key、音色权限及网络连接。"; }
        finally { previewCancellation = null; }
    }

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
