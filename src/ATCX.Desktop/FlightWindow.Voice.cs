using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using ATCX.Audio.Windows;
using ATCX.Core.Continuity;
using ATCX.Core.Control;
using ATCX.Core.Radio;
using ATCX.Core.Engine;
using ATCX.Core.Domain;
using ATCX.Speech.Asr;
using ATCX.Speech.Audio;
using ATCX.Speech.Doubao;
using ATCX.Speech.VoicePro;
using AtcLanguage = ATCX.Core.Domain.Language;

namespace ATCX.Desktop;

public partial class FlightWindow
{
    private readonly FlightVoice voice;
    private AltitudeAuditStore? altitudeAuditStore;
    private VoiceDiagnostics? voiceLog;
    private VoiceTransport? transport;
    private VoiceRadio? radio;
    private VoiceReadbackBridge? readback;
    private VoiceReadbackTicket? textTicket;
    private ClearanceRecord? presented;
    private (ControllerPosition Seat, long Version)? seatBinding;
    private (long Id, long Version, AtcLanguage Language)? lastQueuedClearance;
    private long nextMessage, pendingMessage, pendingDistress;
    private CancellationTokenSource? clearanceSound;
    private bool drafted;
    private CancellationTokenSource? ptt, abortPtt;
    private DateTimeOffset lastDistress = DateTimeOffset.MinValue;
    private bool Cn => Selected == AtcLanguage.ChineseMandarin;

    private void StartVoice(DateTimeOffset now, bool resumed)
    {
        (controller as InstructorSimulationController)?.Reset();
        voiceLog = new VoiceDiagnostics();
        transport = new VoiceTransport(voiceLog);
        var assignments = new ControllerVoiceAssignments();
        foreach (var row in seats)
            assignments.SetSelection(new(row.Position, row.Chinese?.Trim(), row.English?.Trim()));
        radio = new VoiceRadio(assignments);
        readback = new VoiceReadbackBridge(session!, StartSeatCoordination(), runwayGate, resumedAt: resumed ? now : null);
        driver = readback.Driver;
        receivingStation?.Show();
        nextMessage = pendingMessage = pendingDistress = 0;
        drafted = false;
        AckEmergency.IsEnabled = false;
        lastDistress = DateTimeOffset.MinValue;
        seatBinding = (driver.Automation.Handoffs.Owner, driver.Automation.Handoffs.Id);
        if (Speak.IsChecked == true) EnableVoice(Speak, new RoutedEventArgs());
        else AudioInfo.Text = Cn ? "仅文字" : "Text only";
    }

    private void ConfigureAltitudeAuditPersistence(DateTimeOffset now, bool resumed)
    {
        if (driver is null || session is null) return;
        try
        {
            altitudeAuditStore ??= injectedAltitudeAuditStore ?? new AltitudeAuditStore();
            var writer = altitudeAuditStore.CreateSessionWriter(session.Flight);
            driver.Automation.Clearances.AttachAltitudeAuditPersistence(writer.Save, now);

            // A prior run is offered only as historical audit + replay-ID floor.
            // No controller, clearance, readback, timer, phase or target is restored.
            if (resumed || !allowAltitudeAuditRestorePrompt) return;
            if (!altitudeAuditStore.TryLoadLatest(session.Flight, out var archive, out var error))
            {
                if (error is not null)
                    Feedback.Text = "无法读取上一趟航班的高度审计；旧档案已保留，本次将建立独立记录。";
                return;
            }

            var answer = MessageBox.Show(this,
                "发现同一航班身份的历史高度审计。是否恢复历史记录和许可编号水位？\n\n只恢复审计历史；不会恢复任何管制席位、有效许可、复诵、计时器、飞行阶段或飞行目标。",
                "ATCX 高度审计恢复", MessageBoxButton.YesNo, MessageBoxImage.Question);
            if (answer != MessageBoxResult.Yes) return;

            if (!driver.Automation.Clearances.TryRestoreAltitudeAudit(archive, now, confirmed: true))
                Feedback.Text = "历史高度审计未通过校验或无法持久化；没有恢复任何许可。";
            else
                Feedback.Text = "历史审计已恢复；所有旧许可均已失效，必须重新签发并复诵。";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or
            ArgumentException or NotSupportedException)
        {
            driver.Automation.Clearances.MarkAltitudeAuditPersistenceUnavailable();
            Feedback.Text = "本机高度审计存储不可用，已暂停高度许可；文字报告和其他非高度功能仍可使用。";
        }
    }

