using System.Runtime.InteropServices;
using System.Threading.Channels;
using ATCX.SimConnect.Windows;
using Xunit;

namespace ATCX.Core.Tests;

// Synthetic native packets only. No simulator or external weather account involved.
public sealed class LocalAtmosphereTests
{
    private static readonly DateTimeOffset At = DateTimeOffset.UnixEpoch.AddDays(2);
    private static readonly double[] Fields = [1, 2, 8500, 22.45, -3.5, 286, 21.5];

    [Fact]
    public void DeliveryWindowIsNotRestampedOnReadOrAfterGenerationChange()
    {
        var sample = SimConnectNativeClient.DecodeAtmosphere(7, At, At.AddSeconds(2), Fields)!;
        Assert.Equal(At, sample.RequestedUtc);
        Assert.Equal(At.AddSeconds(2), sample.ReceivedUtc);
        Assert.True(sample.Fresh(7, At.AddSeconds(3)));
        Assert.False(sample.Fresh(7, At.AddSeconds(3.01)));
        Assert.False(sample.Fresh(7, At.AddSeconds(1)));
        Assert.False(sample.Fresh(8, At.AddSeconds(2)));
        Assert.Null(SimConnectNativeClient.DecodeAtmosphere(7, At, At.AddSeconds(2.01), Fields));
        Assert.Null(SimConnectNativeClient.DecodeAtmosphere(7, At, At.AddSeconds(-1), Fields));
        Assert.Null(SimConnectNativeClient.DecodeAtmosphere(0, At, At, Fields));
        Assert.Null(SimConnectNativeClient.DecodeAtmosphere(7, At, At, Fields[..6]));
    }

    [Theory]
    [InlineData(0, 91d)]
    [InlineData(1, -181d)]
    [InlineData(2, -2500d)]
    [InlineData(3, 0d)]
    [InlineData(4, 81d)]
    [InlineData(5, 361d)]
    [InlineData(6, -0.1d)]
    public void BadFieldInvalidatesTheWholeObservation(int index, double invalid)
    {
        foreach (var bad in new[] { invalid, double.NaN, double.PositiveInfinity })
        {
            var fields = Fields.ToArray();
            fields[index] = bad;
            Assert.Null(SimConnectNativeClient.DecodeAtmosphere(1, At, At, fields));
        }
    }

    [Fact]
    public async Task DispatchBindsOnePacketToCurrentAircraftAndRejectsLateResponses()
    {
        var api = new Native();
        await using var client = new SimConnectNativeClient(api);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        await client.StartAsync(timeout.Token);
        Assert.Equal(new[] { ("PLANE LATITUDE", "degrees"), ("PLANE LONGITUDE", "degrees"),
            ("PLANE ALTITUDE", "feet"), ("AMBIENT PRESSURE", "inHg"), ("AMBIENT TEMPERATURE", "celsius"),
            ("AMBIENT WIND DIRECTION", "degrees"), ("AMBIENT WIND VELOCITY", "knots") }, api.Fields);
        Assert.Null(client.ReadLocalAtmosphere());
        await api.Send(timeout.Token, Title(0), Primary(0));
        var first = await api.Requests.Reader.ReadAsync(timeout.Token);
        await api.Send(timeout.Token, Packet(first, 8, Fields));
        var measurement = Assert.IsType<LocalAtmosphere>(client.ReadLocalAtmosphere());
        Assert.Equal(client.Generation, measurement.Generation);
        Assert.Equal(8500, measurement.AltitudeFeet);
        Assert.Equal(22.45, measurement.PressureInHg);
        Assert.Equal(-3.5, measurement.TemperatureCelsius);
        Assert.Equal(286, measurement.WindDegreesTrue);
        Assert.Equal(21.5, measurement.WindKnots);

        // One-shot replay must not overwrite existing data.
        await api.Send(timeout.Token, Packet(first, 8, [1, 2, 8500, 22, 5, 100, 6]), Primary(0));
        Assert.Same(measurement, client.ReadLocalAtmosphere());
        var oldPending = await api.Requests.Reader.ReadAsync(timeout.Token);
        var reload = new byte[32];
        Put(reload, 8, 6);
        Put(reload, 16, 101);
        await api.Send(timeout.Token, reload);
        Assert.True(client.Generation > measurement.Generation);
        Assert.Null(client.ReadLocalAtmosphere());
        await api.Send(timeout.Token, Title(16), Primary(16));
        var current = await api.Requests.Reader.ReadAsync(timeout.Token);
        Assert.NotEqual(oldPending, current);
        await api.Send(timeout.Token, Packet(oldPending, 8, Fields));
        Assert.Null(client.ReadLocalAtmosphere());
        await api.Send(timeout.Token, Packet(current, 8, Fields));
        Assert.Equal(client.Generation, client.ReadLocalAtmosphere()!.Generation);
        await client.DisposeAsync();
        Assert.Null(client.ReadLocalAtmosphere());
    }

