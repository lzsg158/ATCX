namespace ATCX.Core.Acc;

/// <summary>Training advisory only; thresholds are configurable and are not certified separation minima.</summary>
public sealed class AccConflictDetector
{
    public double HorizontalThresholdNm { get; }
    public double VerticalThresholdFeet { get; }

    public AccConflictDetector(double horizontalThresholdNm = 5, double verticalThresholdFeet = 1000)
    {
        if (horizontalThresholdNm <= 0 || verticalThresholdFeet <= 0)
            throw new ArgumentOutOfRangeException(nameof(horizontalThresholdNm));
        HorizontalThresholdNm = horizontalThresholdNm;
        VerticalThresholdFeet = verticalThresholdFeet;
    }

    public IReadOnlyList<ConflictAlert> Detect(IReadOnlyList<AccAircraftTrack> tracks)
    {
        var alerts = new List<ConflictAlert>();
        for (var i = 0; i < tracks.Count; i++)
        for (var j = i + 1; j < tracks.Count; j++)
        {
            var a = tracks[i];
            var b = tracks[j];
            if (string.Equals(a.Callsign, b.Callsign, StringComparison.OrdinalIgnoreCase)) continue;
            var horizontal = DistanceNm(a.Position, b.Position);
            var vertical = Math.Abs(a.AltitudeFeet - b.AltitudeFeet);
            if (horizontal <= HorizontalThresholdNm && vertical <= VerticalThresholdFeet)
            {
                var level = horizontal <= HorizontalThresholdNm * 0.5 &&
                            vertical <= VerticalThresholdFeet * 0.5
                    ? AccAlertLevel.Warning : AccAlertLevel.Caution;
                alerts.Add(new ConflictAlert(a.Callsign, b.Callsign, horizontal, vertical, level,
                    $"Training alert: {a.Callsign} / {b.Callsign} proximity threshold reached."));
            }
        }
        return alerts;
    }

    public static double DistanceNm(GeoPoint a, GeoPoint b)
    {
        const double earthRadiusNm = 3440.065;
        var lat1 = DegreesToRadians(a.Latitude);
        var lat2 = DegreesToRadians(b.Latitude);
        var dLat = lat2 - lat1;
        var dLon = DegreesToRadians(b.Longitude - a.Longitude);
        var h = Math.Pow(Math.Sin(dLat / 2), 2) +
                Math.Cos(lat1) * Math.Cos(lat2) * Math.Pow(Math.Sin(dLon / 2), 2);
        return 2 * earthRadiusNm * Math.Asin(Math.Min(1, Math.Sqrt(h)));
    }

    private static double DegreesToRadians(double degrees) => degrees * Math.PI / 180;
}
