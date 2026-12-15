using System.Runtime.CompilerServices;
using System.Threading.Channels;
using ATCX.Core.Continuity;
using Xunit;

namespace ATCX.Core.Tests;

public sealed class AircraftAdapterCoordinatorTests
{
    private sealed class ChannelAdapter(string id, int priority) : IAircraftTelemetryAdapter
    {
        private readonly Channel<FlightSample> channel = Channel.CreateUnbounded<FlightSample>();
        public string Id { get; } = id;
        public string DisplayName => Id;
        public int Priority { get; } = priority;
        public IAsyncEnumerable<FlightSample> ReadAsync(CancellationToken cancellationToken) =>
            channel.Reader.ReadAllAsync(cancellationToken);
        public void Publish(FlightSample sample) => channel.Writer.TryWrite(sample);
        public void Fail(Exception error) => channel.Writer.TryComplete(error);
        public void Complete() => channel.Writer.TryComplete();
    }

    private static FlightSample Sample(DateTimeOffset at, double altitude = 8000) =>
        new(at, false, altitude, 500, 180);

    private static async Task WaitUntilAsync(Func<bool> condition)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(2));
        while (!condition())
        {
            timeout.Token.ThrowIfCancellationRequested();
            await Task.Delay(10, timeout.Token);
        }
    }

    [Fact]
    public async Task SelectsHighestPriorityFreshAdapterAndFallsBackWhenItFails()
    {
        var inputs = new FlightInputs();
        var primary = new ChannelAdapter("fenix", 100);
        var fallback = new ChannelAdapter("generic", 10);
        await using var coordinator = new AircraftAdapterCoordinator(
            inputs, [fallback, primary], pollInterval: TimeSpan.FromMilliseconds(10));
        await coordinator.StartAsync();

        var now = DateTimeOffset.UtcNow;
        fallback.Publish(Sample(now, 7900));
        primary.Publish(Sample(now, 8100));
        await WaitUntilAsync(() => coordinator.SelectedAdapterId == "fenix");
        Assert.Equal(TrackingMode.AircraftAdapter, inputs.Observe(DateTimeOffset.UtcNow).Mode);
        Assert.Equal(8100, inputs.Observe(DateTimeOffset.UtcNow).Sample!.AltitudeFeet);

        primary.Fail(new InvalidOperationException("FMS disconnected"));
        await WaitUntilAsync(() => coordinator.SelectedAdapterId == "generic");
        Assert.Equal(7900, inputs.Observe(DateTimeOffset.UtcNow).Sample!.AltitudeFeet);
        Assert.Contains("InvalidOperationException", coordinator.Health.Single(x => x.Id == "fenix").LastError);
    }

    private sealed class ManualFreshnessClock(DateTimeOffset start) : TimeProvider
    {
        private long ticks = start.UtcTicks;
        public override DateTimeOffset GetUtcNow() => new(Interlocked.Read(ref ticks), TimeSpan.Zero);
        public void Advance(TimeSpan elapsed) => Interlocked.Add(ref ticks, elapsed.Ticks);
    }

    [Fact]
    public async Task ExpiredAdapterSampleIsWithdrawnAndPilotReportFallbackRemainsAvailable()
    {
        var inputs = new FlightInputs();
        var adapter = new ChannelAdapter("generic", 1);
        var clock = new ManualFreshnessClock(DateTimeOffset.UtcNow);
        var freshness = TimeSpan.FromMilliseconds(100);
        await using var coordinator = new AircraftAdapterCoordinator(
            inputs, [adapter], freshness: freshness, pollInterval: TimeSpan.FromMilliseconds(10),
            timeProvider: clock);
        await coordinator.StartAsync();
        adapter.Publish(Sample(clock.GetUtcNow()));

        await WaitUntilAsync(() => coordinator.SelectedAdapterId == "generic");
        Assert.Equal(TrackingMode.AircraftAdapter, inputs.Observe(clock.GetUtcNow()).Mode);
        clock.Advance(freshness + TimeSpan.FromMilliseconds(1));
        await WaitUntilAsync(() => coordinator.SelectedAdapterId is null);
        Assert.Equal(TrackingMode.PilotReports, inputs.Observe(clock.GetUtcNow()).Mode);
    }

    [Fact]
    public async Task InvalidFramesAreIgnoredAndDoNotReplaceLastGoodSample()
    {
        var inputs = new FlightInputs();
        var adapter = new ChannelAdapter("generic", 1);
        await using var coordinator = new AircraftAdapterCoordinator(
            inputs, [adapter], pollInterval: TimeSpan.FromMilliseconds(10));
        await coordinator.StartAsync();
        var now = DateTimeOffset.UtcNow;
        adapter.Publish(Sample(now, 8200));
        await WaitUntilAsync(() => coordinator.SelectedAdapterId == "generic");
        adapter.Publish(Sample(now.AddSeconds(1)) with { GroundSpeedKnots = double.NaN });
        await Task.Delay(40);
        Assert.Equal(8200, inputs.Observe(DateTimeOffset.UtcNow).Sample!.AltitudeFeet);
    }

    [Fact]
    public async Task DuplicateIdsAndRestartAreRejected()
    {
        var inputs = new FlightInputs();
        var first = new ChannelAdapter("same", 1);
        var second = new ChannelAdapter("SAME", 2);
        Assert.Throws<ArgumentException>(() =>
            new AircraftAdapterCoordinator(inputs, [first, second]));

        await using var coordinator = new AircraftAdapterCoordinator(inputs, [first]);
        await coordinator.StartAsync();
        await Assert.ThrowsAsync<InvalidOperationException>(() => coordinator.StartAsync());
    }

    [Fact]
    public async Task DisposalWithdrawsAdapterSampleAndStopsReaders()
    {
        var inputs = new FlightInputs();
        var adapter = new ChannelAdapter("generic", 1);
        var coordinator = new AircraftAdapterCoordinator(inputs, [adapter],
            pollInterval: TimeSpan.FromMilliseconds(10));
        await coordinator.StartAsync();
        adapter.Publish(Sample(DateTimeOffset.UtcNow));
        await WaitUntilAsync(() => coordinator.SelectedAdapterId == "generic");
        await coordinator.DisposeAsync();

        Assert.Null(coordinator.SelectedAdapterId);
        Assert.Equal(TrackingMode.PilotReports, inputs.Observe(DateTimeOffset.UtcNow).Mode);
        await Assert.ThrowsAsync<ObjectDisposedException>(() => coordinator.StartAsync());
    }
}
