using System.Runtime.InteropServices;
using System.Threading.Channels;
using ATCX.Core.Continuity;
using ATCX.SimConnect.Windows;
using Xunit;

namespace ATCX.Core.Tests;

public class ModelReadOnlyTests
{
    [Theory]
    [InlineData("DEFAULT", AircraftFamily.Default)]
    [InlineData("FBW_A32NX", AircraftFamily.FbwA32Nx)]
    [InlineData("FENIX", AircraftFamily.Fenix)]
    [InlineData("PMDG", AircraftFamily.Pmdg)]
    [InlineData("A320", AircraftFamily.Unknown)]
    public async Task OnlyExplicitFbwRequestsOptionalPhase(string setting, AircraftFamily expected)
    {
        var api = new Recorder { Title = "FlyByWire A32NX" };
        var family = SimConnectNativeClient.ConfiguredFamily(setting);
        Assert.Equal(expected, family);
        await using var client = new SimConnectNativeClient(api) { Family = family };
        var result = new TaskCompletionSource<SimConnectNativeClient.SimConnectTelemetrySnapshot>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        client.TelemetryUpdated += (_, frame) => result.TrySetResult(frame);
        await client.StartAsync();
        var data = await result.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(9000, data.AltitudeFeet);
        Assert.Contains(("PLANE ALTITUDE", "feet", 4u), api.Definitions);
        var local = api.Definitions.Where(x => x.Name.StartsWith("L:", StringComparison.Ordinal)).ToArray();
        if (expected == AircraftFamily.FbwA32Nx)
        {
            Assert.Equal(("L:A32NX_FMGC_FLIGHT_PHASE", "number", 4u), Assert.Single(local));
            Assert.Equal(FbwFlightPhase.GoAround, data.FbwPhaseHint);
        }
        else
        {
            Assert.Empty(local);
            Assert.Null(data.FbwPhaseHint);
        }
    }

