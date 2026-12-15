using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using ATCX.Core.Acc;
using ATCX.Core.Traffic;

namespace ATCX.Desktop;

public partial class RadarWindow : Window
{
    private readonly Dictionary<string, AccRadarTrack> tracks = new(StringComparer.OrdinalIgnoreCase);
    private IReadOnlyList<GeoPoint> routePath = [];
    private double rangeNm = 80;
    private AccRadarAutomationMonitor? automationMonitor = new(new AccSectorDirectory([]));
    private bool hasSweep;
    private AccRouteTracker? routeTracker;
    private string? ownAircraftAssignedRoute;
    private readonly Dictionary<string, string> sectorByTrack = new(StringComparer.OrdinalIgnoreCase);
    private IReadOnlyList<ConflictAlert> conflictAlerts = [];

    private readonly System.Windows.Threading.DispatcherTimer expiry = new() { Interval = TimeSpan.FromSeconds(1) };
    private readonly TrafficPicture picture;
    private readonly Dictionary<string, string> models = new(StringComparer.OrdinalIgnoreCase);
    private IReadOnlyList<TrafficTarget> rendered = [];
    private bool usePicture;

    public RadarWindow() : this(new TrafficPicture()) { }

    public RadarWindow(TrafficPicture picture)
    {
        this.picture = picture;
        InitializeComponent();
        expiry.Tick += (_, _) => ExpireTracks();
        Closed += (_, _) => expiry.Stop();
        expiry.Start();
        RefreshPicture();
        DrawRadar();
    }

    public void ConfigureAutomation(AccSectorDirectory sectors, AccConflictDetector? detector = null)
    {
        automationMonitor = new AccRadarAutomationMonitor(sectors, detector);
        EvaluateAutomation();
    }

    public void ConfigureRoutes(SimulatedRouteDirectory routes)
    {
        routeTracker = new AccRouteTracker(routes ?? throw new ArgumentNullException(nameof(routes)));
        ownAircraftAssignedRoute = null;
        RouteStatusText.Text = "未分配航路";
    }

    public bool AssignRouteToOwnAircraft(string airwayIdent)
    {
        if (routeTracker is null)
        {
            RouteStatusText.Text = "尚未加载模拟航路数据库";
            return false;
        }
        if (string.IsNullOrWhiteSpace(airwayIdent))
            return false;

        ownAircraftAssignedRoute = airwayIdent.Trim();
        EvaluateRouteTracking();
        return true;
    }

    private void EvaluateRouteTracking()
    {
        if (routeTracker is null || string.IsNullOrWhiteSpace(ownAircraftAssignedRoute))
        {
            RouteStatusText.Text = "未分配航路";
            return;
        }

        var own = tracks.Values.FirstOrDefault(x => x.Source == AccTrafficSource.OwnAircraft);
        if (own is null)
        {
            RouteStatusText.Text = $"已分配 {ownAircraftAssignedRoute} · 等待本机轨迹";
            return;
        }

        var result = routeTracker.Track(new AccAircraftTrack(
            own.Callsign, own.Position, own.AltitudeFeet,
            own.GroundSpeedKnots ?? own.IndicatedAirspeedKnots,
            own.TrackDegrees, ownAircraftAssignedRoute));
        RouteStatusText.Text = result.Status == "Route unavailable"
            ? $"航路不可用 · {ownAircraftAssignedRoute}"
            : result.IsDeviating
                ? $"偏航 {result.CrossTrackDistanceNm:F1} NM · {result.ProgressPercent:F0}%"
                : $"{ownAircraftAssignedRoute} · {result.ProgressPercent:F0}% · 下一点 {result.NextFixIdent}";
        RouteStatusText.Foreground = result.IsDeviating
            ? new SolidColorBrush(Color.FromRgb(248, 113, 113))
            : new SolidColorBrush(Color.FromRgb(134, 239, 172));
    }