    private void StopVoice()
    {
        StopSeatCoordination();
        AbortListening();
        CancelClearanceSound();
        (controller as InstructorSimulationController)?.Reset();
        radio?.Dispose();
        transport?.Dispose();
        transport = null;
        radio = null;
        readback = null;
        textTicket = null;
        presented = null;
        lastQueuedClearance = null;
        RecognitionPreview.Text = "";
        pendingMessage = pendingDistress = 0;
        drafted = false;
        AckEmergency.IsEnabled = false;
        seatBinding = null;
    }

    private void AbortListening()
    {
        if (abortPtt is { } cancellation) _ = cancellation.CancelAsync();
    }

    private void RotateVoice()
    {
        AbortListening();
        if (transport is not { VoiceEnabled: true } channel || seatBinding is not { } binding) return;
        radio?.Bind(channel.Recover(), binding.Seat);
    }

    private void ChangeVoiceLanguage()
    {
        textTicket = null;
        RotateVoice();
    }

    private void EnableVoice(object sender, RoutedEventArgs e)
    {
        if (AudioInfo is null || transport is not { } channel || seatBinding is not { } binding) return;
        radio?.Bind(channel.Recover(), binding.Seat);
        textTicket = null;
        AudioInfo.Text = Cn ? "语音已启用；文字持续可用" : "Voice enabled; text stays available";
    }

    private void Mute(object sender, RoutedEventArgs e)
    {
        if (AudioInfo is null) return;
        AbortListening();
        if (transport is { VoiceEnabled: true } channel)
        {
            channel.Fallback(channel.Generation, VoiceStage.Session, VoiceFault.Cancelled);
            radio?.Suspend();
        }
        textTicket = null;
        AudioInfo.Text = Cn ? "仅文字" : "Text only";
    }

    private void SynchronizeVoice(DateTimeOffset now)
    {
        if (driver is null) return;
        var live = driver.Automation;
        receivingStation?.Present(live, (controller as InstructorSimulationController)?.Latest, now);
        var binding = (live.Handoffs.Owner, live.Handoffs.Id);
        if (seatBinding != binding)
        {
            seatBinding = binding;
            RotateVoice();
        }
        // A provider failure is not a Core radio-link failure. Conversely, a Core
        // link loss cancels sound without falsifying the controller's link state.
        if (!live.Clearances.Connected && transport is { VoiceEnabled: true } channel)
        {
            AbortListening();
            channel.Fallback(channel.Generation, VoiceStage.Session, VoiceFault.Disconnected);
            radio?.Suspend();
            AudioInfo.Text = Cn ? "模拟管制链路中断，仅文字" : "Simulation link lost; text only";
        }
        if (presented is { } item &&
            (!ReferenceEquals(live.Clearances.Current, item) || now >= item.ExpiresAt ||
             item.Owner != binding.Owner || item.OwnerRevision != binding.Id))
        {
            CancelClearanceSound();
            if (pendingMessage != 0) transport?.Retire(pendingMessage);
            pendingMessage = 0;
            presented = null;
        }
    }

    private static bool ContainsInstruction(FlightContact call, ClearanceRecord item) =>
        call.Message.Contains(call.Language == AtcLanguage.ChineseMandarin
            ? $"模拟指令{item.Id}：" : $"Simulation instruction {item.Id}:", StringComparison.Ordinal);