    [Fact]
    public async Task FbwRequestRejectionLeavesGenericTelemetryAvailable()
    {
        await using var client = new SimConnectNativeClient(new Recorder { RejectPhase = true })
            { Family = AircraftFamily.FbwA32Nx };
        var frame = new TaskCompletionSource<SimConnectNativeClient.SimConnectTelemetrySnapshot>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        client.TelemetryUpdated += (_, data) => frame.TrySetResult(data);
        await client.StartAsync();
        Assert.Null((await frame.Task.WaitAsync(TimeSpan.FromSeconds(5))).FbwPhaseHint);
        Assert.True(client.IsConnected);
        Assert.Null(SimConnectNativeClient.DecodeFbwPhase(double.NaN));
        Assert.Null(SimConnectNativeClient.DecodeFbwPhase(2.5));
        Assert.Null(SimConnectNativeClient.DecodeFbwPhase(8));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task NativeTitleAndGpsAreOptionalAndSeparateFromFmc(bool truncated)
    {
        var api = new Recorder { Title = "Fenix A320", TruncateGps = truncated };
        await using var client = new SimConnectNativeClient(api) { Family = AircraftFamily.Fenix };
        var frame = new TaskCompletionSource<SimConnectNativeClient.SimConnectTelemetrySnapshot>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        client.TelemetryUpdated += (_, data) => frame.TrySetResult(data);
        await client.StartAsync();
        var result = await frame.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal("FENIX", result.SelectedFamilyId);
        Assert.Contains(("TITLE", "NULL", 8u), api.Definitions);
        Assert.Contains(("GPS WP NEXT ID", "NULL", 6u), api.Definitions);
        Assert.Equal(9000, result.AltitudeFeet);
        Assert.Null(result.FbwPhaseHint);
        if (truncated) Assert.Null(result.Gps);
        else
        {
            Assert.Equal("TEST", result.Gps!.Next.Ident);
            Assert.Equal(2, result.Gps.Next.Longitude);
            Assert.Equal(3, result.Gps.WaypointCount);
        }
    }

    [Theory]
    [InlineData(101)]
    [InlineData(102)]
    public async Task ReloadWithSameTitleRejectsQueuedPrimaryTitleGpsAndPhase(int loadEvent)
    {
        var api = new Recorder { Title = "FlyByWire A32NX", Reload = loadEvent };
        await using var client = new SimConnectNativeClient(api) { Family = AircraftFamily.FbwA32Nx };
        var frames = Channel.CreateUnbounded<SimConnectNativeClient.SimConnectTelemetrySnapshot>();
        client.TelemetryUpdated += (_, frame) => frames.Writer.TryWrite(frame);
        await client.StartAsync();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var before = await frames.Reader.ReadAsync(timeout.Token);
        var after = await frames.Reader.ReadAsync(timeout.Token);
        Assert.NotNull(before.Gps);
        Assert.NotNull(before.FbwPhaseHint);
        Assert.True(after.Generation > before.Generation);
        Assert.Equal(9100, after.AltitudeFeet);
        Assert.Equal(before.AircraftTitle, after.AircraftTitle);
        Assert.Null(after.Gps);
        Assert.Null(after.FbwPhaseHint);
    }

    [Theory]
    [InlineData(null, false)]
    [InlineData("FlyByWire A32NX", true)]
    public async Task UnknownSourceKeepsBasicTelemetryOnly(string? title, bool rejectEvents)
    {
        var api = new Recorder { Title = title, RejectEvents = rejectEvents };
        await using var client = new SimConnectNativeClient(api) { Family = AircraftFamily.FbwA32Nx };
        var result = new TaskCompletionSource<SimConnectNativeClient.SimConnectTelemetrySnapshot>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        client.TelemetryUpdated += (_, frame) => result.TrySetResult(frame);
        await client.StartAsync();
        var sample = await result.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(9000, sample.AltitudeFeet);
        Assert.Null(sample.SelectedFamilyId);
        Assert.Null(sample.Gps);
        Assert.Null(sample.FbwPhaseHint);
    }

    private sealed class Recorder : ISimConnectNativeApi
    {
        public string? Title { get; init; }
        public bool TruncateGps { get; init; }
        public bool RejectPhase { get; init; }
        public List<(string Name, string Units, uint Type)> Definitions { get; } = new();
        public int Reload { get; init; }
        public bool RejectEvents { get; init; }
        private int dispatch;
        private int offset;

        public int SimConnect_Open(out IntPtr handle, string name, IntPtr window, uint msg, IntPtr evt, uint index)
        { handle = new IntPtr(7); return 0; }
        public int SimConnect_SubscribeToSystemEvent(IntPtr handle, uint eventId, string name) => RejectEvents ? -1 : 0;
        public int SimConnect_Close(IntPtr handle) => 0;
        public int SimConnect_AddToDataDefinition(IntPtr handle, uint id, string name,
            string units, uint type, float epsilon, uint datum)
        {
            Definitions.Add((name, units, type));
            return RejectPhase && id == 4 ? unchecked((int)0x80004005) : 0;
        }
        public int SimConnect_RequestDataOnSimObject(IntPtr handle, uint request, uint definition,
            uint obj, uint period, uint flags, uint origin, uint interval, uint limit)
        {
            if (definition == 1 && period != 0) offset = (int)request - 1;
            return 0;
        }
        public int SimConnect_RequestDataOnSimObjectType(IntPtr handle, uint request, uint definition,
            uint radius, uint type) => 0;
        public int SimConnect_CallDispatch(IntPtr handle, SimConnectDispatchProc callback, IntPtr context)
        {
            dispatch++;
            if (dispatch == 2 && Reload != 0)
            {
                var bytes = new byte[32];
                BitConverter.GetBytes(6).CopyTo(bytes, 8);
                BitConverter.GetBytes(Reload).CopyTo(bytes, 16);
                Deliver(bytes);
                return 0;
            }
            if (dispatch == 3 && Reload != 0)
            {
                Send(6, [], Title, 128, offset);
                Send(6, [], "OLD", 128);
                Send(5, [1, 3, 1, 2], "LATE", 32);
                Send(4, [2]);
                Send(1, [1, 2, 8000, 220, 70, 500, 0, 225]);
                Send(1, [1, 2, 9100, 220, 70, 500, 0, 225], delta: offset);
                return 0;
            }
            if (dispatch != 1) return 0;
            // Deliberately inject the FBW frame even for unselected families to check isolation.
            if (Title != null)
            {
                Send(6, [], Title, 128);
                Send(5, [1, 3, 1, 2], "TEST", TruncateGps ? 8 : 32);
            }
            if (!RejectPhase) Send(4, [6]);
            Send(1, [1, 2, 9000, 220, 70, 500, 0, 225]);
            return 0;

            void Send(int request, double[] fields, string? text = null, int capacity = 0, int delta = 0)
            {
                int size = 40 + fields.Length * sizeof(double) + capacity;
                var bytes = new byte[size];
                Buffer.BlockCopy(BitConverter.GetBytes(size), 0, bytes, 0, 4);
                Buffer.BlockCopy(BitConverter.GetBytes(8), 0, bytes, 8, 4);
                Buffer.BlockCopy(BitConverter.GetBytes(request + delta), 0, bytes, 12, 4);
                Buffer.BlockCopy(BitConverter.GetBytes(request), 0, bytes, 20, 4);
                var count = fields.Length + (text == null ? 0 : 1);
                Buffer.BlockCopy(BitConverter.GetBytes(count), 0, bytes, 36, 4);
                Buffer.BlockCopy(fields, 0, bytes, 40, fields.Length * sizeof(double));
                if (text != null) System.Text.Encoding.ASCII.GetBytes(text).CopyTo(bytes, size - capacity);
                Deliver(bytes);
            }

            void Deliver(byte[] bytes)
            {
                int size = bytes.Length;
                var ptr = Marshal.AllocHGlobal(size);
                try { Marshal.Copy(bytes, 0, ptr, size); callback(ptr, (uint)size, context); }
                finally { Marshal.FreeHGlobal(ptr); }
            }
        }
    }

    [Fact]
    public async Task OlderBackupAndReconnectedPrimaryUseSeparateTimelines()
    {
        var input = new FlightInputs();
        var preferred = new Source("model", 2);
        var backup = new Source("other", 1);
        await using var coordinator = new AircraftAdapterCoordinator(input, [preferred, backup],
            pollInterval: TimeSpan.FromMilliseconds(10), retryInterval: TimeSpan.FromMilliseconds(40));
        await coordinator.StartAsync();
        var now = DateTimeOffset.UtcNow;
        preferred.Send(new(now, false, 9000, 200, 180));
        backup.Send(new(now.AddSeconds(-1), false, 8000, 200, 180));
        await Until(() => coordinator.SelectedAdapterId == "model" && coordinator.Health.All(x => x.LastSampleAt != null));
        var first = input.Observe(DateTimeOffset.UtcNow);
        preferred.Fail();
        await Until(() => coordinator.SelectedAdapterId == "other");
        var second = input.Observe(DateTimeOffset.UtcNow);
        Assert.Equal(8000, second.Sample!.AltitudeFeet);
        Assert.NotEqual(first.SourceRevision, second.SourceRevision);
        preferred.Send(new(DateTimeOffset.UtcNow, false, 9100, 200, 180));
        await Until(() => coordinator.SelectedAdapterId == "model");
        var third = input.Observe(DateTimeOffset.UtcNow);
        Assert.Equal(9100, third.Sample!.AltitudeFeet);
        Assert.NotEqual(second.SourceRevision, third.SourceRevision);
        Assert.Null(coordinator.Health.First(x => x.Id == "model").LastError);
    }

    [Fact]
    public async Task StuckReaderCannotDelayOtherReadersOrHoldDisposal()
    {
        var input = new FlightInputs();
        var source = new Source("working", 1);
        var stuck = new Source("stuck", 10) { Block = true };
        using var cancellation = new CancellationTokenSource();
        await using var coordinator = new AircraftAdapterCoordinator(input, [stuck, source],
            pollInterval: TimeSpan.FromMilliseconds(10));
        try
        {
            await coordinator.StartAsync(cancellation.Token);
            source.Send(new(DateTimeOffset.UtcNow, true, 0, 0, 0));
            await Until(() => coordinator.SelectedAdapterId == "working" && stuck.Entered.Task.IsCompleted);
            cancellation.Cancel();
            await Until(() => coordinator.SelectedAdapterId is null);
            await Task.WhenAll(coordinator.DisposeAsync().AsTask(), coordinator.DisposeAsync().AsTask())
                .WaitAsync(TimeSpan.FromSeconds(2));
            Assert.Equal(TrackingMode.PilotReports, input.Observe(DateTimeOffset.UtcNow).Mode);
        }
        finally { stuck.Release.TrySetResult(); }
    }

    private static async Task Until(Func<bool> condition)
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(4));
        while (!condition()) await Task.Delay(10, deadline.Token);
    }

    private sealed class Source(string id, int priority) : IAircraftTelemetryAdapter
    {
        public string Id => id;
        public string DisplayName => id;
        public int Priority => priority;
        public bool Block { get; init; }
        public TaskCompletionSource Entered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private Channel<FlightSample> channel = Channel.CreateUnbounded<FlightSample>();
        public void Send(FlightSample sample) => channel.Writer.TryWrite(sample);
        public void Fail()
        {
            var previous = Interlocked.Exchange(ref channel, Channel.CreateUnbounded<FlightSample>());
            previous.Writer.TryComplete(new IOException("disconnect"));
        }
        public IAsyncEnumerable<FlightSample> ReadAsync(CancellationToken token)
        {
            Entered.TrySetResult();
            if (Block) Release.Task.Wait(TimeSpan.FromSeconds(10));
            return channel.Reader.ReadAllAsync(token);
        }
    }
}
