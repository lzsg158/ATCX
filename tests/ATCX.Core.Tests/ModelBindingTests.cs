using System.Threading.Channels;
using ATCX.Core.Continuity;
using ATCX.SimConnect.Windows;
using Xunit;

namespace ATCX.Core.Tests;

public class ModelBindingTests
{
    [Theory]
    [InlineData("FlyByWire A32NX", "FBW_A32NX")]
    [InlineData("Fenix A320-200", "FENIX")]
    [InlineData("PMDG 737", "PMDG")]
    [InlineData("PMDG Fenix A320", null)]
    [InlineData("A320", null)]
    [InlineData(null, null)]
    public void TitleAndExplicitSettingMustAgree(string? title, string? expected)
    {
        var detected = SimConnectNativeClient.DetectFamily(title);
        var configured = SimConnectNativeClient.ConfiguredFamily(expected);
        Assert.Equal(expected, SimConnectNativeClient.SelectFamily(configured, detected));
        Assert.Null(SimConnectNativeClient.SelectFamily(AircraftFamily.Default, detected));
        if (expected is null) Assert.Equal(AircraftFamily.Unknown, detected);
    }

    private sealed class Adapter(string id, string? family, int priority) : IAircraftTelemetryAdapter
    {
        public string Id => id;
        public string DisplayName => id;
        public string? RequiredFamilyId => family;
        public int Priority => priority;
        private readonly Channel<FlightSample> data = Channel.CreateUnbounded<FlightSample>();
        public IAsyncEnumerable<FlightSample> ReadAsync(CancellationToken token) => data.Reader.ReadAllAsync(token);
        public void Send(DateTimeOffset at) => data.Writer.TryWrite(new(at, false, 3000, 300, 200));
    }

    [Fact]
    public async Task SwitchDisconnectAndLateFramesDoNotBorrowAnotherModel()
    {
        var mailbox = new FlightInputs();
        var a = new Adapter("a", "FENIX", 10);
        var b = new Adapter("b", "PMDG", 50);
        var fallback = new Adapter("generic", null, 1);
        await using var coordinator = new AircraftAdapterCoordinator(mailbox,[a,b,fallback],
            pollInterval: TimeSpan.FromMilliseconds(10));
        await coordinator.StartAsync();
        async Task Selected(string id)
        {
            using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(3));
            while (coordinator.SelectedAdapterId != id) await Task.Delay(10, stop.Token);
        }
        var start = DateTimeOffset.UtcNow;
        coordinator.ObserveModel("FENIX", "Fenix A320", start);
        a.Send(start);
        b.Send(start);
        fallback.Send(start);
        await Selected("a");
        var old = mailbox.Observe(DateTimeOffset.UtcNow);
        coordinator.ObserveModel("PMDG", "PMDG 737", DateTimeOffset.UtcNow);
        coordinator.ObserveModel("FENIX", "Fenix A320", start);
        b.Send(start);
        await Selected("generic");
        b.Send(DateTimeOffset.UtcNow);
        await Selected("b");
        coordinator.ObserveModel(null, null, DateTimeOffset.UtcNow);
        await Selected("generic");
        coordinator.ObserveModel("FENIX", "Fenix A320", DateTimeOffset.UtcNow);
        a.Send(DateTimeOffset.UtcNow);
        await Selected("a");
        Assert.NotEqual(old.SourceRevision, mailbox.Observe(DateTimeOffset.UtcNow).SourceRevision);
    }
}