    private async void Display(FlightContact contact, string? emergencyKey = null, bool explicitRepeat = false)
    {
        if (driver is null) return;
        var now = DateTimeOffset.UtcNow;
        SynchronizeVoice(now);
        var live = driver.Automation;
        var current = live.Clearances.Current;
        if (receivingStation is not null && routeServices is null && emergencyKey is null &&
            live.Handoffs.Owner == ControllerPosition.Clearance && contact.Phase == FlightPhase.AtStand)
            contact = contact with { Message = contact.Message + (Cn
                ? " 未接入独立航路审核服务，不能自动签发航路许可，请继续报告位置和意向。"
                : " No independent route service. Automatic route clearance unavailable. Report position and intentions.") };
        var issued = current is { Status: ClearanceStatus.AwaitingReadback } && ContainsInstruction(contact, current)
            ? current : null;
        // The Core contact reporting lane can differ from the actual owner during
        // handover. Render actual authority/voice under the issuing seat.
        if (issued is not null || emergencyKey is not null)
            contact = contact with { Seat = issued?.Owner ?? live.Handoffs.Owner };
        var situation = session?.Unable == true ? "无法执行 / UNABLE" : session?.IsHolding == true ? "等待 / HOLD" :
            session?.InGoAround == true ? "复飞 / GO-AROUND" : "";
        Summary.Text = $"{situation} {contact.Phase}   /   {contact.Seat}     ·     {contact.Tracking}     ·     NAV  {contact.Navigation}";
        Write(contact.Seat.ToString(), contact.Message);

        if (transport is not { } channel || radio is not { } scheduler) return;
        // Repeated heartbeat text has no new delivery, and recovery never requeues an
        // already presented clearance. A new ID/owner is an independent transmission.
        if (issued is not null && ReferenceEquals(presented, issued) && !explicitRepeat)
        {
            // Explicit Core 'say again' remains available in text. Repetition does
            // not extend expiry or make a second authority or delivery.
            return;
        }
        var id = checked(++nextMessage);
        try { channel.Publish(id, contact.Message, issued is not null, emergencyKey is not null); }
        catch (Exception error) when (error is InvalidOperationException or ArgumentException)
        {
            // The visible transcript was already written; no sound or false receipt.
            if (channel.VoiceEnabled) channel.Fallback(channel.Generation, VoiceStage.Delivery, VoiceFault.Service);
            scheduler.Suspend();
            AudioInfo.Text = Cn ? "仅文字（语音交付队列已满）" : "Text only (voice delivery queue full)";
        }

        if (issued is not null)
        {
            if (pendingMessage != 0) channel.Retire(pendingMessage);
            CancelClearanceSound();
            presented = issued;
            pendingMessage = id;
        }
        if (emergencyKey is not null)
        {
            pendingDistress = id;
            AckEmergency.IsEnabled = true;
        }
        if (Speak.IsChecked != true || !channel.VoiceEnabled || !live.Clearances.Connected ||
            (ptt is not null && emergencyKey is null)) return;

        if (issued is not null)
        {
            var transmission = (issued.Id, issued.OwnerRevision, contact.Language);
            if (lastQueuedClearance == transmission && !explicitRepeat) return;
            lastQueuedClearance = transmission;
        }

        var generation = channel.Generation;
        // Advisory uses the current radio circuit too, not the planned/future seat.
        var spoken = contact with { Seat = live.Handoffs.Owner };
        AudioInfo.Text = Cn ? "播报队列（文字已显示）" : "Queued for radio (text visible)";
        using var authority = issued is null ? null : new CancellationTokenSource(issued.ExpiresAt > now
            ? issued.ExpiresAt - now : TimeSpan.Zero);
        if (authority is not null) clearanceSound = authority;
        var status = await scheduler.EnqueueAsync(generation, id.ToString(System.Globalization.CultureInfo.InvariantCulture),
            spoken, (c, voices, token) => voice.SpeakAsync(c, voices, token, diagnostics: channel.Diagnostics, generation: generation),
            emergencyKey: emergencyKey, token: authority?.Token ?? CancellationToken.None, stillValid: issued is null ? null : () => DateTimeOffset.UtcNow < issued.ExpiresAt);
        if (ReferenceEquals(clearanceSound, authority)) clearanceSound = null;
        if (!ReferenceEquals(transport, channel) || !channel.IsCurrent(generation)) return;
        if (status == RadioStatus.Played)
        {
            channel.MarkPlayed(id, generation);
            AudioInfo.Text = Cn ? "播放完成，尚未确认听见" : "Played; hearing not confirmed";
        }
        else if (status == RadioStatus.Unavailable)
        {
            var failure = channel.Diagnostics.Snapshot().Events.LastOrDefault(item =>
                item.Generation == generation && item.Fault is not (VoiceFault.None or VoiceFault.Cancelled));
            channel.Fallback(generation, failure?.Stage ?? VoiceStage.Playback, failure?.Fault ?? VoiceFault.Service);
            scheduler.Suspend();
            AudioInfo.Text = Cn ? "语音故障，文字接管；点击通话重试" : "Voice unavailable; text active. Click PTT to retry.";
        }
        else if (status is RadioStatus.Unassigned)
            AudioInfo.Text = Cn ? "当前席位音色未配，仅文字" : "No voice assigned for this seat; text is visible";
    }

