namespace ATCX.Core.Radio;

/// <summary>
/// Narrow bridge implemented by the Windows SimConnect host. Read methods must return
/// decoded MHz values from the simulator; write methods dispatch the documented K: events.
/// All calls must be serialized on the SimConnect host thread.
/// </summary>
public interface ISimConnectRadioTransport
{
    bool IsConnected { get; }
    string AircraftTitle { get; }
    Task<SimConnectRadioSnapshot> ReadRadioSnapshotAsync(CancellationToken cancellationToken = default);
    Task SendKeyEventAsync(string eventName, uint data, CancellationToken cancellationToken = default);
}

public sealed record SimConnectRadioSnapshot(
    double? Com1ActiveMhz, double? Com1StandbyMhz,
    double? Com2ActiveMhz, double? Com2StandbyMhz,
    bool Com1Available, bool Com2Available,
    bool Com1Uses25KhzSpacing, bool Com2Uses25KhzSpacing);

/// <summary>
/// Generic MSFS radio adapter using documented SimConnect key events.
/// Deliberately supports only confirmed 25 kHz channels in this first pass.
/// Aircraft-specific RMP/L:var adapters must take precedence for custom avionics.
/// </summary>
public sealed class SimConnectGenericRadioAdapter(ISimConnectRadioTransport transport) : IAircraftRadioAdapter
{
    public RadioAdapterKind Kind => RadioAdapterKind.SimConnectGeneric;

    public async Task<RadioState> ReadStateAsync(CancellationToken cancellationToken = default)
    {
        var snapshot = await transport.ReadRadioSnapshotAsync(cancellationToken);
        return new RadioState(
            transport.IsConnected,
            transport.AircraftTitle,
            ToFrequency(snapshot.Com1ActiveMhz), ToFrequency(snapshot.Com1StandbyMhz),
            ToFrequency(snapshot.Com2ActiveMhz), ToFrequency(snapshot.Com2StandbyMhz),
            transport.IsConnected && (snapshot.Com1Available || snapshot.Com2Available),
            transport.IsConnected && (snapshot.Com1Available || snapshot.Com2Available),
            Kind);
    }

    public async Task SetStandbyAsync(ComRadio radio, RadioFrequency frequency,
        CancellationToken cancellationToken = default)
    {
        var snapshot = await transport.ReadRadioSnapshotAsync(cancellationToken);
        var available = radio == ComRadio.Com1 ? snapshot.Com1Available : snapshot.Com2Available;
        var spacing25 = radio == ComRadio.Com1 ? snapshot.Com1Uses25KhzSpacing : snapshot.Com2Uses25KhzSpacing;
        if (!transport.IsConnected || !available)
            throw new InvalidOperationException($"{radio} is unavailable on the connected aircraft.");
        if (!spacing25)
            throw new NotSupportedException("This generic adapter currently requires verified 25 kHz channel spacing. Use an aircraft-specific adapter for 8.33 kHz/custom RMP radios.");
        if (frequency.Kilohertz % 25 != 0)
            throw new ArgumentOutOfRangeException(nameof(frequency), "The generic adapter currently accepts 25 kHz channel values only.");

        var eventName = radio == ComRadio.Com1 ? "COM_STBY_RADIO_SET_HZ" : "COM2_STBY_RADIO_SET_HZ";
        await transport.SendKeyEventAsync(eventName, checked((uint)frequency.Kilohertz * 1000u), cancellationToken);
    }

    public async Task SwapActiveStandbyAsync(ComRadio radio, CancellationToken cancellationToken = default)
    {
        var snapshot = await transport.ReadRadioSnapshotAsync(cancellationToken);
        var available = radio == ComRadio.Com1 ? snapshot.Com1Available : snapshot.Com2Available;
        if (!transport.IsConnected || !available)
            throw new InvalidOperationException($"{radio} is unavailable on the connected aircraft.");
        var eventName = radio == ComRadio.Com1 ? "COM1_RADIO_SWAP" : "COM2_RADIO_SWAP";
        await transport.SendKeyEventAsync(eventName, 0, cancellationToken);
    }

    private static RadioFrequency? ToFrequency(double? mhz)
    {
        if (mhz is null || !double.IsFinite(mhz.Value)) return null;
        var khz = (int)Math.Round(mhz.Value * 1000, MidpointRounding.AwayFromZero);
        return khz is >= 118000 and <= 136990 ? new RadioFrequency(khz) : null;
    }
}
