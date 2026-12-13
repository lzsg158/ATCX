using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using ATCX.Core.Acc;

namespace ATCX.Desktop;

public partial class RadarWindow : Window
{
    private AccRadarTrack? ownAircraft;

    public RadarWindow()
    {
        InitializeComponent();
        DrawRadar();
    }

    public void UpdateOwnAircraft(AccRadarTrack track)
    {
        ownAircraft = track;
        ConnectionStatus.Text = "● MSFS 用户飞机已接入";
        ConnectionStatus.Foreground = new SolidColorBrush(Color.FromRgb(52, 211, 153));
        CallsignText.Text = track.Callsign;
        AltitudeText.Text = $"{track.AltitudeFeet:N0} ft";
        SpeedText.Text = $"{track.GroundSpeedKnots:N0} kt";
        HeadingText.Text = $"{track.TrackDegrees:000}°";
        PositionText.Text = $"{track.Position.Latitude:F3}, {track.Position.Longitude:F3}";
        DrawRadar();
    }

    private void RadarCanvasSizeChanged(object sender, SizeChangedEventArgs e) => DrawRadar();

    private void DrawRadar()
    {
        if (RadarCanvas is null) return;
        RadarCanvas.Children.Clear();
        var width = RadarCanvas.ActualWidth;
        var height = RadarCanvas.ActualHeight;
        if (width < 20 || height < 20) return;

        var centerX = width / 2;
        var centerY = height / 2;
        var radius = Math.Min(width, height) * 0.38;
        var gridPen = new SolidColorBrush(Color.FromRgb(32, 66, 88));
        for (var ring = 1; ring <= 4; ring++)
        {
            var size = radius * 2 * ring / 4;
            var ringShape = new System.Windows.Shapes.Ellipse
            {
                Width = size, Height = size, Stroke = gridPen, StrokeThickness = 1,
                StrokeDashArray = new DoubleCollection { 3, 5 }
            };
            RadarCanvas.Children.Add(ringShape);
            Canvas.SetLeft(ringShape, centerX - size / 2);
            Canvas.SetTop(ringShape, centerY - size / 2);
        }

        AddLine(0, centerY, width, centerY, gridPen);
        AddLine(centerX, 0, centerX, height, gridPen);
        AddText("N", centerX - 5, centerY - radius - 24, "#67E8F9");
        AddText("RANGE RINGS · 20 / 40 / 60 / 80 NM (DISPLAY GRID)", 14, height - 26, "#91A5BD");

        if (ownAircraft is null) return;
        // The first live scope is centered on ownship. Other aircraft require an AI/multiplayer feed.
        var marker = new System.Windows.Shapes.Polygon
        {
            Points = new PointCollection { new(0, -12), new(8, 10), new(0, 6), new(-8, 10) },
            Fill = new SolidColorBrush(Color.FromRgb(103, 232, 249)),
            Stroke = Brushes.White, StrokeThickness = 1,
            RenderTransform = new RotateTransform(ownAircraft.TrackDegrees)
        };
        RadarCanvas.Children.Add(marker);
        Canvas.SetLeft(marker, centerX);
        Canvas.SetTop(marker, centerY);
        AddText(ownAircraft.Callsign, centerX + 15, centerY - 8, "#67E8F9");
        AddText($"OWN · {ownAircraft.AltitudeFeet / 100:000} · {ownAircraft.GroundSpeedKnots:000}", centerX + 15, centerY + 8, "#E5EDF7");
    }

    private void AddLine(double x1, double y1, double x2, double y2, Brush brush)
    {
        RadarCanvas.Children.Add(new System.Windows.Shapes.Line
        {
            X1 = x1, Y1 = y1, X2 = x2, Y2 = y2, Stroke = brush, StrokeThickness = 1
        });
    }

    private void AddText(string value, double left, double top, string color)
    {
        var text = new System.Windows.Controls.TextBlock
        {
            Text = value, Foreground = (Brush)new BrushConverter().ConvertFromString(color)!,
            FontSize = 10, FontFamily = new FontFamily("Consolas")
        };
        RadarCanvas.Children.Add(text);
        Canvas.SetLeft(text, left);
        Canvas.SetTop(text, top);
    }
}