    private void CancelClearanceSound()
    {
        var pending = clearanceSound;
        clearanceSound = null;
        if (pending is not null) _ = pending.CancelAsync();
    }

    private void ConfirmEmergencyHearing(object sender, RoutedEventArgs e)
    {
        if (pendingDistress == 0) return;
        transport?.ConfirmHeard(pendingDistress);
        pendingDistress = 0;
        AckEmergency.IsEnabled = false;
        Feedback.Text = Cn ? "已确认收到遇险应答，未生成许可。" :
            "Distress acknowledgement received; no clearance issued.";
    }

    private void OnPilotTextChanged(object sender, TextChangedEventArgs e)
    {
        if (string.IsNullOrWhiteSpace((e.OriginalSource as TextBox)?.Text ?? Pilot.Text))
        { textTicket = null; drafted = false; return; }
        // Bind once per draft; typing across a handover or expiry cannot rebind it.
        if (!drafted && transport is { } channel)
        {
            drafted = true;
            textTicket = readback?.Capture(presented, channel.Generation, DateTimeOffset.UtcNow,
                channel.SessionId(channel.Generation));
        }
    }

    private void SubmitPilotText(string input)
    {
        if (transport is not { } channel || driver is null || session is null) return;
        AbortListening();
        var ticket = textTicket;
        textTicket = null;
        Pilot.SelectedIndex = -1;
        Pilot.Text = "";
        Feedback.Text = "";
        RecognitionPreview.Text = "";
        Write("PILOT", input);
        session.Navigation = CurrentPlan();
        var now = DateTimeOffset.UtcNow;
        SynchronizeVoice(now);
        var report = PilotSpeech.Recognize(input, 1f, Selected, session.Flight.Callsign);
        if (DeclareDistress(input, now)) { ShowVertical(now); return; }
        if ((report is null or "收到" or "roger") && (ticket is not null || presented is not null))
        {
            if (readback is { } bridge)
                HandleReadback(bridge.SubmitText(ticket, channel.Generation, input, Selected, now), now);
        }
        else Display(driver.Receive(report ?? input, Selected, now), explicitRepeat: report is "重复" or "say again");
        ShowVertical(now);
    }

