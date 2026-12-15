using ATCX.Core.Plans;
using ATCX.Speech.Doubao;
using ATCX.Speech.VoicePro;
using ATCX.Speech.Audio;
using ATCX.Audio.Windows;
using System.Windows.Controls.Primitives;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using ATCX.Core.Continuity;
using ATCX.Core.Vertical;
using ATCX.Core.Engine;
using AtcLanguage = ATCX.Core.Domain.Language;

namespace ATCX.Desktop;

public partial class FlightWindow : Window
{
    public ATCX.Core.Traffic.ITrafficPicture? Traffic { get; init; }

    private void ShowTraffic() => TrafficStatus.Text =
        session?.ObserveTraffic(DateTimeOffset.UtcNow)?.Describe(Selected) ?? "";
    private readonly DispatcherTimer clock = new() { Interval = TimeSpan.FromSeconds(1) };
    private readonly IReadOnlyList<SeatRow> seats;
    private readonly DoubaoCredentialSettings doubaoCredentials;
    private readonly AltitudeAuditStore? injectedAltitudeAuditStore;
    private readonly bool allowAltitudeAuditRestorePrompt;
    private NavigationEvidence plan = new();
    private FlightContinuityEngine? session;
    // A single gate per host. Without a trusted provider, no runway evidence is published.
    private static readonly RunwaySafetyGate runwayGate = new();
    private ISimulationController? controller;
    private ISimulationRunwayProvider? runwayProvider;
    private SimulationControllerDriver? driver;
    private FlightInputs standbyInputs = new();
    private long observedRevision;
    private IVerticalSimulationSource? verticalEvidenceSource;
    private byte[]? lastAltitudeAudit;
    private FlightSample? latest;
    private FlightSample? latestAircraftAdapter;
    private readonly List<IAircraftTelemetryAdapter> aircraftAdapters = new();
    private AircraftAdapterCoordinator? adapterCoordinator;
    private int planRevision;
    private AtcLanguage Selected => Locale.SelectedIndex == 0 ? AtcLanguage.ChineseMandarin : AtcLanguage.InternationalEnglish;

    private static string FirstNonBlank(params string?[] values) =>
        values.FirstOrDefault(value => !string.IsNullOrWhiteSpace(value))?.Trim() ?? string.Empty;

    public FlightWindow(IReadOnlyList<SeatRow> rows)
        : this(rows, new DoubaoCredentialSettings(), null, allowAltitudeAuditRestorePrompt: true) { }

    public FlightWindow(IReadOnlyList<SeatRow> rows, DoubaoCredentialSettings credentials)
        : this(rows, credentials, null, allowAltitudeAuditRestorePrompt: true) { }

    public FlightWindow(IReadOnlyList<SeatRow> rows, DoubaoCredentialSettings credentials,
        AltitudeAuditStore? auditStore, bool allowAltitudeAuditRestorePrompt = true)
    {
        seats = rows;
        doubaoCredentials = credentials ?? new DoubaoCredentialSettings();
        injectedAltitudeAuditStore = auditStore;
        this.allowAltitudeAuditRestorePrompt = allowAltitudeAuditRestorePrompt;
        var environment = DoubaoTtsOptions.FromEnvironment();
        var ttsOptions = new DoubaoTtsOptions
        {
            ApiKey = FirstNonBlank(doubaoCredentials.TtsApiKey, environment.ApiKey),
            ResourceId = FirstNonBlank(doubaoCredentials.TtsResourceId, environment.ResourceId),
            Model = environment.Model,
            OutputFormat = environment.OutputFormat,
            SampleRate = environment.SampleRate
        };
        voice = new FlightVoice(new DoubaoTtsProvider(ttsOptions), new WindowsAudioOutput(new RadioEffectSettings()));
        InitializeComponent();
        Pilot.ItemsSource = FlightDialogue.Vocabulary(Selected);
        clock.Tick += (_, _) => Pulse();
        Pilot.AddHandler(TextBoxBase.TextChangedEvent, new TextChangedEventHandler(OnPilotTextChanged));
    }

    /// <summary>Attach a trusted, nonblocking training adapter before Start/Resume.
    /// Without one, the same clock and pilot reports continue in advisory mode.</summary>
    public void RegisterSimulationController(ISimulationController source)
    {
        ArgumentNullException.ThrowIfNull(source);
        if (session is not null) throw new InvalidOperationException("Register the controller before starting a flight.");
        controller = source;
    }

