using ATCX.Core.Radio;
using Xunit;

namespace ATCX.Core.Tests;

public class RadioTuningServiceTests
{
    [Theory]
    [InlineData("118.000", true)]
    [InlineData("136.990", true)]
    [InlineData("117.995", false)]
    [InlineData("137.000", false)]
    [InlineData("118.001", false)]
    [InlineData("abc", false)]
    public void ValidatesAviationFrequencyLabels(string value, bool expected)
        => Assert.Equal(expected, RadioFrequency.TryParse(value, out _));

    [Fact]
    public async Task ManualTuneSetsStandbyButDoesNotChangeActive()
    {
        var adapter = new FakeRadioAdapter();
        var service = new RadioTuningService(adapter);
        var result = await service.TuneManualAsync(ComRadio.Com1, "121.500");
        Assert.Equal(RadioOperationStatus.Succeeded, result.Status);
        Assert.Equal(121500, result.State!.Com1Standby!.Kilohertz);
        Assert.Equal(118000, result.State.Com1Active!.Kilohertz);
        Assert.Equal(0, adapter.SwapCount);
    }

    [Fact]
    public async Task AutomaticHandoverRequiresExplicitEnableAndConfirmation()
    {
        var adapter = new FakeRadioAdapter();
        var service = new RadioTuningService(adapter);
        var result = await service.ApplyHandoverAsync(ComRadio.Com1, "124.850",
            automaticSwitchEnabled: true, userConfirmed: false);
        Assert.Equal(RadioOperationStatus.RequiresConfirmation, result.Status);
        Assert.Equal(0, adapter.SwapCount);
    }

    [Fact]
    public async Task ConfirmedAutomaticHandoverSwapsAndVerifiesReadback()
    {
        var adapter = new FakeRadioAdapter();
        var service = new RadioTuningService(adapter);
        var result = await service.ApplyHandoverAsync(ComRadio.Com2, "124.850",
            automaticSwitchEnabled: true, userConfirmed: true);
        Assert.Equal(RadioOperationStatus.Succeeded, result.Status);
        Assert.Equal(124850, result.State!.Com2Active!.Kilohertz);
        Assert.Equal(1, adapter.SwapCount);
    }

    [Fact]
    public async Task UnsupportedAircraftNeverReceivesWriteCommand()
    {
        var adapter = new FakeRadioAdapter { Supported = false };
        var result = await new RadioTuningService(adapter).TuneManualAsync(ComRadio.Com1, "121.500");
        Assert.Equal(RadioOperationStatus.Unsupported, result.Status);
        Assert.Equal(0, adapter.WriteCount);
    }

    private sealed class FakeRadioAdapter : IAircraftRadioAdapter
    {
        public bool Supported { get; set; } = true;
        public int SwapCount { get; private set; }
        public int WriteCount { get; private set; }
        private RadioFrequency com1Active = new(118000), com1Standby = new(121900);
        private RadioFrequency com2Active = new(122800), com2Standby = new(123450);
        public RadioAdapterKind Kind => Supported ? RadioAdapterKind.SimConnectGeneric : RadioAdapterKind.Unsupported;

        public Task<RadioState> ReadStateAsync(CancellationToken cancellationToken = default)
            => Task.FromResult(new RadioState(true, "Test Aircraft", com1Active, com1Standby,
                com2Active, com2Standby, Supported, Supported, Kind));

        public Task SetStandbyAsync(ComRadio radio, RadioFrequency frequency, CancellationToken cancellationToken = default)
        {
            WriteCount++;
            if (radio == ComRadio.Com1) com1Standby = frequency; else com2Standby = frequency;
            return Task.CompletedTask;
        }

        public Task SwapActiveStandbyAsync(ComRadio radio, CancellationToken cancellationToken = default)
        {
            SwapCount++;
            if (radio == ComRadio.Com1) (com1Active, com1Standby) = (com1Standby, com1Active);
            else (com2Active, com2Standby) = (com2Standby, com2Active);
            return Task.CompletedTask;
        }
    }
}
