using System.Runtime.InteropServices;
using System.Text;
using ATCX.SimConnect.Windows;
using Xunit;

namespace ATCX.Core.Tests;

public class TrafficProNativeTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SimulatedBatchExcludesUserLateAndDamagedFramesAndSurvivesMissingModels(bool rejectModel)
    {
        var api = new Replay(rejectModel);
        await using var client = new SimConnectNativeClient(api);
        var result = new TaskCompletionSource<IReadOnlyList<SimConnectNativeClient.SimConnectTrafficSnapshot>>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        client.TrafficUpdated += (_, batch) => { if (batch.Count > 0) result.TrySetResult(batch); };
        await client.StartAsync();
        var rows = await result.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(2, rows.Count);
        Assert.Contains(("IS USER SIM", 4u), api.Fields);
        Assert.Contains(("ATC MODEL", 8u), api.Fields);
        var a = Assert.Single(rows, t => t.ObjectId == 7);
        Assert.Equal("SIM-7", a.TrackId);
        Assert.Equal("CCA1234", a.Callsign);
        Assert.Equal(rejectModel ? null : "A320", a.AircraftModel);
        Assert.Equal(-600, a.VerticalSpeedFpm);
        var b = Assert.Single(rows, t => t.ObjectId == 8);
        Assert.Equal(a.Callsign, b.Callsign);
        Assert.Null(b.AircraftModel);
        Assert.Contains(("AI TRAFFIC STATE", 6u), api.Fields);
        Assert.Equal("enroute", a.AiTrafficState);
        Assert.Null(b.AiTrafficState);
        Assert.True(client.IsConnected);
    }

    [Theory]
    [InlineData("", false)]
    [InlineData("unknown", false)]
    [InlineData("Waypoint", true)]
    [InlineData("taxi out", true)]
    public void OnlyDocumentedStatesSupplyEvidence(string state, bool expected) =>
        Assert.Equal(expected, SimConnectNativeClient.KnownAiState(state));

    [Fact]
    public async Task SameClientReloadRejectsLateEmptySweepAndRestartsTraffic()
    {
        var api = new Replay(false, reload: true);
        await using var client = new SimConnectNativeClient(api);
        var original = client.Generation;
        var seen = new System.Collections.Concurrent.ConcurrentQueue<int>();
        var ready = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        client.TrafficUpdated += (_, batch) =>
        {
            foreach (var sample in batch) seen.Enqueue((int)sample.ObjectId);
            if (batch.Count == 0) seen.Enqueue(-1);
            if (batch.Any(x => x.ObjectId == 21)) ready.TrySetResult();
        };
        await client.StartAsync();
        await ready.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.NotEqual(original, client.Generation);
        Assert.Equal(new[] { 21 }, seen.ToArray());
    }

    private sealed class Replay(bool rejectModel, bool reload = false) : ISimConnectNativeApi
    {
        private uint sweep;
        private uint identity, state;
        private bool sent;
        private uint stale;
        public List<(string, uint)> Fields { get; } = [];
        public int SimConnect_Open(out IntPtr handle, string name, IntPtr window, uint msg, IntPtr evt, uint index)
        { handle = new IntPtr(10); return 0; }
        public int SimConnect_Close(IntPtr handle) => 0;
        public int SimConnect_AddToDataDefinition(IntPtr handle, uint id, string name, string units, uint type,
            float epsilon, uint datum)
        {
            Fields.Add((name, type));
            return rejectModel && name == "ATC MODEL" ? unchecked((int)0x80004005) : 0;
        }
        public int SimConnect_RequestDataOnSimObject(IntPtr handle, uint request, uint definition, uint obj,
            uint period, uint flags, uint origin, uint interval, uint limit) => 0;
        public int SimConnect_RequestDataOnSimObjectType(IntPtr handle, uint request, uint definition,
            uint radius, uint type)
        {
            if (definition == 2) sweep = request;
            if (definition == 72) state = request;
            if (definition == 71) identity = request;
            return 0;
        }

        public int SimConnect_CallDispatch(IntPtr handle, SimConnectDispatchProc callback, IntPtr context)
        {
            if (sent) return 0;
            if (reload)
            {
                if (stale == 0)
                {
                    stale = sweep;
                    Send(stale, 19, 1, 2);
                    var load = new byte[24];
                    BitConverter.GetBytes(load.Length).CopyTo(load, 0);
                    BitConverter.GetBytes(6).CopyTo(load, 8);
                    BitConverter.GetBytes(102).CopyTo(load, 16);
                    var pinned = GCHandle.Alloc(load, GCHandleType.Pinned);
                    try { callback(pinned.AddrOfPinnedObject(), (uint)load.Length, context); }
                    finally { pinned.Free(); }
                    Send(stale, 0, 0, 0);
                    Send(stale, 20, 2, 2);
                }
                else if (sweep != stale)
                {
                    sent = true;
                    Send(stale, 0, 0, 0);
                    Send(sweep, 21, 1, 1);
                }
                return 0;
            }
            sent = true;
            if (identity != 0)
            {
                Send(identity, 7, 1, 2, model: "A320");
                Send(identity, 8, 2, 2, model: "OTHER", label: "WRONG");
            }
            Send(state, 7, 1, 2, model: "enroute");
            Send(state, 8, 2, 2, model: "landing", label: "OLD");
            Send(sweep - 3, 97, 1, 1);
            Send(sweep, 7, 1, 5);
            Send(sweep, 8, 2, 5);
            Send(sweep, 9, 3, 5, user: true);
            Send(sweep, 10, 4, 5, truncated: true);
            Send(sweep, 0, 5, 5);
            return 0;

            void Send(uint request, int id, int index, int total, bool user = false,
                bool truncated = false, string? model = null, string label = "CCA1234")
            {
                var bytes = new byte[model == null ? 128 : 200];
                void Put(int offset, int value) => BitConverter.GetBytes(value).CopyTo(bytes, offset);
                Put(0, bytes.Length);
                Put(8, 9);
                Put(12, (int)request);
                Put(16, id);
                Put(20, model == null ? 2 : request == state ? 72 : 71);
                Put(28, index);
                Put(32, total);
                if (model == null)
                {
                    double[] fields = [1, 1, 18000, 250, 90, -600, user ? 1 : 0];
                    Buffer.BlockCopy(fields, 0, bytes, 40, 56);
                    Encoding.ASCII.GetBytes(label).CopyTo(bytes, 96);
                }
                else
                {
                    Encoding.ASCII.GetBytes(label).CopyTo(bytes, 40);
                    Encoding.ASCII.GetBytes(model).CopyTo(bytes, 72);
                }
                var pin = GCHandle.Alloc(bytes, GCHandleType.Pinned);
                try { callback(pin.AddrOfPinnedObject(), truncated ? 52u : (uint)bytes.Length, context); }
                finally { pin.Free(); }
            }
        }
    }
}