    /// <summary>Optional independent simulator identity and exit source.
    /// A new window must register the same trusted source before starting.</summary>
    public void RegisterRunwayRecovery(ISimulationRunwayProvider provider)
    {
        ArgumentNullException.ThrowIfNull(provider);
        if (session is not null) throw new InvalidOperationException("Register the runway provider before starting a flight.");
        runwayProvider = provider;
    }

    /// <summary>Optional verified simulation telemetry and route-data adapter.
    /// This provider cannot issue controller instructions.</summary>
    public void RegisterVerticalEvidence(IVerticalSimulationSource source)
    {
        ArgumentNullException.ThrowIfNull(source);
        if (session is not null) throw new InvalidOperationException("Register the vertical evidence source before starting.");
        verticalEvidenceSource = source;
    }

    public void Publish(FlightSample? sample) => Publish(sample, null, false);

    internal ATCX.Core.Traffic.SeatTraffic? ReadVerticalTraffic(DateTimeOffset now) => session?.ObserveTraffic(now);

    internal void Publish(FlightSample? sample, SimulatorNavigation? gps, bool phaseHint,
        double? indicatedSpeedKnots = null, ATCX.Core.Acc.GeoPoint? position = null)
    {
        var now = DateTimeOffset.UtcNow;
        var inputs = session?.Inputs ?? standbyInputs;
        if (sample is null) driver?.Recorder.TrafficUnavailable(now);
        inputs.Publish(FlightSource.Simulator, sample, now);
        SyncSimulator(inputs, now);
        if (verticalEvidenceSource is SimulatorVerticalSource live)
            live.Publish(inputs.Observe(now), sample, indicatedSpeedKnots);
        routePosition = sample is not null && ReferenceEquals(sample, latest) && gps is not null && position is not null
            ? new(sample, gps, position) : null;
        if (routePosition is null && reviewedRoute is not null) WithdrawRoute();
        if (sample is null || !ReferenceEquals(sample, latest)) return;
        var source = sample.Simulator;
        if (source?.CanCorrelate != true) return;
        familySelected = source.Family != null;
        latestGps = gps?.Fresh(now) == true ? gps : null;
        latestPhaseHint = phaseHint && source.Family == "FBW_A32NX";
    }

    private void SyncSimulator(FlightInputs inputs, DateTimeOffset now)
    {
        var (revision, sample) = inputs.SimulatorState(now);
        var changed = observedRevision != revision;
        if (changed)
        {
            observedRevision = revision;
            SuspendCityTrack();
            reviewNotBefore = sample?.At ?? now;
            comparisonRequest++;
            comparison = null;
            comparedPlan = null;
            ModelCycle.Clear();
            latestGps = null;
            familySelected = latestPhaseHint = false;
        }
        if (changed || !ReferenceEquals(sample, latest))
        {
            var source = sample?.Simulator;
            adapterCoordinator?.ObserveModel(source?.CanCorrelate == true ? source.Family : null,
                source?.Title, sample?.At ?? now, revision);
        }
        latest = sample;
    }

    /// <summary>
    /// Integration seam for a future aircraft-specific FMS/telemetry adapter.
    /// The adapter must publish normalized SI-independent ATCX flight units; it never grants clearances.
    /// </summary>
    public void PublishAircraftAdapter(FlightSample? sample)
    {
        latestAircraftAdapter = sample;
        session?.Inputs.Publish(FlightSource.AircraftAdapter, sample, DateTimeOffset.UtcNow);
    }

    /// <summary>Register a read-only aircraft/FMS adapter before starting a training flight.</summary>
    public void RegisterAircraftAdapter(IAircraftTelemetryAdapter adapter)
    {
        ArgumentNullException.ThrowIfNull(adapter);
        if (session is not null) throw new InvalidOperationException("Register aircraft adapters before starting the flight.");
        if (aircraftAdapters.Any(x => string.Equals(x.Id, adapter.Id, StringComparison.OrdinalIgnoreCase)))
            throw new ArgumentException("Aircraft adapter ID is already registered.", nameof(adapter));
        aircraftAdapters.Add(adapter);
    }

