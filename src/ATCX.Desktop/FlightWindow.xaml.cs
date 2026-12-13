using System.IO;
using System.Speech.Recognition;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using ATCX.Audio.Windows;
using ATCX.Core.Continuity;
using ATCX.Speech.Audio;
using ATCX.Speech.Doubao;
using AtcLanguage = ATCX.Core.Domain.Language;

namespace ATCX.Desktop;

public partial class FlightWindow : Window
{
    private readonly DispatcherTimer clock = new() { Interval = TimeSpan.FromSeconds(1) };
    private readonly IReadOnlyList<SeatRow> seats;
    private readonly FlightVoice voice = new(new DoubaoTtsProvider(DoubaoTtsOptions.FromEnvironment()), new WindowsAudioOutput());
    private NavigationEvidence plan = new();
    private FlightContinuityEngine? session;
    private FlightDialogue? dialogue;
    private FlightSample? latest;
    private CancellationTokenSource? playback, listening;
    private int planRevision;
    private AtcLanguage Selected => Locale.SelectedIndex == 0 ? AtcLanguage.ChineseMandarin : AtcLanguage.InternationalEnglish;

    public FlightWindow(IReadOnlyList<SeatRow> rows)
    {
        seats = rows;
        InitializeComponent();
        Pilot.ItemsSource = FlightDialogue.Vocabulary(Selected);
        clock.Tick += (_, _) => Pulse();
    }

    public void Publish(FlightSample? sample)
    {
        latest = sample;
        session?.Inputs.Publish(FlightSource.Simulator, sample, DateTimeOffset.UtcNow);
    }

