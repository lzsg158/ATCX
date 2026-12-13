using ATCX.Core.Radio;
using Xunit;

namespace ATCX.Core.Tests;

public class SimConnectGenericRadioAdapterTests
{
    [Fact]
    public async Task Com1StandbyUsesDocumentedHzEventAndReadback()
    {
        var transport = new FakeTransport();
        var adapter = new SimConnectGenericRadioAdapter(transport);
        await adapter.SetStandbyAsync(ComRadio.Com1, new RadioFrequency(121500));
        Assert.Equal("COM_STBY_RADIO_SET_HZ", transport.LastEvent);
        Assert.Equal(121500000u, transport.LastData);
    }

    [Fact]
    public async Task Com2StandbyUsesCom2SpecificEvent()
    {
        var transport = new FakeTransport();
        var adapter = new SimConnectGenericRadioAdapter(transport);
        await adapter.SetStandbyAsync(ComRadio.Com2, new RadioFrequency(125000));
        Assert.Equal("COM2_STBY_RADIO_SET_HZ", transport.LastEvent);
        Assert.Equal(125000000u, transport.LastData);
    }

    [Fact]
    public async Task UnsupportedSpacingIsRejectedBeforeSendingEvent()
    {
        var transport = new FakeTransport { Uses25Khz = false };
        var adapter = new SimConnectGenericRadioAdapter(transport);
        await Assert.ThrowsAsync<NotSupportedException>(() =>
            adapter.SetStandbyAsync(ComRadio.Com1, new RadioFrequency(121500)));
        Assert.Null(transport.LastEvent);
    }

    [Fact]
    public async Task MissingComRadioIsRejected()
    {
        var transport = new FakeTransport { Com1Available = false };
        var adapter = new SimConnectGenericRadioAdapter(transport);
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            adapter.SetStandbyAsync(ComRadio.Com1, new RadioFrequency(121500)));
    }

    private sealed class FakeTransport : ISimConnectRadioTransport
    {
        public bool IsConnected => true;
        public string AircraftTitle => "ATCX Test Aircraft";
        public bool Com1Available { get; set; } = true;
        public bool Uses25Khz { get; set; } = true;
        public string? LastEvent { get; private set; }
        public uint LastData { get; private set; }
        public Task<SimConnectRadioSnapshot> ReadRadioSnapshotAsync(CancellationToken cancellationToken = default)
            => Task.FromResult(new SimConnectRadioSnapshot(118.000, 121.500, 122.800, 123.000,
                Com1Available, true, Uses25Khz, true));
        public Task SendKeyEventAsync(string eventName, uint data, CancellationToken cancellationToken = default)
        { LastEvent = eventName; LastData = data; return Task.CompletedTask; }
    }
}