    private async void Listen(object sender, RoutedEventArgs e)
    {
        if (session is null || transport is not { } channel || radio is not { } scheduler || driver is null)
        { Feedback.Text = Cn ? "请先开始航班。" : "Start the training flight first."; return; }
        if (ptt is { } opening) { _ = opening.CancelAsync(); return; }
        if (Speak.IsChecked != true)
        { Feedback.Text = Cn ? "请先启用豆包语音，或继续使用文字。" : "Enable Doubao voice first, or continue by text."; return; }
        if (!driver.Automation.Clearances.Connected)
        { Feedback.Text = Cn ? "模拟管制链路中断，请使用文字。" : "Simulation link lost; use text."; return; }
        if (scheduler.IsBusy)
        { Feedback.Text = Cn ? "等待播报结束再发送，或现在键入。" : "Wait for playback to finish, or type now."; return; }

        var asrApiKey = string.IsNullOrWhiteSpace(doubaoCredentials.AsrApiKey)
            ? Environment.GetEnvironmentVariable(DoubaoAsrOptions.ApiKeyEnvironmentVariable)
            : doubaoCredentials.AsrApiKey;
        if (string.IsNullOrWhiteSpace(asrApiKey))
        {
            channel.Fallback(channel.Generation, VoiceStage.Recognition, VoiceFault.Authentication);
            scheduler.Suspend();
            Feedback.Text = Cn ? "未配置豆包 ASR 凭据，继续使用文字。" :
                "Doubao ASR credentials are not configured. Continue by text.";
            AudioInfo.Text = Cn ? "仅文字" : "Text only";
            return;
        }
        var callsign = session.Flight.Callsign;
        var language = Selected;
        var generation = channel.Recover();
        scheduler.Bind(generation, driver.Automation.Handoffs.Owner);
        textTicket = null;
        var sessionId = channel.SessionId(generation);
        var ticket = readback?.Capture(presented, generation, DateTimeOffset.UtcNow, sessionId);
        using var release = new CancellationTokenSource(TimeSpan.FromSeconds(25));
        using var abort = new CancellationTokenSource();
        ptt = release;
        abortPtt = abort;
        Mic.Content = "结束通话 / End PTT";
        RecognitionPreview.Text = "";
        AudioInfo.Text = Cn ? "通话中，仅在收音窗口接收机组语音" : "PTT open; pilot audio enabled";
        var finals = new List<SpeechRecognitionResult>(2);
        var completed = false;
        try
        {
            completed = await channel.ListenAsync(generation, new WindowsMicrophoneCapture(), new DoubaoRealtimeAsrProvider(new DoubaoAsrOptions { ApiKey = asrApiKey }),
                new AsrRequestOptions(language == AtcLanguage.ChineseMandarin ? "zh-CN" : "en-US", sessionId, callsign),
                result =>
                {
                    if (finals.Count < 2) finals.Add(result);
                    return Task.CompletedTask;
                }, release.Token, abort.Token);
        }
        finally
        {
            if (ReferenceEquals(ptt, release))
            {
                ptt = abortPtt = null;
                Mic.Content = "通话 / PTT";
                if (ReferenceEquals(transport, channel) && !channel.VoiceEnabled)
                {
                    scheduler.Suspend();
                    AudioInfo.Text = Cn ? "语音不可用，文字接管；点击通话重试" : "Voice unavailable; text active. Click PTT to retry.";
                }
                else if (ReferenceEquals(transport, channel))
                    AudioInfo.Text = Cn ? "收音已结束，文字持续可用" : "PTT closed; text stays available";
            }
        }
        if (!completed || abort.IsCancellationRequested || !ReferenceEquals(transport, channel) ||
            !channel.IsCurrent(generation) || scheduler.IsBusy) return;
        if (finals.Count == 1) ProcessFinal(finals[0], ticket, generation, language);
        else
        {
            Feedback.Text = Cn ? "未识别到一条完整通话，请分次通话或键入。" :
                "No single complete transmission verified. Use separate PTT turns, or enter text.";
        }
    }

