namespace ATCX.Core.Acc;

/// <summary>
/// Training-only CPA predictor using constant turn rate and vertical speed when supplied;
/// it is not a certified separation tool or a substitute for ATC judgement.
/// </summary>
public sealed class AccConflictDetector
{
    private const double EarthRadiusNm = 3440.065;
    public double HorizontalThresholdNm { get; }
    public double VerticalThresholdFeet { get; }
    public double PredictionHorizonMinutes { get; }

    public AccConflictDetector(
        double horizontalThresholdNm = 5,
        double verticalThresholdFeet = 1000,
        double predictionHorizonMinutes = 10)
    {
        if (!double.IsFinite(horizontalThresholdNm) || horizontalThresholdNm <= 0)
            throw new ArgumentOutOfRangeException(nameof(horizontalThresholdNm));
        if (!double.IsFinite(verticalThresholdFeet) || verticalThresholdFeet <= 0)
            throw new ArgumentOutOfRangeException(nameof(verticalThresholdFeet));
        if (!double.IsFinite(predictionHorizonMinutes) || predictionHorizonMinutes <= 0 || predictionHorizonMinutes > 60)
            throw new ArgumentOutOfRangeException(nameof(predictionHorizonMinutes));
        HorizontalThresholdNm = horizontalThresholdNm;
        VerticalThresholdFeet = verticalThresholdFeet;
        PredictionHorizonMinutes = predictionHorizonMinutes;
    }

    public IReadOnlyList<ConflictAlert> Detect(IReadOnlyList<AccAircraftTrack> tracks)
    {
        ArgumentNullException.ThrowIfNull(tracks);
        var alerts = new List<ConflictAlert>();
        for (var i = 0; i < tracks.Count; i++)
        for (var j = i + 1; j < tracks.Count; j++)
        {
            var a = tracks[i];
            var b = tracks[j];
            if (a.TrackId is not null && b.TrackId is not null
                ? string.Equals(a.TrackId, b.TrackId, StringComparison.OrdinalIgnoreCase)
                : string.Equals(a.Callsign, b.Callsign, StringComparison.OrdinalIgnoreCase)) continue;
            if (!TryCalculateCpa(a, b, out var cpa)) continue;

            var currentHorizontal = DistanceNm(a.Position, b.Position);
            var currentVertical = Math.Abs(a.AltitudeFeet - b.AltitudeFeet);
            var predictedVertical = cpa.VerticalFeet;
            // Retain information about an already close pair even if vertical separation
            // is expected to increase beyond the prediction envelope.
            var closeNow = currentHorizontal <= HorizontalThresholdNm && currentVertical <= VerticalThresholdFeet;
            if (!closeNow && (cpa.HorizontalNm > HorizontalThresholdNm * 1.5 || predictedVertical > VerticalThresholdFeet * 1.5))
                continue;

            var level = cpa.HorizontalNm <= HorizontalThresholdNm * 0.5 &&
                        predictedVertical <= VerticalThresholdFeet * 0.5
                ? AccAlertLevel.Warning
                : cpa.HorizontalNm <= HorizontalThresholdNm && predictedVertical <= VerticalThresholdFeet
                    ? AccAlertLevel.Caution
                    : AccAlertLevel.Information;
            var phase = cpa.TimeMinutes <= 0.01 ? "current proximity" : $"predicted CPA in {cpa.TimeMinutes:F1} min";
            alerts.Add(new ConflictAlert(
                a.Callsign, b.Callsign, currentHorizontal, currentVertical, level,
                $"Training advisory: {a.Callsign} / {b.Callsign}, {phase}.",
                cpa.HorizontalNm, cpa.TimeMinutes, predictedVertical) { TrackIdA = a.TrackId, TrackIdB = b.TrackId });
        }
        return alerts;
    }

    public bool TryCalculateCpa(AccAircraftTrack a, AccAircraftTrack b, out CpaResult result)
    {
        ArgumentNullException.ThrowIfNull(a);
        ArgumentNullException.ThrowIfNull(b);
        result = default;
        if (!ValidTrack(a) || !ValidTrack(b)) return false;

        if (Math.Abs(a.TurnRateDegreesPerMinute) > 0.01 || Math.Abs(b.TurnRateDegreesPerMinute) > 0.01)
            return TryCalculateTurningCpa(a, b, out result);

        var meanLatitude = (a.Position.Latitude + b.Position.Latitude) * 0.5 * Math.PI / 180;
        var deltaLatitude = (b.Position.Latitude - a.Position.Latitude) * Math.PI / 180;
        var deltaLongitudeDegrees = AccRadarProjection.NormalizeLongitude(b.Position.Longitude - a.Position.Longitude);
        var deltaLongitude = deltaLongitudeDegrees * Math.PI / 180;
        var east = EarthRadiusNm * deltaLongitude * Math.Cos(meanLatitude);
        var north = EarthRadiusNm * deltaLatitude;

        var velocityA = Velocity(a.GroundSpeedKnots, a.TrackDegrees);
        var velocityB = Velocity(b.GroundSpeedKnots, b.TrackDegrees);
        var relativeEast = velocityB.East - velocityA.East;
        var relativeNorth = velocityB.North - velocityA.North;
        var relativeSpeedSquared = relativeEast * relativeEast + relativeNorth * relativeNorth;

        var timeHours = relativeSpeedSquared < 1e-12
            ? 0
            : -(east * relativeEast + north * relativeNorth) / relativeSpeedSquared;
        var timeMinutes = Math.Clamp(timeHours * 60, 0, PredictionHorizonMinutes);
        var timeHoursClamped = timeMinutes / 60;
        var cpaEast = east + relativeEast * timeHoursClamped;
        var cpaNorth = north + relativeNorth * timeHoursClamped;
        var distance = Math.Sqrt(cpaEast * cpaEast + cpaNorth * cpaNorth);
        var vertical = Math.Abs(a.AltitudeFeet - b.AltitudeFeet);
        var predictedVertical = Math.Abs((a.AltitudeFeet - b.AltitudeFeet) +
            (a.VerticalSpeedFpm - b.VerticalSpeedFpm) * timeMinutes);
        result = new CpaResult(distance, timeMinutes, predictedVertical, Math.Sqrt(east * east + north * north), vertical);
        return true;
    }

