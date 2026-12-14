using ATCX.Core.Domain;
using ATCX.Core.Radio;

namespace ATCX.Core.Control;

public sealed partial class ClearanceSession
{
    private enum Notice { None, State, ReadbackMismatch, Repeat, Restored, Lost }
    private Notice notice;
    private DateTimeOffset? lastPrompt, lastLinkObservation, lastRepeat;
    private CallsignPronunciation? pronunciation;

    partial void OnTransition()
    {
        lastPrompt = lastRepeat = null;
        notice = Notice.State;
    }

    partial void OnMismatch() => notice = Notice.ReadbackMismatch;

    /// <summary>A refusal invalidates the pending or active instruction, not the entire flight.</summary>
    public bool TryReject(long id, string callsign, DateTimeOffset now) =>
        TrackAltitude(AltitudeAction.Reject, id, null, now,
            Targets(id, callsign) ? Close(id, ClearanceStatus.Rejected, now) : Deny(ClearanceFailure.OutOfOrder));

    /// <summary>Request another transmission, never a replacement id or extended validity.</summary>
    public bool TryRequestRepeat(long id, string callsign, DateTimeOffset now)
    {
        if (!Connected || !Open || !Targets(id, callsign) || IsLate(now) || now == lastRepeat)
            return TrackAltitude(AltitudeAction.Repeat, id, null, now, false, failure: ClearanceFailure.OutOfOrder);
        Advance(now);
        if (!Open) return false;
        if (IsAltitude(Current!.Instruction)) Journal(AltitudeAction.Repeat, id, Current.Instruction, now);
        lastRepeat = now;
        notice = Notice.Repeat;
        return true;
    }

    /// <summary>Link loss wins a tie. Reconnection does not reinstate any old readback or instruction.</summary>
    public void SetConnected(bool connected, DateTimeOffset now)
    {
        if (IsLate(now) || now < lastLinkObservation || (connected && now == lastLinkObservation)) return;
        lastLinkObservation = now;
        if (connected == Connected) return;
        Advance(now);
        Connected = connected;
        if (connected) VerticalReconnectedAt = now;
        lastPrompt = null;
        if (!connected)
        {
            Failure = ClearanceFailure.Disconnected;
            if (Open) Finish(ClearanceStatus.Interrupted, now);
        }
        notice = connected ? Notice.Restored : Notice.Lost;
    }

    /// <summary>
    /// Training transcript only. A disconnected notice goes to the local text channel, not a radio.
    /// Each timer edge yields at most one message; polling cannot renew a clearance.
    /// </summary>
    public string? Tick(DateTimeOffset now, Language language)
    {
        if (IsLate(now) || !Enum.IsDefined(language)) return null;
        Advance(now);
        var pending = Current?.Status == ClearanceStatus.AwaitingReadback;
        if (notice == Notice.None)
        {
            if (Connected && !pending) return null;
            if (lastPrompt is { } at && now - at < TimeSpan.FromSeconds(Connected ? 15 : 30)) return null;
        }
        var reason = notice;
        notice = Notice.None;
        lastPrompt = now;
        var cn = language == Language.ChineseMandarin;
        pronunciation ??= new CallsignEngine().Pronounce(Flight.Callsign);
        var caution = !unverifiedLandingNotice ? string.Empty : cn
            ? " 接地跑道未核实，拟用跑道仍锁定，请核对位置。"
            : " Touchdown runway unverified. Assigned strip held. Verify position.";
        unverifiedLandingNotice = false;
        string Say(string zh, string en) => cn
            ? $"训练，{pronunciation.Chinese}，{zh}{caution}"
            : $"Training, {pronunciation.English}, {en}{caution}";

        if (!Connected)
            return Say("通信中断，转文字核对，原指令不再有效。请报告位置和意向。",
                "Radio lost. Check in by text with position and intentions. No prior instruction remains valid.");
        if (reason == Notice.Restored)
            return Say("通信恢复，报告当前位置和意向，须重新核实指令。",
                "Radio restored. Report position and intentions. Require fresh instructions.");
        if (Current is not { } item) return null;
        if (pending || reason is Notice.ReadbackMismatch or Notice.Repeat)
        {
            var (zh, en) = Describe(item.Instruction);
            var mismatch = reason == Notice.ReadbackMismatch;
            var promptZh = pending ? "请完整复诵，核对前无效。" : "仅重复原指令。";
            var promptEn = pending ? "Read back in full. Not valid until confirmed." : "Repeat only, no new instruction.";
            return Say($"{(mismatch ? "复诵有误。" : "")}模拟指令{item.Id}：{zh}。{promptZh}",
                $"{(mismatch ? "Incorrect readback. " : "")}Simulation instruction {item.Id}: {en}. {promptEn}");
        }
        return item.Status switch
        {
            ClearanceStatus.Active => Say("复诵正确，仅在模拟中生效。", "Correct readback. Simulation only."),
            ClearanceStatus.Executing => Say("已观测到跑道操作，跑道仍占用。",
                "Runway movement observed. Runway remains occupied."),
            ClearanceStatus.Rejected => Say("收到无法执行，原指令失效，请报告意向。",
                "Unable received. Instruction void. Advise intentions."),
            ClearanceStatus.Expired => Say("指令已超时，请重新联系核实。",
                "Instruction expired. Re-establish contact for review."),
            ClearanceStatus.Interrupted when IsAltitude(item.Instruction) =>
                Say("高度指令失效。请报告位置和高度，向当前席位重新核实许可并复诵。",
                    "Altitude instruction void. Report position and altitude. Verify with current controller and read back fresh instructions."),
            ClearanceStatus.Interrupted => Say("数据或管制权已变化，指令失效，请核对状态。",
                "Data or control changed. Instruction void. Verify status."),
            ClearanceStatus.Cancelled => Say("指令取消，请报告当前状态。",
                "Instruction cancelled. Report current status."),
            ClearanceStatus.Completed => Say("收到，模拟指令已完成。", "Simulation instruction completed."),
            _ => null
        };
    }

    private static (string Zh, string En) Describe(ClearanceInstruction instruction) => instruction.Kind switch
    {
        ClearanceKind.Route => ($"航路 {instruction.Route}", $"route {instruction.Route}"),
        ClearanceKind.Pushback => ($"推出 {instruction.Route}", $"pushback {instruction.Route}"),
        ClearanceKind.Taxi => ($"滑行路线 {instruction.Route}", $"taxi route {instruction.Route}"),
        ClearanceKind.HoldPosition => ("原地等待", "hold position"),
        ClearanceKind.Cross => ($"穿越跑道 {instruction.Runway}", $"cross runway {instruction.Runway}"),
        ClearanceKind.Takeoff => ($"跑道 {instruction.Runway} 起飞", $"takeoff runway {instruction.Runway}"),
        ClearanceKind.Land => ($"跑道 {instruction.Runway} 着陆", $"land runway {instruction.Runway}"),
        ClearanceKind.Climb => ($"爬升至{instruction.AltitudeFeet}英尺", $"climb to {instruction.AltitudeFeet} feet"),
        ClearanceKind.Maintain => ($"保持{instruction.AltitudeFeet}英尺", $"maintain {instruction.AltitudeFeet} feet"),
        ClearanceKind.Descend => ($"下降至{instruction.AltitudeFeet}英尺", $"descend to {instruction.AltitudeFeet} feet"),
        ClearanceKind.Approach => ($"进近 {instruction.Route}", $"approach {instruction.Route}"),
        _ => throw new ArgumentOutOfRangeException(nameof(instruction))
    };
}
