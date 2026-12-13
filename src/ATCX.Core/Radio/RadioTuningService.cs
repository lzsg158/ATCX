using ATCX.Core.Domain;

namespace ATCX.Core.Radio;

public enum RadioTuningMode { Manual, Automatic }
public enum ComRadio { Com1, Com2 }
public enum RadioAdapterKind { SimConnectGeneric, AircraftSpecific, Unsupported }
public enum RadioOperationStatus { Succeeded, InvalidFrequency, Unsupported, Disconnected, RequiresConfirmation, Failed }

public sealed record RadioFrequency(int Kilohertz)
{
    public string Display => $"{Kilohertz / 1000}.{Kilohertz % 1000:000}";
    public static bool TryParse(string? value, out RadioFrequency? frequency)
    {
        frequency = null;
        if (string.IsNullOrWhiteSpace(value)) return false;
        var normalized = value.Trim().Replace(',', '.');
        var parts = normalized.Split('.');
        if (parts.Length != 2 || parts[0].Length != 3 || parts[1].Length != 3 ||
            !int.TryParse(parts[0], out var mhz) || !int.TryParse(parts[1], out var khz)) return false;
        var total = mhz * 1000 + khz;
        // Accept displayed aviation channel labels at 5 kHz label increments.
        if (total < 118000 || total > 136990 || total % 5 != 0) return false;
        frequency = new RadioFrequency(total);
        return true;
    }
}

public sealed record RadioState(bool Connected, string AircraftTitle,
    RadioFrequency? Com1Active, RadioFrequency? Com1Standby,
    RadioFrequency? Com2Active, RadioFrequency? Com2Standby,
    bool CanSetStandby, bool CanSwapActiveStandby, RadioAdapterKind AdapterKind);

public sealed record RadioOperationResult(RadioOperationStatus Status, string Message, RadioState? State = null);

/// <summary>Aircraft integration boundary. Implementations must report actual simulator readback.</summary>
public interface IAircraftRadioAdapter
{
    RadioAdapterKind Kind { get; }
    Task<RadioState> ReadStateAsync(CancellationToken cancellationToken = default);
    Task SetStandbyAsync(ComRadio radio, RadioFrequency frequency, CancellationToken cancellationToken = default);
    Task SwapActiveStandbyAsync(ComRadio radio, CancellationToken cancellationToken = default);
}

/// <summary>
/// Safe tuning orchestration. No guessed frequencies, no implicit aircraft support,
/// and no success result until the adapter confirms the requested state by readback.
/// </summary>
public sealed class RadioTuningService(IAircraftRadioAdapter adapter)
{
    public async Task<RadioOperationResult> TuneManualAsync(ComRadio radio, string frequency,
        CancellationToken cancellationToken = default)
    {
        if (!RadioFrequency.TryParse(frequency, out var parsed))
            return new(RadioOperationStatus.InvalidFrequency, "频率格式无效；请输入 118.000–136.990 MHz 范围内的 5 kHz 显示信道。");
        return await TuneAsync(radio, parsed!, activate: false, cancellationToken);
    }

    public async Task<RadioOperationResult> ApplyHandoverAsync(ComRadio radio, string assignedFrequency,
        bool automaticSwitchEnabled, bool userConfirmed, CancellationToken cancellationToken = default)
    {
        if (!RadioFrequency.TryParse(assignedFrequency, out var parsed))
            return new(RadioOperationStatus.InvalidFrequency, "管制移交频率无效，未操作无线电。");
        if (!automaticSwitchEnabled || !userConfirmed)
            return new(RadioOperationStatus.RequiresConfirmation, $"已收到移交频率 {parsed!.Display} MHz；等待用户确认自动切换。");
        return await TuneAsync(radio, parsed!, activate: true, cancellationToken);
    }

    private async Task<RadioOperationResult> TuneAsync(ComRadio radio, RadioFrequency target,
        bool activate, CancellationToken cancellationToken)
    {
        RadioState before;
        try { before = await adapter.ReadStateAsync(cancellationToken); }
        catch (Exception ex) when (ex is not OperationCanceledException)
        { return new(RadioOperationStatus.Failed, "读取飞机无线电状态失败：" + ex.Message); }

        if (!before.Connected) return new(RadioOperationStatus.Disconnected, "模拟器或飞机无线电尚未连接。", before);
        if (before.AdapterKind == RadioAdapterKind.Unsupported || !before.CanSetStandby)
            return new(RadioOperationStatus.Unsupported, "当前机型没有经过验证的调频写入接口；请在飞机驾驶舱手动调频。", before);

        try
        {
            await adapter.SetStandbyAsync(radio, target, cancellationToken);
            var afterStandby = await adapter.ReadStateAsync(cancellationToken);
            var actualStandby = radio == ComRadio.Com1 ? afterStandby.Com1Standby : afterStandby.Com2Standby;
            if (actualStandby?.Kilohertz != target.Kilohertz)
                return new(RadioOperationStatus.Failed, "飞机未确认备用频率写入；未自动切换主用频率。", afterStandby);

            if (activate)
            {
                if (!afterStandby.CanSwapActiveStandby)
                    return new(RadioOperationStatus.Unsupported, "当前机型不支持经验证的主备频率切换；目标频率已写入备用位。", afterStandby);
                await adapter.SwapActiveStandbyAsync(radio, cancellationToken);
            }

            var finalState = await adapter.ReadStateAsync(cancellationToken);
            var actual = radio == ComRadio.Com1 ? finalState.Com1Active : finalState.Com2Active;
            var expected = activate ? target.Kilohertz :
                (radio == ComRadio.Com1 ? before.Com1Active : before.Com2Active)?.Kilohertz;
            if (activate && actual?.Kilohertz != expected)
                return new(RadioOperationStatus.Failed, "主用频率切换未通过飞机状态回读验证。", finalState);
            return new(RadioOperationStatus.Succeeded,
                activate ? $"已确认 {radio} 主用频率切换至 {target.Display} MHz。" : $"已确认 {radio} 备用频率设置为 {target.Display} MHz。",
                finalState);
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex)
        { return new(RadioOperationStatus.Failed, "调频操作失败：" + ex.Message); }
    }
}