    private void ProcessFinal(SpeechRecognitionResult result, VoiceReadbackTicket? ticket, long generation, AtcLanguage language)
    {
        if (session is null || driver is null || !result.IsFinal) return;
        var now = DateTimeOffset.UtcNow;
        SynchronizeVoice(now);
        if (transport?.IsCurrent(generation) != true || !driver.Automation.Clearances.Connected) return;
        var callsign = session.Flight.Callsign;
        var detected = result.Language switch
        {
            ATCX.Speech.SpeechLanguage.ChineseMandarin => AtcLanguage.ChineseMandarin,
            ATCX.Speech.SpeechLanguage.InternationalEnglish => AtcLanguage.InternationalEnglish,
            _ => language
        };
        if (result.Confidence is not (>= 0.90 and <= 1))
        {
            // Ephemeral review aid only. Never populate the Send box or write this to diagnostics.
            if (result.Text.Length <= 256)
                RecognitionPreview.Text = (Cn ? "未确认的识别文字： " : "Unverified transcript: ") +
                    string.Concat(result.Text.Where(ch => !char.IsControl(ch)));
            Feedback.Text = Cn ? "识别置信度不足或未提供，请复述或在文字框确认。" :
                "Recognition confidence is low or unavailable. Repeat or enter the message as text.";
            if (ticket is not null && readback is { } uncertain)
                HandleReadback(uncertain.Submit(ticket, generation, result, detected, now), now);
            return;
        }
        var report = PilotSpeech.Recognize(result.Text, (float)result.Confidence.Value, detected, callsign);
        if (DeclareDistress(result.Text, now)) return;
        if ((report is null or "收到" or "roger") && (ticket is not null || presented is not null) && readback is { } bridge)
            HandleReadback(bridge.Submit(ticket, generation, result, detected, now), now);
        else if (report is not null)
        {
            Write("PILOT", report);
            Display(driver.Receive(report, detected, now), explicitRepeat: report is "重复" or "say again");
        }
        else Feedback.Text = Cn ? "无法核对所说内容，请复述或键入。" : "Unable to verify the report; repeat or type it.";
        ShowVertical(now);
    }

    private void HandleReadback(VoiceReadbackReply reply, DateTimeOffset now)
    {
        if (reply.Accepted)
        {
            SynchronizeVoice(now);
            Pulse();
        }
        if (!string.IsNullOrWhiteSpace(reply.Message) && session is not null)
        {
            var call = session.Contact(now, Selected);
            Display(call with { Message = reply.Message });
        }
    }

    private bool DeclareDistress(string message, DateTimeOffset now)
    {
        if (session is null || message.Length > 256) return false;
        var pronunciation = new CallsignEngine().Pronounce(session.Flight.Callsign);
        var call = "(?:" + string.Join("|", new[] { session.Flight.Callsign, pronunciation.Chinese, pronunciation.English }
            .Select(Regex.Escape)) + ")";
        if (!Regex.IsMatch(message.Trim(), $@"^(?:(?:MAYDAY(?:[ ,]+MAYDAY){{0,2}}|PAN[ -]PAN)[ ,]+{call}|{call}[ ,]+(?:MAYDAY|PAN[ -]PAN)|{call}[ ，]+(?:遇险|紧急情况)|(?:遇险|紧急情况)[ ，]+{call})[.!。！]?$",
            RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)) return false;
        if (pendingDistress != 0 || now - lastDistress < TimeSpan.FromSeconds(10)) return true;
        if (ptt is not null) RotateVoice();
        lastDistress = now;
        var contact = session.Contact(now, Selected);
        Display(contact with { Message = Cn
            ? "收到模拟遇险通话。保持现有许可边界，报告位置、遇险性质和意图。"
            : "Training distress acknowledged. Report position, nature of distress and intentions. No new clearance." },
            "pilot-distress");
        return true;
    }

    private async void ExportVoiceDiagnostics(object sender, RoutedEventArgs e)
    {
        if (voiceLog is not { } log) return;
        var dialog = new Microsoft.Win32.SaveFileDialog { FileName = "ATCX-Voice-Diagnostics.json", Filter = "JSON (*.json)|*.json" };
        if (dialog.ShowDialog(this) != true) return;
        try { await File.WriteAllTextAsync(dialog.FileName, JsonSerializer.Serialize(log.Snapshot(), new JsonSerializerOptions
            { WriteIndented = true, Converters = { new JsonStringEnumConverter() } })); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        { Feedback.Text = Cn ? "无法保存诊断。" : "Unable to save diagnostics."; }
    }
}
