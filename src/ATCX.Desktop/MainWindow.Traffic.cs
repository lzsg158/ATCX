using ATCX.Core.Acc;
using ATCX.Core.Traffic;
using ATCX.SimConnect.Windows;

namespace ATCX.Desktop;

public partial class MainWindow
{
    private readonly TrafficPicture trafficPicture = new();
    public ITrafficPicture Traffic => trafficPicture;

    public void UpdateTrafficEvidence(IReadOnlyList<TrafficEvidence> evidence) =>
        trafficPicture.ReplaceEvidence(evidence);

    public void UpdateTrafficProvider(string provider, DateTimeOffset capturedAt, IReadOnlyList<TrafficSample> rows) =>
        trafficPicture.ReplaceProvider(provider, capturedAt, ATCX.Core.Continuity.JointTrafficIntake.IsolateExternalRows(rows));

    private readonly CancellationTokenSource roomLifetime = new();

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
            var room = new MultiplayerRoom(trafficPicture, directory, local,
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

    private TrafficPicture.SimConnectSession? trafficSession;

    private void DisconnectTraffic()
    {
        trafficSession?.Disconnect();
        trafficSession = null;
        radarWindow?.RefreshPicture();
    }

    private void BindTraffic(SimConnectNativeClient client)
    {
        var session = trafficPicture.OpenSimConnectSession();
        trafficSession = session;
        void OnDispatcher(Action apply) => Dispatcher.BeginInvoke(new Action(() =>
        {
            if (ReferenceEquals(simConnectClient, client) && ReferenceEquals(trafficSession, session)) apply();
        }));

        client.StatusChanged += (_, state) =>
        {
            if (state == "Disconnected") OnDispatcher(DisconnectTraffic);
        };

        client.TrafficUpdated += (_, batch) =>
        {
            var capturedAt = DateTimeOffset.UtcNow;
            OnDispatcher(() =>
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
                session.ReplaceNearby(capturedAt, rows);
                flightWindow?.ObserveNearbyTraffic(trafficPicture.Read().RadarTracks.ToArray());
                radarWindow?.RefreshPicture();
                Status.Text = $"模拟器附近飞机批次收到 {rows.Count} 架，来源以雷达标记为准";
            });
        };

        client.TelemetryUpdated += (_, t) => OnDispatcher(() =>
        {
            if (!client.IsConnected || t.Generation != client.Generation ||
                (DateTimeOffset.UtcNow - t.ReceivedAtUtc).TotalSeconds is < 0 or > 5) return;
            try
            {
                var track = SimConnectAccTrackAdapter.FromOwnAircraft(t.LatitudeDegrees, t.LongitudeDegrees,
                    t.AltitudeFeet, t.IndicatedAirspeedKnots, t.TrueHeadingDegrees, t.ReceivedAtUtc,
                    string.IsNullOrWhiteSpace(t.AtcId) ? "OWN" : t.AtcId, t.VerticalSpeedFpm);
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