    private async void StartFlight(object sender, RoutedEventArgs e)
    {
        if (session is not null) return;
        var flight = new FlightIdentity(OriginCode.Text.Trim().ToUpperInvariant(), DestinationCode.Text.Trim().ToUpperInvariant(),
            Callsign.Text.Trim().ToUpperInvariant(), Aircraft.Text.Trim());
        if (!Regex.IsMatch(flight.Origin, "^[A-Z]{4}$") || !Regex.IsMatch(flight.Destination, "^[A-Z]{4}$") ||
            !Regex.IsMatch(flight.Callsign, "^[A-Z0-9]{2,10}$") || flight.Aircraft.Length == 0)
        { Feedback.Text = "请核对两场四字码、呼号和机型。"; return; }

        TrainingLevels? targets = null;
        if (Cruise.Text.Length + Lower.Text.Length != 0)
        {
            if (!int.TryParse(Cruise.Text, out var high) || !int.TryParse(Lower.Text, out var low)
                || !new TrainingLevels(high, low).Valid)
            { Feedback.Text = "训练目标需满足 0 < 下降目标 < 巡航目标 ≤ 60000 ft，或同时留空。"; return; }
            targets = new(high, low);
        }
        var next = new FlightContinuityEngine(flight) { Levels = targets };
        var now = DateTimeOffset.UtcNow;
        SyncSimulator(standbyInputs, now);
        next.Inputs.Publish(FlightSource.Simulator, latest, now);
        if (aircraftAdapters.Count == 0)
            next.Inputs.Publish(FlightSource.AircraftAdapter, latestAircraftAdapter, now);
        if (sender == ResumeButton && !next.TryResume(checkpoint, now, confirmed: true))
        { Feedback.Text = "无法恢复，请核对航班身份、时间与地空状态。"; return; }
        session = next;
        session.Traffic = Traffic;
        observedRevision = next.Inputs.SimulatorState(now).Revision;
        checkpoint = null;
        ResumeButton.IsEnabled = false;
        StartVoice(now, sender == ResumeButton);
        lastAltitudeAudit = null;
        var bindingFailed = runwayProvider is not null && !driver!.BindRunwayRecovery(runwayProvider, now);
        if (aircraftAdapters.Count > 0)
        {
            try
            {
                adapterCoordinator = new AircraftAdapterCoordinator(session.Inputs, aircraftAdapters);
                if (latest?.Simulator is { CanCorrelate: true } source)
                    adapterCoordinator.ObserveModel(source.Family, source.Title, latest.At, observedRevision);
                await adapterCoordinator.StartAsync();
            }
            catch (Exception ex)
            {
                adapterCoordinator = null;
                Feedback.Text = $"机模适配器未启动，继续使用 SimConnect/机组报告：{ex.GetType().Name}";
            }
        }
        IdentityPanel.IsEnabled = Targets.IsEnabled = StartButton.IsEnabled = false;
        Feedback.Text = Pilot.Text = "";
        Transcript.Text = $"TRAINING  ·  {flight.Callsign}  /  {flight.Aircraft}  ·  {flight.Origin} → {flight.Destination}\n";
        if (bindingFailed) Write("ATCX", Selected == AtcLanguage.ChineseMandarin
            ? "未核验模拟场景和飞机身份，无法恢复遗留跑道占用。"
            : "Scenario and aircraft identity unverified. Prior runway occupancy cannot be recovered.");
        if (sender == ResumeButton) Write("ATCX", "已按确认恢复训练阶段，重新核对导航及遥测。");
        ConfigureAltitudeAuditPersistence(now, sender == ResumeButton);
        clock.Start();
        Pulse();
    }

    private async void EndFlight(object? sender, RoutedEventArgs? e) =>
        await StopFlightAsync();

    private async Task StopFlightAsync()
    {
        clock.Stop();
        ResetCityTrack();
        routePosition = null;
        WithdrawRoute();
        StopVoice();
        var now = DateTimeOffset.UtcNow;
        // Ending a session withdraws authority; unconfirmed runway motion remains protected.
        driver?.Close(now);
        if (driver is not null) endedRecorder = driver.Recorder;
        if (driver is { } closing && closing.Automation.Clearances.AltitudeAudit.Count > 0)
        {
            try { lastAltitudeAudit = closing.Automation.Clearances.ExportAltitudeAudit(now); }
            catch (InvalidOperationException) { lastAltitudeAudit = null; }
        }
        var pending = driver?.Automation.Clearances.RunwayRecoveryPending == true;
        if (session is { Phase: not FlightPhase.Parked })
        {
            try { checkpoint = session.Capture(now); }
            catch (ArgumentOutOfRangeException) { checkpoint = null; }
        }
        comparisonRequest++;
        comparison = null;
        comparedPlan = null;
        ReviewStatus.Text = "无有效机载快照";
        var coordinator = adapterCoordinator;
        adapterCoordinator = null;
        session = null;
        ShowTraffic();
        standbyInputs = new();
        observedRevision = 0;
        latest = null;
        latestGps = null;
        familySelected = latestPhaseHint = false;
        ModelCycle.Clear();
        driver = null;
        VerticalStatus.Text = "垂直监控待机 / Vertical advisory standby";
        if (coordinator is not null)
        {
            try { await coordinator.DisposeAsync(); }
            catch (Exception ex) { System.Diagnostics.Debug.WriteLine(ex.GetType().Name); }
        }
        IdentityPanel.IsEnabled = Targets.IsEnabled = StartButton.IsEnabled = true;
        ResumeButton.IsEnabled = checkpoint is not null;
        Summary.Text = pending
            ? "会话已结束，未核验的遗留跑道仍锁定  /  SESSION ENDED: UNVERIFIED RUNWAY HOLD REMAINS"
            : "会话已结束  /  SESSION ENDED";
    }