    public void UpdateOwnAircraft(AccRadarTrack track)
    {
        picture.PublishOwn(track);
        RefreshPicture();
    }

    private void ShowOwnTrack(AccRadarTrack track)
    {
        ConnectionStatus.Text = "● MSFS 用户飞机已接入";
        ConnectionStatus.Foreground = new SolidColorBrush(Color.FromRgb(52, 211, 153));
        CallsignText.Text = track.Callsign;
        AltitudeText.Text = $"{track.AltitudeFeet:N0} ft";
        SpeedText.Text = track.GroundSpeedKnots is double groundSpeed
            ? $"{groundSpeed:N0} GS kt"
            : $"{track.IndicatedAirspeedKnots:N0} IAS kt";
        HeadingText.Text = $"{track.TrackDegrees:000}°";
        PositionText.Text = $"{track.Position.Latitude:F3}, {track.Position.Longitude:F3}";
    }

    public void UpdateNearbyAircraft(IReadOnlyList<AccRadarTrack> snapshot)
    {
        picture.ReplaceNearby(DateTimeOffset.UtcNow, snapshot.Select(t => new TrafficSample(t)).ToArray());
        RefreshPicture();
    }

    // A display does not register sources or validate observations.
    public bool UpdateTrafficEvidence(IReadOnlyList<TrafficEvidence> evidence) =>
        picture.ReplaceEvidence(evidence);

    public void ResetSimulatorTracks()
    {
        picture.Reset();
        RefreshPicture();
    }

    internal void RefreshPicture()
    {
        var snapshot = picture.Read();
        if (usePicture && hasSweep == (snapshot.HasRecentSweep && snapshot.MissingPeers == 0) && rendered.Count == snapshot.Targets.Count &&
            rendered.Zip(snapshot.Targets).All(pair => pair.First.Track == pair.Second.Track &&
                pair.First.AircraftModel == pair.Second.AircraftModel && pair.First.MotionSuspect == pair.Second.MotionSuspect)) return;
        usePicture = true;
        rendered = snapshot.Targets;
        hasSweep = snapshot.HasRecentSweep && snapshot.MissingPeers == 0;
        var hadOwn = tracks.Values.Any(t => t.Source == AccTrafficSource.OwnAircraft);
        foreach (var t in tracks.Values.Where(t => t.Source != AccTrafficSource.TrainingTarget).ToArray())
            tracks.Remove(t.TrackId);
        models.Clear();
        foreach (var target in rendered)
        {
            var t = target.Track;
            tracks[t.TrackId] = t;
            if (!string.IsNullOrWhiteSpace(target.AircraftModel)) models[t.TrackId] = target.AircraftModel;
            if (t.Source == AccTrafficSource.OwnAircraft) ShowOwnTrack(t);
        }
        if (hadOwn && !rendered.Any(x => x.Track.Source == AccTrafficSource.OwnAircraft)) ClearOwnTrack();
        RefreshTraffic();
    }

    private void ClearOwnTrack()
    {
        foreach (var own in tracks.Values.Where(x => x.Source == AccTrafficSource.OwnAircraft).ToArray())
            tracks.Remove(own.TrackId);
        ConnectionStatus.Text = "本机遥测已失效";
        ConnectionStatus.Foreground = Brushes.Gold;
        CallsignText.Text = AltitudeText.Text = SpeedText.Text = HeadingText.Text = PositionText.Text = "—";
        EvaluateRouteTracking();
    }

