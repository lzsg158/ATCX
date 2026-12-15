using ATCX.Speech.VoicePro;
using System.Collections.ObjectModel;
using System.IO;
using ATCX.Speech;
using ATCX.Speech.Asr;
using ATCX.Speech.Settings;
using ATCX.Speech.Audio;
using ATCX.Audio.Windows;
using System.Windows;
using System.Windows.Controls;
using ATCX.Core.Domain;
using ATCX.Core.Traffic;
using ATCX.Core.Vertical;
using ATCX.Speech.Doubao;
using ATCX.SimConnect.Windows;

namespace ATCX.Desktop;

public partial class MainWindow : Window
{
    private ProfileLoad? loadedProfile;
    private bool editingProfile;
    private int initialRetry = 5;
    private static UserProfileStore Profiles()
    {
        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        if (string.IsNullOrWhiteSpace(local)) throw new IOException("Local profile unavailable.");
        return new UserProfileStore(Path.Combine(local, "ATCX"));
    }
    private readonly List<SeatRow> rows = new();
    private readonly ObservableCollection<VoiceOption> voiceResults = new();
    private readonly List<VoiceOption> knownVoices =
    [
        new("甜美桃子", "zh_female_tianmeitaozi_uranus_bigtts", "中文", "女声"),
        new("大益", "zh_male_dayi_uranus_bigtts", "中文", "男声")
    ];