    /// <summary>Explicit host-controlled restore, from the trusted archive for
    /// this simulator scenario only; not a UI/pilot file import. Restores history and
    /// replay floor, not a controller's active authority.</summary>
    public bool TryRestoreTrustedAltitudeAudit(ReadOnlySpan<byte> archive, bool confirmed) =>
        controller is not null && driver is not null &&
        driver.Automation.Clearances.TryRestoreAltitudeAudit(archive, DateTimeOffset.UtcNow, confirmed);

    private async void SaveAltitudeAudit(object sender, RoutedEventArgs e)
    {
        var cn = Selected == AtcLanguage.ChineseMandarin;
        if (driver?.Automation.Clearances.AltitudeAudit.Count is not (> 0) && lastAltitudeAudit is null)
        {
            Feedback.Text = cn ? "没有可保存的高度审计。" : "No altitude audit to save.";
            return;
        }
        var dialog = new Microsoft.Win32.SaveFileDialog
        {
            FileName = "ATCX-Altitude-Audit.json", Filter = "JSON (*.json)|*.json",
            AddExtension = true, OverwritePrompt = true
        };
        if (dialog.ShowDialog(this) != true) return;
        try
        {
            var bytes = driver?.Automation.Clearances.ExportAltitudeAudit(DateTimeOffset.UtcNow) ?? lastAltitudeAudit;
            if (bytes is null) return;
            await System.IO.File.WriteAllBytesAsync(dialog.FileName, bytes);
            Feedback.Text = cn ? "已保存历史审计，不含可恢复的有效许可。" :
                "Historical audit saved; no active clearance can be restored.";
        }
        catch (Exception ex) when (ex is System.IO.IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            Feedback.Text = cn ? "无法保存高度审计，请核对时间及文件位置。" :
                "Could not save the altitude audit. Check the clock and file location.";
        }
    }

    private void SwitchLanguage(object sender, SelectionChangedEventArgs e)
    {
        if (Pilot is null) return;
        ChangeVoiceLanguage();
        Pilot.Text = "";
        Pilot.ItemsSource = FlightDialogue.Vocabulary(Selected);
        Pulse();
    }

    private void ClearPlan(object sender, RoutedEventArgs e)
    {
        planRevision++;
        activeDraft = null;
        appliedRevision++;
        plan = new();
        PlanCycle.Text = "";
        PlanInfo.Text = "未加载计划，通用遥测及机组报告仍可用。";
        Pulse();
    }

    private async void LoadPlan(object sender, RoutedEventArgs e)
    {
        var dialog = new Microsoft.Win32.OpenFileDialog { Filter = "SimBrief 航班计划（JSON/XML）|*.json;*.xml|JSON 文件|*.json|XML 文件|*.xml" };
        if (dialog.ShowDialog(this) != true) return;
        var revision = ++planRevision;
        ImportPlan.IsEnabled = false;
        try
        {
            var path = dialog.FileName;
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            var token = timeout.Token;
            var draft = await Task.Run(() => PlanDraft.LoadAsync(path, token), token).WaitAsync(token);
            if (revision != planRevision) return;
            if (!draft.HasEndpoints || draft.Plan.Navigation.MissingFix ||
                draft.Route.Length is 0 or > 8192) throw new System.IO.InvalidDataException();
            activeDraft = draft;
            appliedRevision++;
            var loaded = draft.Plan;
            plan = loaded.Navigation;
            PlanCycle.Text = plan.PlanCycle ?? "";
            PlanInfo.Text = $"{loaded.Format}  ·  {plan.Origin ?? "?"} → {plan.Destination ?? "?"}  ·  航路点 {loaded.FixIdents.Count} 个  ·  仅供训练，可在航路管理中编辑。";
        }
        catch (Exception)
        {
            if (revision != planRevision) return;
            PlanInfo.Text = "计划无效、读取失败、超时或大于 8 MiB，保留原状态，继续通信。";
        }
        finally { ImportPlan.IsEnabled = true; }
        Pulse();
    }

    internal void InstructorPulse() => Pulse();