    private void ExpireTracks()
    {
        if (usePicture)
        {
            RefreshPicture();
            if (automationMonitor?.Resolution is { Status: AccResolutionStatus.CandidateForReview } review &&
                !automationMonitor.IsCurrentForReview(review, DateTimeOffset.UtcNow))
                EvaluateAutomation();
            return;
        }
        var now = DateTimeOffset.UtcNow;
        var stale = tracks.Values.Where(t => t.Source != AccTrafficSource.TrainingTarget &&
            !TrafficAttribution.Fresh(t.UpdatedAtUtc, now)).ToArray();
        if (stale.Any(t => t.Source == AccTrafficSource.OwnAircraft)) ClearOwnTrack();
        if (stale.Length == 0)
        {
            // Stationary training markers may stay drawn, but a review must expire.
            if (automationMonitor?.Resolution is { Status: AccResolutionStatus.CandidateForReview } review &&
                !automationMonitor.IsCurrentForReview(review, now))
                EvaluateAutomation();
            return;
        }
        foreach (var track in stale) tracks.Remove(track.TrackId);
        RefreshTraffic();
    }

    public void UpdateTrafficTracks(IEnumerable<AccRadarTrack> updatedTracks)
    {
        ArgumentNullException.ThrowIfNull(updatedTracks);
        usePicture = false;
        models.Clear();
        foreach (var key in tracks.Where(x => x.Value.Source is AccTrafficSource.AiAircraft or AccTrafficSource.MultiplayerAircraft or AccTrafficSource.UnclassifiedAircraft).Select(x => x.Key).ToArray())
            tracks.Remove(key);
        var now = DateTimeOffset.UtcNow;
        foreach (var track in updatedTracks)
            if (track.Source == AccTrafficSource.TrainingTarget || TrafficAttribution.Fresh(track.UpdatedAtUtc, now))
                tracks[track.TrackId] = track;
        RefreshTraffic();
    }

    private void RefreshTraffic()
    {
        int Count(AccTrafficSource source) => tracks.Values.Count(t => t.Source == source);
        TrafficSources.Text = $"AI {Count(AccTrafficSource.AiAircraft)} · 多人 {Count(AccTrafficSource.MultiplayerAircraft)} · 未确认 {Count(AccTrafficSource.UnclassifiedAircraft)}";
        TrafficCountText.Text = $"{tracks.Count} TARGET{(tracks.Count == 1 ? "" : "S")}";
        EvaluateAutomation();
        DrawRadar();
    }

    public void SetRoutePath(IEnumerable<GeoPoint> points, string status = "模拟航路")
    {
        ArgumentNullException.ThrowIfNull(points);
        routePath = points.ToArray();
        RouteStatusText.Text = status;
        DrawRadar();
    }

    public void SetRange(double nauticalMiles)
    {
        if (!double.IsFinite(nauticalMiles) || nauticalMiles is < 10 or > 250)
            throw new ArgumentOutOfRangeException(nameof(nauticalMiles));
        rangeNm = nauticalMiles;
        DrawRadar();
    }