    private void StartFlight(object sender, RoutedEventArgs e)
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
        session = new(flight) { Levels = targets };
        dialogue = new(session);
        IdentityPanel.IsEnabled = Targets.IsEnabled = StartButton.IsEnabled = false;
        Feedback.Text = Pilot.Text = "";
        Transcript.Text = $"TRAINING  ·  {flight.Callsign}  /  {flight.Aircraft}  ·  {flight.Origin} → {flight.Destination}\n";
        Publish(latest);
        clock.Start();
        Pulse();
    }

    private void EndFlight(object? sender, RoutedEventArgs? e)
    {
        clock.Stop();
        playback?.Cancel();
        listening?.Cancel();
        session = null;
        dialogue = null;
        IdentityPanel.IsEnabled = Targets.IsEnabled = StartButton.IsEnabled = true;
        Summary.Text = "会话已结束  /  SESSION ENDED";
    }

    private void SwitchLanguage(object sender, SelectionChangedEventArgs e)
    {
        if (Pilot is null) return;
        listening?.Cancel();
        Pilot.Text = "";
        Pilot.ItemsSource = FlightDialogue.Vocabulary(Selected);
        Pulse();
    }

    private void ClearPlan(object sender, RoutedEventArgs e)
    {
        planRevision++;
        plan = new();
        PlanCycle.Text = "";
        PlanInfo.Text = "未加载计划，通用遥测及机组报告仍可用。";
        Pulse();
    }

    private async void LoadPlan(object sender, RoutedEventArgs e)
    {
        var dialog = new Microsoft.Win32.OpenFileDialog { Filter = "本地航班计划 JSON|*.json" };
        if (dialog.ShowDialog(this) != true) return;
        var revision = ++planRevision;
        ImportPlan.IsEnabled = false;
        try
        {
            var path = dialog.FileName;
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            var token = timeout.Token;
            var loaded = await Task.Run(async () =>
            {
                if (new FileInfo(path).Length > 8 * 1024 * 1024) throw new InvalidDataException();
                return NavigationEvidence.FromPlanJson(await File.ReadAllTextAsync(path, token));
            }, token).WaitAsync(token);
            if (revision != planRevision) return;
            plan = loaded;
            PlanCycle.Text = plan.PlanCycle ?? "";
            PlanInfo.Text = plan.Origin is null || plan.Destination is null
                ? "计划字段不完整，暂不采用程序。" : $"计划  {plan.Origin} → {plan.Destination}  ·  只比较标签，不验证航路或程序。";
        }
        catch (Exception)
        {
            if (revision != planRevision) return;
            plan = new();
            PlanCycle.Text = "";
            PlanInfo.Text = "计划读取失败、超时或大于 8 MB，继续通信。";
        }
        finally { ImportPlan.IsEnabled = true; }
        Pulse();
    }

    private NavigationEvidence CurrentPlan() => plan with
        { AircraftCycle = ModelCycle.Text.Trim(), MissingFix = MissingFix.IsChecked == true };

    private void Pulse()
    {
        if (session is null) return;
        session.Navigation = CurrentPlan();
        if (session.Tick(DateTimeOffset.UtcNow, Selected) is { } call) Display(call);
    }

    private void PilotKey(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter) return;
        e.Handled = true;
        Send(sender, e);
    }

    private void Send(object sender, RoutedEventArgs e)
    {
        if (session is null || dialogue is null) { Feedback.Text = "请先开始航班。"; return; }
        if (string.IsNullOrWhiteSpace(Pilot.Text)) return;
        listening?.Cancel();
        var input = Pilot.Text.Trim();
        Pilot.SelectedIndex = -1;
        Pilot.Text = "";
        Feedback.Text = "";
        Write("PILOT", input);
        session.Navigation = CurrentPlan();
        Display(dialogue.Receive(input, Selected, DateTimeOffset.UtcNow));
    }

    private void Write(string source, string text)
    {
        if (Transcript.Text.Length > 48000) Transcript.Text = Transcript.Text[^36000..];
        Transcript.AppendText($"{DateTime.UtcNow:HH:mm:ss}Z  {source}    {text}\n");
        Transcript.ScrollToEnd();
    }

    private void Mute(object sender, RoutedEventArgs e)
    {
        playback?.Cancel();
        AudioInfo.Text = "仅文字";
    }

    private async void Display(FlightContact contact)
    {
        Summary.Text = $"{contact.Phase}   /   {contact.Seat}     ·     {contact.Tracking}     ·     NAV  {contact.Navigation}";
        Write(contact.Seat.ToString(), contact.Message);
        playback?.Cancel();
        if (Speak.IsChecked != true || listening is not null) return;
        var assignments = new ControllerVoiceAssignments();
        foreach (var row in seats)
            assignments.SetSelection(new(row.Position, row.Chinese?.Trim(), row.English?.Trim()));
        using var job = new CancellationTokenSource();
        playback = job;
        AudioInfo.Text = "合成中…";
        var result = await voice.SpeakAsync(contact, assignments, job.Token);
        if (playback != job) return;
        playback = null;
        AudioInfo.Text = result switch
        {
            VoiceResult.Played => "播放完成",
            VoiceResult.Cancelled => "已停止",
            VoiceResult.Unassigned => "席位未配音色，仅文字",
            _ => "语音不可用，仅文字"
        };
    }

    private async void Listen(object sender, RoutedEventArgs e)
    {
        if (session is null) { Feedback.Text = "请先开始航班。"; return; }
        if (listening is not null) { listening.Cancel(); return; }
        playback?.Cancel();
        var language = Selected;
        using var job = new CancellationTokenSource(TimeSpan.FromSeconds(12));
        listening = job;
        Mic.Content = "停止收音";
        Feedback.Text = "正在启动本地识别…";
        try
        {
            var token = job.Token;
            var result = await Task.Run(() =>
            {
                var culture = language == AtcLanguage.ChineseMandarin ? "zh-CN" : "en-US";
                var info = SpeechRecognitionEngine.InstalledRecognizers().First(x => x.Culture.Name == culture);
                using var engine = new SpeechRecognitionEngine(info);
                var grammar = new GrammarBuilder { Culture = info.Culture };
                grammar.Append(new Choices(FlightDialogue.Vocabulary(language)));
                engine.LoadGrammar(new Grammar(grammar));
                token.ThrowIfCancellationRequested();
                engine.SetInputToDefaultAudioDevice();
                var completion = new TaskCompletionSource<RecognitionResult?>(TaskCreationOptions.RunContinuationsAsynchronously);
                engine.RecognizeCompleted += (_, args) =>
                {
                    if (args.Error is { } error) completion.TrySetException(error);
                    else completion.TrySetResult(args.Cancelled ? null : args.Result);
                };
                token.ThrowIfCancellationRequested();
                engine.RecognizeAsync(RecognizeMode.Single);
                Dispatcher.InvokeAsync(() => { if (listening == job) Feedback.Text = "请说一句下拉列表中的通话用语…"; });
                try { return completion.Task.WaitAsync(token).GetAwaiter().GetResult(); }
                finally { if (token.IsCancellationRequested) engine.RecognizeAsyncCancel(); }
            }, token).WaitAsync(token);
            if (job.IsCancellationRequested) return;
            if (result is null || result.Confidence < 0.75f)
            { Feedback.Text = "未清晰识别，请重试或键入。"; return; }
            Pilot.Text = result.Text;
            listening = null;
            Send(sender, e);
        }
        catch (OperationCanceledException) { Feedback.Text = "收音已停止或超时。"; }
        catch (Exception) { Feedback.Text = "请检查 Windows 本地识别语言包及默认麦克风，仍可键入。"; }
        finally { listening = null; Mic.Content = "单次收音 / Mic"; }
    }

    protected override void OnClosed(EventArgs e)
    {
        planRevision++;
        EndFlight(null, null);
        base.OnClosed(e);
    }
}
