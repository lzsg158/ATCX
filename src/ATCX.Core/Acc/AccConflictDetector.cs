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
            if (!ValidPosition(a) || !ValidPosition(b)) continue;
            var currentHorizontal = DistanceNm(a.Position, b.Position);
            var currentVertical = Math.Abs(a.AltitudeFeet - b.AltitudeFeet);
            var closeNow = currentHorizontal <= HorizontalThresholdNm && currentVertical <= VerticalThresholdFeet;
            if (!TryCalculateCpa(a, b, out var cpa))
            {
                if (closeNow)
                    alerts.Add(new ConflictAlert(a.Callsign, b.Callsign, currentHorizontal, currentVertical,
                        AccAlertLevel.Caution, "Training observation: current proximity; motion data incomplete.")
                        { TrackIdA = a.TrackId, TrackIdB = b.TrackId });
                continue;
            }

            var overlap = VerticalOverlap(a, b, cpa);
            var predictedVertical = cpa.VerticalFeet;
            // Retain information about an already close pair even if vertical separation
            // is expected to increase beyond the prediction envelope.
            if (!closeNow && overlap is null &&
                (cpa.HorizontalNm > HorizontalThresholdNm * 1.5 || predictedVertical > VerticalThresholdFeet * 1.5))
                continue;

            var risk = overlap ?? cpa;
            var level = risk.HorizontalNm <= HorizontalThresholdNm * 0.5 &&
                        risk.VerticalFeet <= VerticalThresholdFeet * 0.5
                ? AccAlertLevel.Warning
                : overlap is not null ? AccAlertLevel.Caution : AccAlertLevel.Information;
            var phase = risk.TimeMinutes <= 0.01 ? "current proximity"
                : risk.TimeMinutes != cpa.TimeMinutes ? $"vertical proximity in {risk.TimeMinutes:F1} min"
                : $"predicted CPA in {cpa.TimeMinutes:F1} min";
            alerts.Add(new ConflictAlert(
                a.Callsign, b.Callsign, currentHorizontal, currentVertical, level,
                $"Training advisory: {a.Callsign} / {b.Callsign}, {phase}.",
                cpa.HorizontalNm, cpa.TimeMinutes, predictedVertical)
                { TrackIdA = a.TrackId, TrackIdB = b.TrackId, VerticalOverlap = overlap });
        }
        return alerts;
    }

    public bool TryCalculateCpa(AccAircraftTrack a, AccAircraftTrack b, out CpaResult result)
    {
        ArgumentNullException.ThrowIfNull(a);
        ArgumentNullException.ThrowIfNull(b);
        result = default;
        if (!ValidTrack(a) || !ValidTrack(b)) return false;

        return TryCalculateCpa(a, b, 0, PredictionHorizonMinutes, out result);
    }

    // The vertical-rate model is linear. Intersect its exact threshold interval with
    // the configured horizon, then reuse the same horizontal CPA on that interval.
    // Independent horizontal and vertical minima need not occur at the same time.
    internal CpaResult? VerticalOverlap(AccAircraftTrack a, AccAircraftTrack b, CpaResult cpa)
    {
        if (cpa.HorizontalNm <= HorizontalThresholdNm && cpa.VerticalFeet <= VerticalThresholdFeet)
            return cpa;

        var rate = a.VerticalSpeedFpm - b.VerticalSpeedFpm;
        if (rate == 0 || !double.IsFinite(rate)) return null;
        var delta = a.AltitudeFeet - b.AltitudeFeet;
        var t1 = (-VerticalThresholdFeet - delta) / rate;
        var t2 = (VerticalThresholdFeet - delta) / rate;
        var start = Math.Max(0, Math.Min(t1, t2));
        var end = Math.Min(PredictionHorizonMinutes, Math.Max(t1, t2));
        if (end <= 0 || start > end ||
            !TryCalculateCpa(a, b, start, end, out var risk) || risk.HorizontalNm > HorizontalThresholdNm)
            return null;

        // Allow only floating-point roundoff at an analytical threshold boundary.
        if (risk.VerticalFeet > VerticalThresholdFeet + 1e-7) return null;
        return risk with { VerticalFeet = Math.Min(VerticalThresholdFeet, risk.VerticalFeet) };
    }

    private static bool TryCalculateCpa(AccAircraftTrack a, AccAircraftTrack b,
        double start, double end, out CpaResult result)
    {
        if (Math.Abs(a.TurnRateDegreesPerMinute) > 0.01 || Math.Abs(b.TurnRateDegreesPerMinute) > 0.01)
            return TryCalculateTurningCpa(a, b, start, end, out result);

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
        var timeMinutes = Math.Clamp(timeHours * 60, start, end);
        var timeHoursClamped = timeMinutes / 60;
        var cpaEast = east + relativeEast * timeHoursClamped;
        var cpaNorth = north + relativeNorth * timeHoursClamped;
        var distance = Math.Sqrt(cpaEast * cpaEast + cpaNorth * cpaNorth);
        var vertical = Math.Abs(a.AltitudeFeet - b.AltitudeFeet);
        var predictedVertical = Math.Abs((a.AltitudeFeet - b.AltitudeFeet) +
            (a.VerticalSpeedFpm - b.VerticalSpeedFpm) * timeMinutes);
        result = new CpaResult(distance, timeMinutes, predictedVertical, Math.Sqrt(east * east + north * north), vertical);
        return Finite(result);
    }

    private static bool Finite(CpaResult cpa) =>
        double.IsFinite(cpa.HorizontalNm) && double.IsFinite(cpa.TimeMinutes) &&
        double.IsFinite(cpa.VerticalFeet) && double.IsFinite(cpa.CurrentHorizontalNm) &&
        double.IsFinite(cpa.CurrentVerticalFeet);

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

    private static bool ValidPosition(AccAircraftTrack track) =>
        track.Position is { Latitude: >= -90 and <= 90, Longitude: >= -180 and <= 180 } &&
        double.IsFinite(track.AltitudeFeet);

    private static bool ValidTrack(AccAircraftTrack track) =>
        ValidPosition(track) && double.IsFinite(track.GroundSpeedKnots) && track.GroundSpeedKnots >= 0 &&
        double.IsFinite(track.TrackDegrees) &&
        double.IsFinite(track.VerticalSpeedFpm) &&
        double.IsFinite(track.TurnRateDegreesPerMinute) && Math.Abs(track.TurnRateDegreesPerMinute) <= 360;

    private static bool TryCalculateTurningCpa(AccAircraftTrack a, AccAircraftTrack b,
        double start, double end, out CpaResult result)
    {
        result = default;
        var meanLatitude = (a.Position.Latitude + b.Position.Latitude) * 0.5 * Math.PI / 180;
        var east0 = EarthRadiusNm * AccRadarProjection.NormalizeLongitude(b.Position.Longitude - a.Position.Longitude) * Math.PI / 180 * Math.Cos(meanLatitude);
        var north0 = EarthRadiusNm * (b.Position.Latitude - a.Position.Latitude) * Math.PI / 180;
        var currentHorizontal = Math.Sqrt(east0 * east0 + north0 * north0);
        var currentVertical = Math.Abs(a.AltitudeFeet - b.AltitudeFeet);
        var bestDistance = double.PositiveInfinity;
        var bestTimeMinutes = start;
        // Retain the detector's five-second turn sampling, including both interval
        // endpoints even for a shorter window or a non-integral prediction horizon.
        const double stepMinutes = 5.0 / 60.0;
        for (var t = start; ; t = Math.Min(end, t + stepMinutes))
        {
            var da = TurnDisplacement(a.GroundSpeedKnots, a.TrackDegrees, a.TurnRateDegreesPerMinute, t);
            var db = TurnDisplacement(b.GroundSpeedKnots, b.TrackDegrees, b.TurnRateDegreesPerMinute, t);
            var east = east0 + (db.East - da.East);
            var north = north0 + (db.North - da.North);
            var distance = Math.Sqrt(east * east + north * north);
            if (distance < bestDistance)
            {
                bestDistance = distance;
                bestTimeMinutes = t;
            }
            if (t >= end) break;
        }
        var predictedVertical = Math.Abs((a.AltitudeFeet - b.AltitudeFeet) +
            (a.VerticalSpeedFpm - b.VerticalSpeedFpm) * bestTimeMinutes);
        result = new CpaResult(bestDistance, bestTimeMinutes, predictedVertical, currentHorizontal, currentVertical);
        return Finite(result);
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