    private void EvaluateAutomation()
    {
        sectorByTrack.Clear();
        if (automationMonitor is null)
        {
            conflictAlerts = [];
            AutomationText.Text = "尚未加载模拟扇区数据";
            ControlAdvisoryText.Text = "冲突建议暂停：未配置模拟扇区。";
            return;
        }

        var instant = DateTimeOffset.UtcNow;
        var own = tracks.Values.FirstOrDefault(t => t.Source == AccTrafficSource.OwnAircraft);
        var eligible = rendered.Where(t => SeatTraffic.Eligible(t, instant)).Select(t => t.Track.TrackId)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        var orderedTracks = tracks.Values.Where(t => usePicture
                ? eligible.Contains(t.TrackId) || t.Source == AccTrafficSource.TrainingTarget
                : t.Source == AccTrafficSource.TrainingTarget)
            .OrderBy(t => t.Source == AccTrafficSource.OwnAircraft ? -1 :
                own == null ? 0 : AccConflictDetector.DistanceNm(own.Position, t.Position))
            .Take(SeatTraffic.MaxPredictionTracks).ToArray();
        var degraded = usePicture && (!hasSweep || own == null || tracks.Count != orderedTracks.Length);
        // A native sweep is not an independent full-coverage authorization.
        var snapshot = automationMonitor.Evaluate(orderedTracks, instant, coverage: null);
        for (var i = 0; i < snapshot.Assignments.Count && i < orderedTracks.Length; i++)
        {
            var assignment = snapshot.Assignments[i];
            if (assignment.SectorId is not null)
                sectorByTrack[orderedTracks[i].TrackId] = assignment.SectorId;
        }
        conflictAlerts = snapshot.ConflictEvents?.Where(x => x.Phase != AccConflictPhase.Cleared)
            .Select(x => x.Latest).ToArray() ?? snapshot.Conflicts;
        var information = conflictAlerts.Count(x => x.Level == AccAlertLevel.Information);
        var emergency = conflictAlerts.Count(x => x.Level == AccAlertLevel.Emergency);
        var warnings = conflictAlerts.Count(x => x.Level == AccAlertLevel.Warning);
        var cautions = conflictAlerts.Count(x => x.Level == AccAlertLevel.Caution);
        var handoffs = snapshot.HandoffWorkflows ?? [];
        var pending = handoffs.Count(x => x.Status == AccHandoffStatus.Pending);
        AutomationText.Text = $"扇区归属 {snapshot.Assignments.Count(x => x.SectorId is not null)}/{tracks.Count} · 移交建议 {snapshot.Handoffs.Count}";
        ConflictStatusText.Text = $"冲突：紧急 {emergency} · 警告 {warnings} · 注意 {cautions} · 信息 {information}";
        if (degraded) ConflictStatusText.Text += " · 降级，仅显示可信局部交通";
        ConflictStatusText.Foreground = emergency > 0 || warnings > 0
            ? new SolidColorBrush(Color.FromRgb(248, 113, 113))
            : cautions > 0 || degraded ? new SolidColorBrush(Color.FromRgb(251, 191, 36))
            : new SolidColorBrush(Color.FromRgb(134, 239, 172));
        HandoffStatusText.Text = pending == 0 ? "移交：无待处理项目" :
            "待移交：" + string.Join("；", handoffs.Where(x => x.Status == AccHandoffStatus.Pending)
                .Select(x => $"{x.Callsign} #{x.TrackId} → {x.ToSectorId} ({x.Frequency})").Take(3));
        EvaluateRouteTracking();
        if (degraded)
        {
            ControlAdvisoryText.Text = "冲突建议暂停：覆盖未核实，请人工复核。";
            return;
        }
        var review = automationMonitor.Resolution;
        ControlAdvisoryText.Text = review is null ||
            (review.Status == AccResolutionStatus.CandidateForReview && !automationMonitor.IsCurrentForReview(review, DateTimeOffset.UtcNow))
            ? "冲突建议暂停：等待新的交通快照。" : review.Prompt;
        if (snapshot.ControlAdvisories is { Count: > 0 } advisories)
            ControlAdvisoryText.Text += " 区域人工复核：" +
                string.Join("；", advisories.Take(2).Select(x => $"{x.CallsignA}/{x.CallsignB}"));
    }

    private void RadarCanvasSizeChanged(object sender, SizeChangedEventArgs e) => DrawRadar();

