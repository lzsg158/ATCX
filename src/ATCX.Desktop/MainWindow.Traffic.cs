using ATCX.Core.Acc;
using ATCX.Core.Traffic;
using ATCX.SimConnect.Windows;

namespace ATCX.Desktop;

public partial class MainWindow
{
    // Keep registration and the native session private. The exposed view cannot
    // be downcast to a mutable TrafficPicture.
    private sealed class TrafficView(TrafficPicture picture) : ITrafficPicture
    {
        public TrafficSnapshot Read() => picture.Read();
    }

    private readonly TrafficPicture trafficPicture;
    private readonly TrafficRegistry trafficRegistry;
    public ITrafficPicture Traffic { get; }

    public bool UpdateTrafficEvidence(TrafficProvider provider, TrafficObservation observation, TrafficEvidence claim) =>
        trafficPicture.TryPublishEvidence(provider, observation, claim);

    public bool UpdateTrafficProvider(TrafficProvider provider, DateTimeOffset capturedAt, IReadOnlyList<TrafficSample> rows) =>
        trafficPicture.TryReplaceProvider(provider, capturedAt, rows);

    public bool UpdateTrafficEvidence(IReadOnlyList<TrafficEvidence> evidence) =>
        trafficPicture.ReplaceEvidence(evidence);

    public bool UpdateTrafficProvider(string provider, DateTimeOffset capturedAt, IReadOnlyList<TrafficSample> rows) =>
        trafficPicture.ReplaceProvider(provider, capturedAt, rows);

    private readonly CancellationTokenSource roomLifetime = new();

    private TrafficRunLog? runLog;

    private void StartRunLog()
    {
        if (Environment.GetEnvironmentVariable("ATCX_TRAFFIC_LOG") != "1") return;
        runLog = new TrafficRunLog(trafficPicture);
        var token = roomLifetime.Token;
        _ = Task.Run(async () =>
        {
            try
            {
                var directory = System.IO.Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ATCX", "TrafficLogs");
                await runLog.RecordAsync(directory, token);
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { }
            catch (Exception ex) when (ex is System.IO.IOException or UnauthorizedAccessException)
            {
                if (!token.IsCancellationRequested)
                    await Dispatcher.InvokeAsync(() => Status.Text = "交通记录无法写入，实时交通继续运行");
            }
        }, token);
    }

    private void StartMultiplayer()
    {
        var directory = Environment.GetEnvironmentVariable("ATCX_TRAFFIC_ROOM");
        if (string.IsNullOrWhiteSpace(directory)) return;
        var local = Environment.GetEnvironmentVariable("ATCX_TRAFFIC_PEER") ?? "";
        var peers = Environment.GetEnvironmentVariable("ATCX_TRAFFIC_PEERS") ?? "";
        bool share = Environment.GetEnvironmentVariable("ATCX_TRAFFIC_SHARE") == "1";
        var token = roomLifetime.Token;
        try
        {
            var room = new MultiplayerRoom(trafficRegistry, directory, local,
                peers.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries));
            _ = Task.Run(async () =>
            {
                var previous = -1;
                while (!token.IsCancellationRequested)
                {
                    int errors = await room.ExchangeAsync(share, token);
                    if (previous != errors && !token.IsCancellationRequested)
                        await Dispatcher.InvokeAsync(() => Status.Text = errors == 0
                            ? "多人交通共享已连接" : $"多人交通降级，{errors} 个共享读写异常");
                    previous = errors;
                    await Task.Delay(1000, token);
                }
            }, token);
        }
        catch (Exception ex) when (ex is ArgumentException or System.IO.IOException or NotSupportedException)
        { Status.Text = "多人交通配置无效，已停用共享"; }
    }

    private volatile TrafficPicture.SimConnectSession? trafficSession;

    private void DisconnectTraffic()
    {
        if (trafficSession != null) runLog?.SessionClosed();
        trafficSession?.Disconnect();
        trafficSession = null;
        radarWindow?.RefreshPicture();
    }