    [Theory]
    [InlineData(0, 95u)]
    [InlineData(16, 41u)]
    [InlineData(20, 1u)]
    [InlineData(24, 2u)]
    [InlineData(36, 6u)]
    public async Task MalformedPacketWithdrawsPreviousReadingAndConsumesPendingId(int offset, uint invalid)
    {
        var api = new Native();
        await using var client = new SimConnectNativeClient(api);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        await client.StartAsync(timeout.Token);
        await api.Send(timeout.Token, Title(0), Primary(0));
        var first = await api.Requests.Reader.ReadAsync(timeout.Token);
        await api.Send(timeout.Token, Packet(first, 8, Fields), Primary(0));
        Assert.NotNull(client.ReadLocalAtmosphere());
        var next = await api.Requests.Reader.ReadAsync(timeout.Token);
        var malformed = Packet(next, 8, Fields);
        Put(malformed, offset, invalid);
        await api.Send(timeout.Token, malformed, Packet(next, 8, Fields));
        Assert.Null(client.ReadLocalAtmosphere());
        Assert.True(client.IsConnected);
    }

    [Theory]
    [InlineData("registration")]
    [InlineData("request")]
    [InlineData("events")]
    public async Task MissingOptionalSupportNeverSuppressesPrimaryTelemetry(string failure)
    {
        var api = new Native(failure);
        await using var client = new SimConnectNativeClient(api);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        int count = 0;
        client.TelemetryUpdated += (_, _) => count++;
        await client.StartAsync(timeout.Token);
        await api.Send(timeout.Token, Title(0), Primary(0));
        await api.Send(timeout.Token, Primary(0));
        Assert.True(client.IsConnected);
        Assert.Equal(2, count);
        Assert.Null(client.ReadLocalAtmosphere());
        Assert.False(api.Requests.Reader.TryRead(out _));
    }

    private static byte[] Primary(uint offset) => Packet(offset + 1, 1, [1, 2, 8500, 180, 90, 0, 0, 210]);
    private static byte[] Title(uint offset)
    {
        var packet = Packet(offset + 6, 6, new double[16]);
        Put(packet, 36, 1);
        "Test aircraft"u8.CopyTo(packet.AsSpan(40));
        return packet;
    }

    private static byte[] Packet(uint request, uint definition, double[] values)
    {
        var packet = new byte[40 + values.Length * 8];
        Put(packet, 0, (uint)packet.Length);
        Put(packet, 8, 8);
        Put(packet, 12, request);
        Put(packet, 20, definition);
        Put(packet, 36, (uint)values.Length);
        Buffer.BlockCopy(values, 0, packet, 40, values.Length * 8);
        return packet;
    }

    private static void Put(byte[] packet, int offset, uint value) =>
        BitConverter.GetBytes(value).CopyTo(packet, offset);

    private sealed class Native(string? failure = null) : ISimConnectNativeApi
    {
        private readonly Channel<(byte[][] Data, TaskCompletionSource Complete)> queue =
            Channel.CreateUnbounded<(byte[][], TaskCompletionSource)>();
        public Channel<uint> Requests { get; } = Channel.CreateUnbounded<uint>();
        public List<(string, string)> Fields { get; } = [];

        public Task Send(CancellationToken token, params byte[][] data)
        {
            var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            queue.Writer.TryWrite((data, done));
            return done.Task.WaitAsync(token);
        }

        public int SimConnect_Open(out IntPtr h, string app, IntPtr window, uint msg, IntPtr evt, uint config)
        { h = new IntPtr(1); return 0; }
        public int SimConnect_SubscribeToSystemEvent(IntPtr h, uint id, string name) => failure == "events" ? -1 : 0;
        public int SimConnect_Close(IntPtr h) => 0;
        public int SimConnect_RequestDataOnSimObjectType(IntPtr h, uint request, uint definition,
            uint radius, uint type) => 0;
        public int SimConnect_AddToDataDefinition(IntPtr h, uint id, string name, string units,
            uint type, float epsilon, uint datum)
        {
            if (id != 8) return 0;
            if (failure == "registration" || type != 4 || datum != Fields.Count) return -1;
            Fields.Add((name, units));
            return 0;
        }
        public int SimConnect_RequestDataOnSimObject(IntPtr h, uint request, uint definition,
            uint obj, uint period, uint flags, uint origin, uint interval, uint limit)
        {
            if (definition != 8) return 0;
            if (failure == "request" || period != 1 || obj != 0 || flags != 0) return -1;
            Requests.Writer.TryWrite(request);
            return 0;
        }
        public int SimConnect_CallDispatch(IntPtr h, SimConnectDispatchProc dispatch, IntPtr ctx)
        {
            if (!queue.Reader.TryRead(out var item)) return 0;
            foreach (var bytes in item.Data)
            {
                var ptr = Marshal.AllocHGlobal(bytes.Length);
                try
                {
                    Marshal.Copy(bytes, 0, ptr, bytes.Length);
                    dispatch(ptr, (uint)bytes.Length, ctx);
                }
                finally { Marshal.FreeHGlobal(ptr); }
            }
            item.Complete.TrySetResult();
            return 0;
        }
    }
}