    private void DrawRadar()
    {
        if (RadarCanvas is null) return;
        RadarCanvas.Children.Clear();
        var width = RadarCanvas.ActualWidth;
        var height = RadarCanvas.ActualHeight;
        if (width < 20 || height < 20) return;

        var centerTrack = tracks.Values.FirstOrDefault(x => x.Source == AccTrafficSource.OwnAircraft)
                          ?? tracks.Values.FirstOrDefault();
        var center = centerTrack?.Position ?? new GeoPoint(0, 0);
        var projection = new AccRadarProjection(center);
        var centerX = width / 2;
        var centerY = height / 2;
        var radius = Math.Min(width, height) * 0.39;
        var gridBrush = new SolidColorBrush(Color.FromRgb(32, 66, 88));
        var ringValues = new[] { rangeNm / 4, rangeNm / 2, rangeNm * 0.75, rangeNm };

        foreach (var nm in ringValues)
        {
            var size = radius * 2 * nm / rangeNm;
            var ring = new System.Windows.Shapes.Ellipse
            {
                Width = size, Height = size, Stroke = gridBrush, StrokeThickness = 1,
                StrokeDashArray = new DoubleCollection { 3, 5 }
            };
            RadarCanvas.Children.Add(ring);
            Canvas.SetLeft(ring, centerX - size / 2);
            Canvas.SetTop(ring, centerY - size / 2);
            AddText($"{nm:0} NM", centerX + 5, centerY - size / 2 - 11, "#68849C");
        }

        AddLine(0, centerY, width, centerY, gridBrush);
        AddLine(centerX, 0, centerX, height, gridBrush);
        AddText("N", centerX - 4, centerY - radius - 20, "#67E8F9");
        AddText($"CENTER {center.Latitude:F3} / {center.Longitude:F3} · RANGE {rangeNm:0} NM", 14, height - 24, "#91A5BD");

        if (routePath.Count >= 2)
        {
            var routePen = new SolidColorBrush(Color.FromRgb(250, 204, 21));
            for (var i = 1; i < routePath.Count; i++)
            {
                var a = ToCanvas(projection.Project(routePath[i - 1]), centerX, centerY, radius);
                var b = ToCanvas(projection.Project(routePath[i]), centerX, centerY, radius);
                AddLine(a.X, a.Y, b.X, b.Y, routePen, 2);
            }
        }

        foreach (var alert in conflictAlerts.OrderByDescending(x => x.Level).Take(32))
        {
            if (alert.TrackIdA is null || alert.TrackIdB is null ||
                !tracks.TryGetValue(alert.TrackIdA, out var a) || !tracks.TryGetValue(alert.TrackIdB, out var b)) continue;
            var pa = ToCanvas(projection.Project(a.Position), centerX, centerY, radius);
            var pb = ToCanvas(projection.Project(b.Position), centerX, centerY, radius);
            var alertBrush = alert.Level == AccAlertLevel.Emergency
                ? new SolidColorBrush(Color.FromRgb(220, 38, 38))
                : alert.Level == AccAlertLevel.Warning
                    ? new SolidColorBrush(Color.FromRgb(248, 113, 113))
                    : new SolidColorBrush(Color.FromRgb(251, 191, 36));
            AddLine(pa.X, pa.Y, pb.X, pb.Y, alertBrush, 2);
            var cpaText = alert.VerticalOverlap is { } risk && risk.TimeMinutes != alert.TimeToClosestPointMinutes
                ? $"垂直交叉 {risk.HorizontalNm:F1}NM/{risk.TimeMinutes:F1}MIN · V {risk.VerticalFeet:F0}FT"
                : alert.TimeToClosestPointMinutes is double cpaMinutes && alert.PredictedHorizontalNm is double cpaDistance
                ? $"CPA {cpaDistance:F1}NM/{cpaMinutes:F1}MIN · V {alert.PredictedVerticalFeet ?? alert.VerticalFeet:F0}FT"
                : $"{alert.HorizontalNm:F1}NM/{alert.VerticalFeet:F0}FT";
            AddText($"{alert.Level.ToString().ToUpperInvariant()} {cpaText}", (pa.X + pb.X) / 2, (pa.Y + pb.Y) / 2 - 14, alert.Level == AccAlertLevel.Emergency ? "#DC2626" : alert.Level == AccAlertLevel.Warning ? "#F87171" : "#FBBF24");
        }

        foreach (var track in tracks.Values)
        {
            var offset = projection.Project(track.Position);
            var point = ToCanvas(offset, centerX, centerY, radius);
            if (Math.Abs(offset.EastNm) > rangeNm || Math.Abs(offset.NorthNm) > rangeNm) continue;
            var isOwn = track.Source == AccTrafficSource.OwnAircraft;
            var marker = new System.Windows.Shapes.Polygon
            {
                Points = new PointCollection { new(0, -11), new(7, 9), new(0, 5), new(-7, 9) },
                Fill = new SolidColorBrush(isOwn ? Color.FromRgb(103, 232, 249) : Color.FromRgb(74, 222, 128)),
                Stroke = Brushes.White,
                StrokeThickness = 1,
                RenderTransform = new RotateTransform(track.TrackDegrees)
            };
            RadarCanvas.Children.Add(marker);
            Canvas.SetLeft(marker, point.X);
            Canvas.SetTop(marker, point.Y);
            var sectorLabel = sectorByTrack.TryGetValue(track.TrackId, out var sectorId) ? $" [{sectorId}]" : "";
            var origin = track.Source switch
            {
                AccTrafficSource.UnclassifiedAircraft => "?",
                AccTrafficSource.MultiplayerAircraft => "MP",
                AccTrafficSource.AiAircraft => "AI",
                AccTrafficSource.TrainingTarget => "TRAIN",
                _ => "OWN"
            };
            var model = models.TryGetValue(track.TrackId, out var name) ? $" · {name}" : "";
            AddText($"{track.Callsign} {origin} #{track.TrackId}{model}" + sectorLabel, point.X + 12, point.Y - 8, isOwn ? "#67E8F9" : "#86EFAC");
            var speed = track.GroundSpeedKnots ?? track.IndicatedAirspeedKnots;
            var rate = track.VerticalSpeedFpm is double vs && double.IsFinite(vs) ? $"{vs:+0;-0;0}" : "—";
            AddText($"{track.AltitudeFeet / 100:000} · {speed:000} · V/S {rate}", point.X + 12, point.Y + 5, "#E5EDF7");
        }
    }

