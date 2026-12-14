using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using ATCX.Core.Acc;
using ATCX.Core.Airports;

namespace ATCX.Desktop;

/// <summary>Map renderer for explicitly supplied airport geometry; it never fabricates a basemap.</summary>
public partial class AirportGroundMapWindow : Window
{
    private AirportGroundDataset? dataset;
    private GroundRoute? route;
    private AircraftGroundSnapshot? aircraft;
    private GroundGuidanceResult? guidance;

    public AirportGroundMapWindow() => InitializeComponent();

    public void UpdateScene(AirportGroundDataset? airportDataset, GroundRoute? activeRoute,
        AircraftGroundSnapshot? aircraftSnapshot, GroundGuidanceResult? result)
    {
        dataset = airportDataset;
        route = activeRoute;
        aircraft = aircraftSnapshot;
        guidance = result;
        AirportText.Text = dataset?.AirportIcao ?? "未加载机场";
        DatasetText.Text = dataset is null ? "机场数据不可用" :
            $"版本 {dataset.Provenance.DatasetVersion}\n来源 {dataset.Provenance.SourceName}\n信任级别 {dataset.Provenance.Trust}\n" +
            (dataset.IsFresh(DateTimeOffset.UtcNow) ? "数据未过期" : "数据已过期");
        AircraftText.Text = aircraft is null ? "等待 SimConnect 遥测" :
            $"位置 {aircraft.Position.Latitude:F5}, {aircraft.Position.Longitude:F5}\n航向 {aircraft.HeadingDegrees:000}° · 地速 {aircraft.GroundSpeedKnots:F1} kt\n" +
            $"地面状态 {(aircraft.OnGround ? "地面" : "空中")} · {aircraft.ObservedAtUtc:HH:mm:ss}Z";
        InstructionText.Text = result?.NextInstruction is { } instruction
            ? $"{instruction.MessageZh}\n{instruction.MessageEn}\n距离 {instruction.DistanceMeters:F0} m · 方位 {instruction.BearingDegrees:000}°"
            : result?.Status ?? "未生成路线";
        ProgressBar.Value = result?.RouteProgressPercent ?? 0;
        AlertsList.ItemsSource = result?.Alerts.Select(a => $"{a.Severity}: {a.MessageZh}\n{a.MessageEn}").ToArray()
            ?? Array.Empty<string>();
        DrawMap();
    }

    private void MapCanvas_SizeChanged(object sender, SizeChangedEventArgs e) => DrawMap();