    private void BindTraffic(SimConnectNativeClient client)
    {
        // Never capture a replacement session for an already queued callback.
        // SourceChanged may be raised without changing the native client instance.
        var bound = trafficPicture.OpenSimConnectSession();
        trafficSession = bound;
        runLog?.SessionOpened();
        client.SourceChanged += (_, _) =>
        {
            var old = Volatile.Read(ref bound);
            var generation = client.Generation;
            old.Disconnect(); // Retire synchronously, also while the dispatcher is busy.
            Dispatcher.BeginInvoke(new Action(() =>
            {
                if (!ReferenceEquals(simConnectClient, client) || !ReferenceEquals(trafficSession, old) ||
                    !client.IsConnected || generation != client.Generation) return;
                runLog?.SessionClosed();
                var replacement = trafficPicture.OpenSimConnectSession();
                trafficSession = replacement;
                Volatile.Write(ref bound, replacement);
                runLog?.SessionOpened();
                radarWindow?.RefreshPicture();
            }));
        };

        client.StatusChanged += (_, state) =>
        {
            if (state != "Disconnected") return;
            Volatile.Read(ref bound).Disconnect();
            Dispatcher.BeginInvoke(new Action(() =>
            {
                if (ReferenceEquals(simConnectClient, client)) DisconnectTraffic();
            }));
        };

        void OnDispatcher(Action<TrafficPicture.SimConnectSession> apply)
        {
            var original = Volatile.Read(ref bound);
            var generation = client.Generation;
            Dispatcher.BeginInvoke(new Action(() =>
            {
                if (client.IsConnected && client.Generation == generation &&
                    ReferenceEquals(simConnectClient, client) && ReferenceEquals(trafficSession, original))
                    apply(original);
            }));
        }

        client.TrafficUpdated += (_, batch) =>
        {
            var capturedAt = DateTimeOffset.UtcNow;
            var complete = client.LastTrafficSweepComplete;
            OnDispatcher(session =>
            {
                var rows = new List<TrafficSample>(batch.Count);
                foreach (var item in batch)
                {
                    try
                    {
                        var track = SimConnectAccTrackAdapter.FromNearbyAircraft(item.ObjectId, item.Callsign,
                            item.LatitudeDegrees, item.LongitudeDegrees, item.AltitudeFeet, item.GroundSpeedKnots,
                            item.TrueHeadingDegrees, item.ReceivedAtUtc, item.VerticalSpeedFpm);
                        rows.Add(new(track, item.AircraftModel) { AiTrafficState = item.AiTrafficState });
                    }
                    catch (ArgumentException) { /* Reject only the damaged observation. */ }
                }
                runLog?.TrafficCallback();
                session.ReplaceNearby(capturedAt, rows, complete && rows.Count == batch.Count);
                flightWindow?.ObserveNearbyTraffic(trafficPicture.Read().RadarTracks.ToArray());
                radarWindow?.RefreshPicture();
                Status.Text = $"模拟器附近飞机批次收到 {rows.Count} 架，来源以雷达标记为准";
            });
        };

        client.TelemetryUpdated += (_, t) => OnDispatcher(session =>
        {
            if (!client.IsConnected || t.Generation != client.Generation ||
                (DateTimeOffset.UtcNow - t.ReceivedAtUtc).TotalSeconds is < 0 or > 5) return;
            try
            {
                var track = SimConnectAccTrackAdapter.FromOwnAircraft(t.LatitudeDegrees, t.LongitudeDegrees,
                    t.AltitudeFeet, t.IndicatedAirspeedKnots, t.TrueHeadingDegrees, t.ReceivedAtUtc,
                    string.IsNullOrWhiteSpace(t.AtcId) ? "OWN" : t.AtcId, t.VerticalSpeedFpm);
                runLog?.OwnCallback();
                session.PublishOwn(track with { GroundSpeedKnots = t.GroundSpeedKnots }, t.AircraftModel);
                radarWindow?.RefreshPicture();
            }
            catch (ArgumentOutOfRangeException)
            {
                Status.Text = "收到无效飞机位置，暂不绘制雷达目标。";
            }
        });
    }
}