    private readonly DoubaoCredentialStore credentialStore = new();
    private DoubaoCredentialSettings doubaoCredentials = new();
    private bool credentialStoreLoadError;
    private LiveVoiceRecognitionService? activeAsrTest;
    private Task<List<SpeechRecognitionResult>>? asrTestTask;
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
        airportGroundMapWindow.BindLiveGround(PaintGround);
        PaintGround();
        airportGroundMapWindow.Show();
    }

    private void ResetGroundScene()
    {
        latestGroundSnapshot = null;
        latestGroundSample = null;
        airportGroundMapWindow?.ShowLiveTrack(null, null);
    }

    private IVerticalSimulationSource? verticalPlanning;

    // Trusted host composition only. Neither an imported plan nor a pilot action can
    // install planning evidence. A window must not swap authority during a flight.
    public void RegisterVerticalPlanningSource(IVerticalSimulationSource source)
    {
        Dispatcher.VerifyAccess();
        ArgumentNullException.ThrowIfNull(source);
        if (flightWindow is not null) throw new InvalidOperationException("Register planning before opening a flight.");
        verticalPlanning = source;
    }

    private void OpenFlight(object sender, RoutedEventArgs e)
    {
        if (flightWindow is not null) { flightWindow.Activate(); return; }
        flightWindow = new FlightWindow(rows, doubaoCredentials)
        {
            Owner = this, Traffic = Traffic,
            CurrentRouteGeneration = generation => simConnectClient is { IsConnected: true } active &&
                active.Generation == generation
        };
        flightWindow.RegisterVerticalEvidence(new SimulatorVerticalSource(
            generation => simConnectClient is { IsConnected: true } current && current.Generation == generation,
            flightWindow.ReadVerticalTraffic, verticalPlanning));
        flightWindow.Closed += (_, _) => flightWindow = null;
        // An explicit instructor station is the only source of simulation actions.
        // SimConnect, the pilot window, text, ASR and the AI cannot enable this mode.
        InstructorSimulationController? instructor = null;
        if (Environment.GetEnvironmentVariable("ATCX_SUPERVISED_TRAINING") == "1")
        {
            instructor = new InstructorSimulationController();
            flightWindow.RegisterSimulationController(instructor);
        }
        flightWindow.Show();
        if (instructor is not null)
        {
            var station = new InstructorStation(instructor, flightWindow.InstructorPulse) { Owner = flightWindow };
            station.Show();
        }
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
            radarWindow = new RadarWindow(trafficPicture);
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
        var retrySeconds = initialRetry;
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
                BindTraffic(client);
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
                        flightWindow?.PublishPositionedSample(sample, telemetry.LatitudeDegrees, telemetry.LongitudeDegrees,
                            telemetry.Gps, telemetry.FbwPhaseHint.HasValue, telemetry.IndicatedAirspeedKnots);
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
                    else
                    {
                        flightWindow?.Publish(null);
                        flightWindow?.SuspendCityTrack();
                        ResetGroundScene();
                    }
                    TelemetryText.Text = $"位置 {telemetry.LatitudeDegrees:F4}, {telemetry.LongitudeDegrees:F4}  |  高度 {telemetry.AltitudeFeet:F0} ft\n空速 {telemetry.IndicatedAirspeedKnots:F0} kt  |  航向 {telemetry.TrueHeadingDegrees:F0}°  |  垂直速度 {telemetry.VerticalSpeedFpm:F0} fpm\nCOM1 {telemetry.Com1ActiveMhz:F3} / {telemetry.Com1StandbyMhz:F3} MHz  |  COM2 {telemetry.Com2ActiveMhz:F3} / {telemetry.Com2StandbyMhz:F3} MHz";
                    TelemetryText.Text += $"\n标题推断 {telemetry.DetectedFamily} · 适配配置 {telemetry.SelectedFamilyId ?? "通用"}";
                    TelemetryText.Text += telemetry.Gps is { } gps && gps.Fresh(DateTimeOffset.UtcNow)
                        ? $"\n模拟器 GPS 下一点 {gps.Next.Ident} · 共 {gps.WaypointCount} 点 · FMC 周期未知"
                        : "\nGPS 航点不可用 · FMC 周期未知，可人工报告";
                    if (telemetry.FbwPhaseHint is { } hint)
                        TelemetryText.Text += $"\nFBW FMGC · {hint}（仅供诊断）";
                }));

                Status.Text = "正在启动 SimConnect 连接……请先启动 MSFS 2024 并载入飞机。";
                await client.StartAsync(cancellationToken);
                var connectedAt = DateTimeOffset.UtcNow;
                Status.Text = "SimConnect 已连接；监视连接状态中。";
                await client.Completion;
                if (!cancellationToken.IsCancellationRequested)
                {
                    if ((DateTimeOffset.UtcNow - connectedAt).TotalSeconds >= 30)
                        retrySeconds = initialRetry;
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
        flightWindow?.Publish(null);
        ResetGroundScene();
        DisconnectTraffic();
        try { await client.DisposeAsync(); }
        catch (Exception ex) { System.Diagnostics.Debug.WriteLine(ex.GetType().Name); }
    }

    protected override async void OnClosed(EventArgs e)
    {
        roomLifetime.Cancel();
        simulatorLifetime?.Cancel();
        if (simulatorSupervisor is not null)
        {
            try { await simulatorSupervisor; }
            catch (OperationCanceledException) { }
        }
        if (activeAsrTest is not null)
        {
            try { await activeAsrTest.StopAsync(); }
            catch (Exception) { }
        }
        if (asrTestTask is not null)
        {
            try { await asrTestTask.WaitAsync(TimeSpan.FromSeconds(8)); }
            catch (Exception) { }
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
            var preview = new VoicePreviewService(new DoubaoTtsProvider(CreateTtsOptions()), new WindowsAudioOutput());
            await preview.PreviewAsync(id.Trim(), language, PreviewSpeed.Value, cancellation.Token);
            Status.Text = "试听完成。";
        }
        catch (OperationCanceledException) { Status.Text = "试听已取消或超时。"; }
        catch (Exception) { Status.Text = "试听失败，请检查 API Key、音色权限及网络连接。"; }
        finally { previewCancellation = null; }
    }

    public MainWindow()
    {
        trafficPicture = new TrafficPicture(out trafficRegistry);
        Traffic = new TrafficView(trafficPicture);
        InitializeComponent();
        try { doubaoCredentials = credentialStore.Load(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or System.Security.Cryptography.CryptographicException)
        {
            credentialStoreLoadError = true;
            DoubaoCredentialStatus.Text = "本机密钥文件无法解密或读取。可重新输入密钥并保存，原文件不会被自动覆盖。";
        }
        TtsResourceId.Text = ResolveTtsResourceId();
        RefreshDoubaoCredentialStatus();
        VoiceResults.ItemsSource = voiceResults;
        StartRunLog();
        StartMultiplayer();
    }

    private string ResolveTtsApiKey(string? entered = null) => FirstNonBlank(
        entered, doubaoCredentials.TtsApiKey,
        Environment.GetEnvironmentVariable(DoubaoTtsOptions.ApiKeyEnvironmentVariable));

    private string ResolveAsrApiKey(string? entered = null) => FirstNonBlank(
        entered, doubaoCredentials.AsrApiKey,
        Environment.GetEnvironmentVariable(DoubaoAsrOptions.ApiKeyEnvironmentVariable));

    private string ResolveTtsResourceId(string? entered = null) => FirstNonBlank(
        entered, doubaoCredentials.TtsResourceId,
        Environment.GetEnvironmentVariable(DoubaoTtsOptions.ResourceIdEnvironmentVariable), "seed-tts-2.0");

    private static string FirstNonBlank(params string?[] values) =>
        values.FirstOrDefault(value => !string.IsNullOrWhiteSpace(value))?.Trim() ?? string.Empty;

    private DoubaoTtsOptions CreateTtsOptions()
    {
        var environment = DoubaoTtsOptions.FromEnvironment();
        return new DoubaoTtsOptions
        {
            ApiKey = ResolveTtsApiKey(TtsApiKey.Password),
            ResourceId = ResolveTtsResourceId(TtsResourceId.Text),
            Model = environment.Model,
            OutputFormat = environment.OutputFormat,
            SampleRate = environment.SampleRate
        };
    }

    private void RefreshDoubaoCredentialStatus()
    {
        if (credentialStoreLoadError)
        {
            DoubaoCredentialStatus.Text = "本机加密密钥读取失败；重新输入并保存可覆盖损坏文件。";
            return;
        }
        TtsCredentialStatus.Text = !string.IsNullOrWhiteSpace(doubaoCredentials.TtsApiKey)
            ? "已使用 Windows DPAPI 加密保存"
            : !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(DoubaoTtsOptions.ApiKeyEnvironmentVariable))
                ? "未保存到本机；检测到环境变量备用凭据"
                : "未配置 TTS API Key";
        AsrCredentialStatus.Text = !string.IsNullOrWhiteSpace(doubaoCredentials.AsrApiKey)
            ? "已使用 Windows DPAPI 加密保存"
            : !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(DoubaoAsrOptions.ApiKeyEnvironmentVariable))
                ? "未保存到本机；检测到环境变量备用凭据"
                : "未配置 ASR API Key";
        DoubaoCredentialStatus.Text = "密钥不会回显；输入新密钥后保存。留空会保留已保存的密钥。";
    }

    private void SaveDoubaoCredentials(object sender, RoutedEventArgs e)
    {
        if (flightWindow is not null || activeAsrTest is not null || previewCancellation is not null)
        {
            Status.Text = "请先关闭训练窗口并停止语音测试，再修改豆包凭据。";
            return;
        }
        try
        {
            var next = new DoubaoCredentialSettings(
                FirstNonBlank(TtsApiKey.Password, doubaoCredentials.TtsApiKey),
                FirstNonBlank(AsrApiKey.Password, doubaoCredentials.AsrApiKey),
                ResolveTtsResourceId(TtsResourceId.Text));
            credentialStore.Save(next);
            doubaoCredentials = next;
            credentialStoreLoadError = false;
            TtsApiKey.Clear();
            AsrApiKey.Clear();
            TtsResourceId.Text = ResolveTtsResourceId();
            RefreshDoubaoCredentialStatus();
            Status.Text = "豆包凭据已使用 Windows DPAPI 加密保存；请分别测试 TTS 和 ASR。";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or ArgumentException or System.Security.Cryptography.CryptographicException)
        {
            Status.Text = "豆包凭据保存失败；请检查本机权限和 Windows 用户配置。未记录密钥内容。";
        }
    }

    private void ClearDoubaoCredentials(object sender, RoutedEventArgs e)
    {
        if (flightWindow is not null || activeAsrTest is not null || previewCancellation is not null)
        {
            Status.Text = "请先关闭训练窗口并停止语音测试，再清除豆包凭据。";
            return;
        }
        try
        {
            credentialStore.Clear();
            doubaoCredentials = new DoubaoCredentialSettings();
            credentialStoreLoadError = false;
            TtsApiKey.Clear();
            AsrApiKey.Clear();
            TtsResourceId.Text = ResolveTtsResourceId();
            RefreshDoubaoCredentialStatus();
            Status.Text = "已清除本机 DPAPI 密钥；如仍设置环境变量，程序会继续使用环境变量备用凭据。";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Status.Text = "无法清除本机密钥文件，请检查文件权限。";
        }
    }

    private async void TestTtsConnection(object sender, RoutedEventArgs e)
    {
        if (flightWindow is not null || activeAsrTest is not null)
        {
            Status.Text = "请先关闭训练窗口并停止 ASR 测试，再测试 TTS。";
            return;
        }
        if (string.IsNullOrWhiteSpace(ResolveTtsApiKey(TtsApiKey.Password)))
        {
            Status.Text = "请先输入或保存 TTS API Key。";
            return;
        }
        // Prefer the explicitly selected library voice for an API connectivity test;
        // fall back to the configured seat voice when the library has no selection.
        if (VoiceResults.SelectedItem is VoiceOption)
            await RunPreviewAsync(false);
        else if (TargetSeat.SelectedItem is SeatRow)
            await RunPreviewAsync(true);
        else
            Status.Text = "请先从音色库选择一个音色，或先为当前席位配置音色 ID。";
    }

    private async void TestAsrConnection(object sender, RoutedEventArgs e)
    {
        if (activeAsrTest is not null)
        {
            Status.Text = "ASR 测试正在运行；请先停止当前测试。";
            return;
        }
        if (flightWindow is not null || previewCancellation is not null)
        {
            Status.Text = "请先关闭训练窗口并停止 TTS 试听，再测试 ASR 麦克风。";
            return;
        }
        var apiKey = ResolveAsrApiKey(AsrApiKey.Password);
        if (string.IsNullOrWhiteSpace(apiKey))
        {
            Status.Text = "请先输入或保存 ASR API Key。";
            return;
        }

        var session = new ContinuousSpeechSession(new DoubaoRealtimeAsrProvider(new DoubaoAsrOptions { ApiKey = apiKey }));
        var service = new LiveVoiceRecognitionService(new WindowsMicrophoneCapture(), session);
        activeAsrTest = service;
        TestAsrButton.IsEnabled = false;
        StopAsrButton.IsEnabled = true;
        try
        {
            var languageHint = TargetLanguage.SelectedIndex == 0 ? "zh-CN" : "en-US";
            DoubaoCredentialStatus.Text = $"ASR 正在连接。请在 15 秒内说一句{(languageHint == "zh-CN" ? "普通话" : "航空英语")}；麦克风音频会发送到豆包，不会保存录音。";
            var task = CollectAsrTestAsync(service, languageHint);
            asrTestTask = task;
            var completed = await Task.WhenAny(task, Task.Delay(TimeSpan.FromSeconds(15)));
            if (!ReferenceEquals(completed, task))
                await service.StopAsync();
            var results = await task.WaitAsync(TimeSpan.FromSeconds(8));
            var final = results.LastOrDefault(result => result.IsFinal);
            if (final is null)
                DoubaoCredentialStatus.Text = "ASR 会话已结束，但没有收到最终识别文本。请检查麦克风权限、输入设备、账户服务权限后重试。";
            else
            {
                var transcript = string.Concat(final.Text.Where(ch => !char.IsControl(ch)).Take(160));
                DoubaoCredentialStatus.Text = "ASR 连接与识别成功（仅本窗口显示，不写入日志）： " + transcript;
            }
        }
        catch (Exception ex)
        {
            DoubaoCredentialStatus.Text = $"ASR 测试未通过（{ex.GetType().Name}）。请检查 API Key、服务权限、网络和麦克风；未记录凭据或音频。";
        }
        finally
        {
            activeAsrTest = null;
            asrTestTask = null;
            TestAsrButton.IsEnabled = true;
            StopAsrButton.IsEnabled = false;
            await session.DisposeAsync();
        }
    }

    private static async Task<List<SpeechRecognitionResult>> CollectAsrTestAsync(
        LiveVoiceRecognitionService service, string languageHint)
    {
        var results = new List<SpeechRecognitionResult>();
        await foreach (var result in service.RecognizeMicrophoneAsync(
            new AudioCaptureOptions(), new AsrRequestOptions(languageHint, Guid.NewGuid().ToString("N"))))
        {
            if (result.IsFinal) results.Add(result);
        }
        return results;
    }

    private async void StopAsrConnection(object sender, RoutedEventArgs e)
    {
        if (activeAsrTest is null) return;
        try
        {
            await activeAsrTest.StopAsync();
            DoubaoCredentialStatus.Text = "正在结束麦克风输入并等待 ASR 最终结果……";
        }
        catch (Exception ex)
        {
            DoubaoCredentialStatus.Text = $"停止 ASR 测试失败（{ex.GetType().Name}）。";
        }
    }

    private void SetProfileBusy(bool value)
    {
        editingProfile = value;
        ProfilePicker.IsEnabled = !value;
        LoadProfile.IsEnabled = !value;
        SaveProfile.IsEnabled = !value && loadedProfile?.CanSave == true;
        SettingsArea.IsEnabled = !value;
    }

    private async void LoadSettings(object sender, RoutedEventArgs e)
    {
        if (editingProfile) return;
        if (flightWindow is not null || previewCancellation is not null)
        { Status.Text = "请先关闭训练窗口并停止试听，再读取另一套设置。"; return; }
        SetProfileBusy(true);
        try
        {
            var loaded = await Profiles().LoadAsync(ProfilePicker.SelectedIndex + 1);
            if (flightWindow is not null) { Status.Text = "训练窗口已打开，未切换配置。"; return; }
            loadedProfile = loaded;
            var profile = loaded.Profile;
            rows.Clear();
            foreach (var position in Enum.GetValues<ControllerPosition>())
            {
                var saved = profile.Seats.FirstOrDefault(s => s.Position == position);
                rows.Add(new SeatRow { Position = position, Chinese = saved?.ChineseVoiceId, English = saved?.EnglishVoiceId });
            }
            Seats.ItemsSource = rows;
            Seats.Items.Refresh();
            TargetSeat.ItemsSource = rows;
            TargetSeat.Items.Refresh();
            TargetSeat.SelectedIndex = 0;
            TargetLanguage.SelectedIndex = profile.PreviewLanguage == SpeechLanguage.ChineseMandarin ? 0 : 1;
            PreviewSpeed.Value = profile.PreviewSpeed;
            RetrySeconds.Value = initialRetry = profile.RetrySeconds;
            RefreshVoiceResults();
            ActiveProfile.Text = $"使用中：{profile.Slot}";
            Status.Text = loaded.Source switch
            {
                ProfileSource.Legacy => "已载入旧音色，保存后写入新配置，保留原文件。",
                ProfileSource.New => "新配置，音色尚未分配。首次保存后生效。",
                ProfileSource.Backup => "主配置异常，已读取备份。保存可恢复，原备份保留。",
                ProfileSource.Unsupported => "不支持的配置版本，保留原文件，临时使用默认值。",
                ProfileSource.Damaged => "配置或备份无效，保留原文件。请使用其他配置。",
                _ => "已读取本机设置；音色 ID 不是 API 密钥。"
            };
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        { Status.Text = "无法读取配置，请检查本机权限和可用空间。"; }
        finally { SetProfileBusy(false); }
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
        if (editingProfile || loadedProfile is not { CanSave: true } loaded ||
            rows.Count != 6 || ProfilePicker.SelectedIndex + 1 != loaded.Profile.Slot)
        { Status.Text = "请先读取目标配置。读取将替换未经保存的修改。"; return; }
        SetProfileBusy(true);
        try
        {
            var settings = new ControllerVoiceAssignments();
            foreach (var row in rows)
                settings.SetSelection(new(row.Position, Clean(row.Chinese), Clean(row.English)));
            var snapshot = loaded.Profile with
            {
                Seats = settings.Selections.ToArray(), PreviewSpeed = PreviewSpeed.Value,
                PreviewLanguage = TargetLanguage.SelectedIndex == 0
                    ? SpeechLanguage.ChineseMandarin : SpeechLanguage.InternationalEnglish,
                RetrySeconds = (int)RetrySeconds.Value
            };
            loadedProfile = await Profiles().SaveAsync(loaded, snapshot);
            initialRetry = snapshot.RetrySeconds;
            Status.Text = $"本机配置 {snapshot.Slot} 已保存。模拟器重连参数在下次连接时使用。";
        }
        catch (InvalidDataException) { Status.Text = "配置无效，请核对音色 ID 和运行参数，勿输入密钥。"; }
        catch (InvalidOperationException) { Status.Text = "配置已变化，请先重新读取。"; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        { Status.Text = "未保存配置，请检查文件占用、权限和可用空间。"; }
        finally { SetProfileBusy(false); }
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