    private void DrawMap()
    {
        if (MapCanvas is null) return;
        MapCanvas.Children.Clear();
        if (dataset is null || dataset.Features.Count == 0) return;
        var pointList = dataset.Features.SelectMany(f => f.Geometry).ToList();
        if (route is not null) pointList.AddRange(route.Nodes.Select(n => n.Position));
        if (aircraft is not null) pointList.Add(aircraft.Position);
        var points = pointList.ToArray();
        if (points.Length == 0) return;
        var minLat = points.Min(p => p.Latitude); var maxLat = points.Max(p => p.Latitude);
        var minLon = points.Min(p => p.Longitude); var maxLon = points.Max(p => p.Longitude);
        var latSpan = Math.Max(maxLat - minLat, 0.0002); var lonSpan = Math.Max(maxLon - minLon, 0.0002);
        var longitudeScale = Math.Max(0.05, Math.Cos((minLat + maxLat) / 2 * Math.PI / 180));
        var width = Math.Max(1, MapCanvas.ActualWidth - 48); var height = Math.Max(1, MapCanvas.ActualHeight - 48);
        var scale = Math.Min(width / (lonSpan * longitudeScale), height / latSpan);
        Point Project(GeoPoint p) => new(24 + (p.Longitude - minLon) * longitudeScale * scale,
            24 + (maxLat - p.Latitude) * scale);

        foreach (var feature in dataset.Features)
        {
            if (feature.Geometry.Count == 0) continue;
            var coords = feature.Geometry.Select(Project).ToArray();
            if (feature.Kind == AirportFeatureKind.RestrictedArea && coords.Length >= 3)
            {
                var polygon = new Polygon { Points = new PointCollection(coords), Fill = new SolidColorBrush(Color.FromArgb(55, 248, 113, 113)),
                    Stroke = Brushes.IndianRed, StrokeThickness = 2, StrokeDashArray = new DoubleCollection { 4, 3 } };
                MapCanvas.Children.Add(polygon);
                continue;
            }
            if (feature.Kind == AirportFeatureKind.HoldShortPoint)
            {
                var p = coords[0]; AddMarker(p, Brushes.Orange, feature.Name, 7); continue;
            }
            if (coords.Length >= 2)
            {
                var line = new Polyline { Points = new PointCollection(coords), Stroke = FeatureBrush(feature.Kind),
                    StrokeThickness = feature.Kind == AirportFeatureKind.Runway ? 12 :
                        feature.Kind == AirportFeatureKind.Taxiway ? 5 : 3,
                    StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round };
                MapCanvas.Children.Add(line);
            }
            else AddMarker(coords[0], FeatureBrush(feature.Kind), feature.Name, 5);
            if (coords.Length > 0 && feature.Kind is AirportFeatureKind.Terminal or AirportFeatureKind.Stand or AirportFeatureKind.Apron)
                AddLabel(coords[0], feature.Name);
        }

        if (route is { Nodes.Count: >= 2 })
        {
            var routePoints = route.Nodes.Select(n => Project(n.Position)).ToArray();
            MapCanvas.Children.Add(new Polyline { Points = new PointCollection(routePoints),
                Stroke = Brushes.DeepSkyBlue, StrokeThickness = 4, StrokeDashArray = new DoubleCollection { 7, 3 } });
            for (var i = 0; i < routePoints.Length - 1; i++) DrawArrow(routePoints[i], routePoints[i + 1]);
        }
        if (aircraft is not null)
        {
            var p = Project(aircraft.Position);
            var plane = new Polygon { Points = new PointCollection([new Point(p.X, p.Y - 13),
                new Point(p.X - 8, p.Y + 9), new Point(p.X, p.Y + 5), new Point(p.X + 8, p.Y + 9)]),
                Fill = Brushes.White, Stroke = Brushes.DeepSkyBlue, StrokeThickness = 2,
                RenderTransform = new RotateTransform(aircraft.HeadingDegrees, p.X, p.Y) };
            MapCanvas.Children.Add(plane);
            AddLabel(new Point(p.X + 12, p.Y + 12), "OWN");
        }
        if (dataset.Provenance.Trust != AirportDataTrust.VerifiedOfficial)
            AddLabel(new Point(18, Math.Max(22, MapCanvas.ActualHeight - 30)), "TRAINING / UNVERIFIED DATA");
    }

    private static Brush FeatureBrush(AirportFeatureKind kind) => kind switch
    {
        AirportFeatureKind.Runway => Brushes.DimGray,
        AirportFeatureKind.Taxiway => Brushes.Khaki,
        AirportFeatureKind.Apron => Brushes.DarkKhaki,
        AirportFeatureKind.Terminal => Brushes.LightSteelBlue,
        AirportFeatureKind.Stand => Brushes.MediumPurple,
        _ => Brushes.SlateGray
    };

    private void DrawArrow(Point from, Point to)
    {
        var dx = to.X - from.X; var dy = to.Y - from.Y; var length = Math.Sqrt(dx * dx + dy * dy);
        if (length < 16) return;
        var ux = dx / length; var uy = dy / length; var x = from.X + dx * 0.62; var y = from.Y + dy * 0.62;
        var tip = new Point(x + ux * 7, y + uy * 7);
        var left = new Point(x - ux * 5 - uy * 5, y - uy * 5 + ux * 5);
        var right = new Point(x - ux * 5 + uy * 5, y - uy * 5 - ux * 5);
        MapCanvas.Children.Add(new Polygon { Points = new PointCollection([tip, left, right]), Fill = Brushes.DeepSkyBlue });
    }

    private void AddMarker(Point point, Brush brush, string label, double radius)
    {
        MapCanvas.Children.Add(new Ellipse { Width = radius * 2, Height = radius * 2, Fill = brush,
            Stroke = Brushes.White, StrokeThickness = 1 });
        Canvas.SetLeft(MapCanvas.Children[^1], point.X - radius);
        Canvas.SetTop(MapCanvas.Children[^1], point.Y - radius);
        AddLabel(new Point(point.X + radius + 3, point.Y), label);
    }

    private void AddLabel(Point point, string label)
    {
        var text = new TextBlock { Text = label, Foreground = Brushes.White, FontSize = 11,
            FontWeight = FontWeights.SemiBold, Effect = new System.Windows.Media.Effects.DropShadowEffect { BlurRadius = 3, ShadowDepth = 1 } };
        MapCanvas.Children.Add(text);
        Canvas.SetLeft(text, point.X); Canvas.SetTop(text, point.Y);
    }
}