    private void Pulse()
    {
        if (session is null || driver is null) return;
        session.Navigation = CurrentPlan();
        var now = DateTimeOffset.UtcNow;
        driver.Automation.Clearances.RetryAltitudeAuditPersistence(now);
        var call = driver.Tick(now, Selected);
        SynchronizeVoice(now);
        CheckCityTrack(now);
        if (call is not null) Display(call);
        ShowTraffic();
        ShowVertical(now);
        ShowRouteDistance(now);
    }

    private void ShowVertical(DateTimeOffset now)
    {
        if (driver is null) return;
        var vertical = driver.Automation.EvaluateVertical(now, verticalEvidenceSource);
        var zh = Selected == AtcLanguage.ChineseMandarin;
        var label = zh ? "垂直监控（仅供模拟参考，非许可）：" : "Vertical advisory (simulation only, not a clearance): ";
        var state = vertical.AwaitingReentry
            ? (zh ? "复飞后进近下降待重新协调；新爬升或保持以当前席位核验为准。"
                  : "After go-around, descent awaits approach review; any new climb or hold requires verification by the current controller.")
            : vertical.Compliance.Plan.Status switch
            {
                VerticalAdvisoryStatus.Ready => zh ? "已核对当前数据。" : "Current inputs reviewed.",
                VerticalAdvisoryStatus.HoldCurrentClearance => zh ? "不据此改变高度；核对当前限制并继续报告。" : "Do not change altitude based on this advisory; verify current restrictions and keep reporting.",
                VerticalAdvisoryStatus.NotApplicable => zh ? "当前阶段不适用。" : "Not applicable at this phase.",
                _ => zh ? "数据未核验；继续报告与协调。" : "Unverified data; continue reporting and coordination."
            };
        if (verticalEvidenceSource is SimulatorVerticalSource live && session is not null)
        {
            var observed = session.Inputs.Observe(now);
            if (observed.Sample is { OnGround: false } sample &&
                live.IndicatedSpeed(observed, now) is double ias)
            {
                state += $" ALT {sample.AltitudeFeet:0} ft · VS {sample.VerticalSpeedFpm:+0;-0;0} fpm · IAS {ias:0} kt.";
                if (!vertical.TrustedInputs)
                    state += zh ? " 仅实测值，未核验垂直计划。" : " Measurements only; vertical plan unverified.";
            }
            else if (observed.Sample is not { OnGround: true })
                state += zh ? " 缺少同帧模拟器空中数据。" : " No correlated airborne simulator data.";
        }
        if (vertical.Compliance.Cruise?.DeviationFeet is { } deviation)
            state += zh ? $" 巡航偏差 {deviation:+0.#;-0.#;0} ft。" : $" Cruise deviation {deviation:+0.#;-0.#;0} ft.";
        if (vertical.Tod?.EstimatedTopOfDescentNm is { } nm)
        {
            state += zh ? $" 估算 TOD 距目的地 {nm:0.#} NM。" : $" Estimated TOD {nm:0.#} NM from destination.";
            if (vertical.Tod.EstimatedMinutesToTod is { } minutes)
                state += zh ? $" 预计 {minutes:0.#} 分钟。" : $" Estimated in {minutes:0.#} min.";
        }
        if ((int)vertical.Compliance.Alerts != 0)
            state += zh ? " 存在高度或速度事项，需复核。" : " Review altitude or speed observations.";
        if (driver.Automation.Clearances.AltitudeAuditPersistenceFaulted)
            state += zh
                ? " 高度审计无法安全保存；高度许可已暂停，请检查本机磁盘权限和空间。"
                : " Altitude audit could not be saved; altitude clearances are suspended. Check local disk access and space.";
        VerticalStatus.Text = label + state;
    }

    private void PilotKey(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter) return;
        e.Handled = true;
        Send(sender, e);
    }

    private void Send(object sender, RoutedEventArgs e)
    {
        if (session is null || driver is null) { Feedback.Text = "请先开始航班。"; return; }
        if (string.IsNullOrWhiteSpace(Pilot.Text)) return;
        SubmitPilotText(Pilot.Text.Trim());
    }

    private void Write(string source, string text)
    {
        if (Transcript.Text.Length > 48000) Transcript.Text = Transcript.Text[^36000..];
        Transcript.AppendText($"{DateTime.UtcNow:HH:mm:ss}Z  {source}    {text}\n");
        Transcript.ScrollToEnd();
    }

    protected override async void OnClosed(EventArgs e)
    {
        planRevision++;
        await StopFlightAsync();
        base.OnClosed(e);
    }
}