    public static double DistanceNm(GeoPoint a, GeoPoint b)
    {
        const double earthRadiusNm = 3440.065;
        var lat1 = DegreesToRadians(a.Latitude);
        var lat2 = DegreesToRadians(b.Latitude);
        var dLat = lat2 - lat1;
        var dLon = DegreesToRadians(AccRadarProjection.NormalizeLongitude(b.Longitude - a.Longitude));
        var h = Math.Pow(Math.Sin(dLat / 2), 2) +
                Math.Cos(lat1) * Math.Cos(lat2) * Math.Pow(Math.Sin(dLon / 2), 2);
        return 2 * earthRadiusNm * Math.Asin(Math.Min(1, Math.Sqrt(h)));
    }

    private static bool ValidTrack(AccAircraftTrack track) =>
        double.IsFinite(track.Position.Latitude) && track.Position.Latitude is >= -90 and <= 90 &&
        double.IsFinite(track.Position.Longitude) && track.Position.Longitude is >= -180 and <= 180 &&
        double.IsFinite(track.GroundSpeedKnots) && track.GroundSpeedKnots >= 0 &&
        double.IsFinite(track.TrackDegrees) && double.IsFinite(track.AltitudeFeet) &&
        double.IsFinite(track.VerticalSpeedFpm) &&
        double.IsFinite(track.TurnRateDegreesPerMinute) && Math.Abs(track.TurnRateDegreesPerMinute) <= 360;

    private bool TryCalculateTurningCpa(AccAircraftTrack a, AccAircraftTrack b, out CpaResult result)
    {
        result = default;
        var meanLatitude = (a.Position.Latitude + b.Position.Latitude) * 0.5 * Math.PI / 180;
        var east0 = EarthRadiusNm * AccRadarProjection.NormalizeLongitude(b.Position.Longitude - a.Position.Longitude) * Math.PI / 180 * Math.Cos(meanLatitude);
        var north0 = EarthRadiusNm * (b.Position.Latitude - a.Position.Latitude) * Math.PI / 180;
        var currentHorizontal = Math.Sqrt(east0 * east0 + north0 * north0);
        var currentVertical = Math.Abs(a.AltitudeFeet - b.AltitudeFeet);
        var bestDistance = currentHorizontal;
        var bestTimeMinutes = 0.0;
        const double stepMinutes = 5.0 / 60.0;
        for (var timeMinutes = stepMinutes; timeMinutes <= PredictionHorizonMinutes + 1e-9; timeMinutes += stepMinutes)
        {
            var t = Math.Min(timeMinutes, PredictionHorizonMinutes);
            var da = TurnDisplacement(a.GroundSpeedKnots, a.TrackDegrees, a.TurnRateDegreesPerMinute, t);
            var db = TurnDisplacement(b.GroundSpeedKnots, b.TrackDegrees, b.TurnRateDegreesPerMinute, t);
            var east = east0 + db.East - da.East;
            var north = north0 + db.North - da.North;
            var distance = Math.Sqrt(east * east + north * north);
            if (distance < bestDistance)
            {
                bestDistance = distance;
                bestTimeMinutes = t;
            }
            if (t >= PredictionHorizonMinutes) break;
        }
        var predictedVertical = Math.Abs((a.AltitudeFeet - b.AltitudeFeet) +
            (a.VerticalSpeedFpm - b.VerticalSpeedFpm) * bestTimeMinutes);
        result = new CpaResult(bestDistance, bestTimeMinutes, predictedVertical, currentHorizontal, currentVertical);
        return true;
    }

    private static (double East, double North) TurnDisplacement(
        double speedKnots, double headingDegrees, double turnRateDegreesPerMinute, double timeMinutes)
    {
        var heading0 = headingDegrees * Math.PI / 180;
        var angularRatePerHour = turnRateDegreesPerMinute * Math.PI / 180 * 60;
        var timeHours = timeMinutes / 60;
        if (Math.Abs(angularRatePerHour) < 1e-8)
            return (speedKnots * Math.Sin(heading0) * timeHours,
                speedKnots * Math.Cos(heading0) * timeHours);
        var heading1 = heading0 + angularRatePerHour * timeHours;
        return (speedKnots * (Math.Cos(heading0) - Math.Cos(heading1)) / angularRatePerHour,
            speedKnots * (Math.Sin(heading1) - Math.Sin(heading0)) / angularRatePerHour);
    }

    private static (double East, double North) Velocity(double speedKnots, double trackDegrees)
    {
        var radians = trackDegrees * Math.PI / 180;
        return (speedKnots * Math.Sin(radians), speedKnots * Math.Cos(radians));
    }

    private static double DegreesToRadians(double degrees) => degrees * Math.PI / 180;
}

public readonly record struct CpaResult(
    double HorizontalNm,
    double TimeMinutes,
    double VerticalFeet,
    double CurrentHorizontalNm,
    double CurrentVerticalFeet = 0);