    private void AcceptHandoff(object sender, RoutedEventArgs e) => SetHandoffStatus(AccHandoffStatus.Accepted);
    private void CompleteHandoff(object sender, RoutedEventArgs e) => SetHandoffStatus(AccHandoffStatus.Completed);
    private void RejectHandoff(object sender, RoutedEventArgs e) => SetHandoffStatus(AccHandoffStatus.Rejected);

    private void SetHandoffStatus(AccHandoffStatus status)
    {
        if (automationMonitor is null || string.IsNullOrWhiteSpace(HandoffCallsignInput.Text))
        {
            HandoffStatusText.Text = "请输入呼号并确认已加载扇区数据";
            return;
        }
        var callsign = HandoffCallsignInput.Text.Trim();
        var changed = automationMonitor.TrySetHandoffStatus(callsign, status, DateTimeOffset.UtcNow);
        HandoffStatusText.Text = changed ? $"{callsign}：移交状态已更新为 {status}" : $"{callsign}：记录不存在、状态不允许或呼号重复，请核对 #航迹ID";
    }
    private Point ToCanvas((double EastNm, double NorthNm) offset, double centerX, double centerY, double radius) =>
        new(centerX + offset.EastNm / rangeNm * radius,
            centerY - offset.NorthNm / rangeNm * radius);

    private void AddLine(double x1, double y1, double x2, double y2, Brush brush, double thickness = 1)
    {
        RadarCanvas.Children.Add(new System.Windows.Shapes.Line
        {
            X1 = x1, Y1 = y1, X2 = x2, Y2 = y2, Stroke = brush, StrokeThickness = thickness
        });
    }

    private void AddText(string value, double left, double top, string color)
    {
        var text = new TextBlock
        {
            Text = value,
            Foreground = (Brush)new BrushConverter().ConvertFromString(color)!,
            FontSize = 10,
            FontFamily = new FontFamily("Consolas")
        };
        RadarCanvas.Children.Add(text);
        Canvas.SetLeft(text, left);
        Canvas.SetTop(text, top);
    }
}
