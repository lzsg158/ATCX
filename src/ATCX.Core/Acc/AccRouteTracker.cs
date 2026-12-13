namespace ATCX.Core.Acc;

public sealed record RouteTrackingResult(
    string Callsign,
    string RouteIdent,
    string Status,
    double CrossTrackDistanceNm,
    double ProgressPercent,
    string? NextFixIdent,
    bool IsDeviating,
    string Message);

/// <summary>Training-only route conformance monitor; never controls aircraft or issues clearances.</summary>
public sealed class AccRouteTracker
{
    private readonly SimulatedRouteDirectory routes;
    public double DeviationThresholdNm { get; }

    public AccRouteTracker(SimulatedRouteDirectory routes, double deviationThresholdNm = 5)
    {
        this.routes = routes ?? throw new ArgumentNullException(nameof(routes));
        if (!double.IsFinite(deviationThresholdNm) || deviationThresholdNm <= 0)
            throw new ArgumentOutOfRangeException(nameof(deviationThresholdNm));
        DeviationThresholdNm = deviationThresholdNm;
    }

    public RouteTrackingResult Track(AccAircraftTrack aircraft)
    {
        ArgumentNullException.ThrowIfNull(aircraft);
        if (string.IsNullOrWhiteSpace(aircraft.AssignedRoute))
            return Unavailable(aircraft.Callsign, "", "No simulated route assigned.");

        var airway = routes.FindAirway(aircraft.AssignedRoute);
        if (airway is null)
            return Unavailable(aircraft.Callsign, aircraft.AssignedRoute, "Assigned simulated route was not found.");

        var fixes = routes.GetRouteFixes(airway.Ident);
        if (fixes.Count < 2)
            return Unavailable(aircraft.Callsign, airway.Ident, "Assigned route has insufficient fixes.");

        var cumulative = new double[fixes.Count];
        for (var i = 1; i < fixes.Count; i++)
            cumulative[i] = cumulative[i - 1] + AccConflictDetector.DistanceNm(fixes[i - 1].Position, fixes[i].Position);

        var bestDistance = double.PositiveInfinity;
        var bestProgress = 0d;
        var bestSegment = 0;
        for (var i = 0; i < fixes.Count - 1; i++)
        {
            var (distance, fraction) = DistanceToSegmentNm(aircraft.Position, fixes[i].Position, fixes[i + 1].Position);
            if (distance < bestDistance)
            {
                bestDistance = distance;
                bestSegment = i;
                bestProgress = cumulative[i] + (cumulative[i + 1] - cumulative[i]) * fraction;
            }
        }

        var total = cumulative[^1];
        var progress = total <= 0 ? 0 : Math.Clamp(bestProgress / total * 100, 0, 100);
        var deviating = bestDistance > DeviationThresholdNm;
        var nextFix = fixes[Math.Min(bestSegment + 1, fixes.Count - 1)].Ident;
        var status = deviating ? "Route deviation" : "On simulated route";
        var message = deviating
            ? $"{aircraft.Callsign}: {bestDistance:F1} NM from simulated route {airway.Ident}; review required."
            : $"{aircraft.Callsign}: tracking simulated route {airway.Ident}; next fix {nextFix}.";
        return new RouteTrackingResult(aircraft.Callsign, airway.Ident, status,
            bestDistance, progress, nextFix, deviating, message);
    }

    private static RouteTrackingResult Unavailable(string callsign, string route, string message) =>
        new(callsign, route, "Route unavailable", double.NaN, 0, null, false, $"{callsign}: {message}");

    private static (double DistanceNm, double Fraction) DistanceToSegmentNm(
        GeoPoint point, GeoPoint start, GeoPoint end)
    {
        const double nmPerDegree = 60;
        var referenceLatitude = (point.Latitude + start.Latitude + end.Latitude) / 3 * Math.PI / 180;
        (double X, double Y) Project(GeoPoint p) =>
            (p.Longitude * Math.Cos(referenceLatitude) * nmPerDegree, p.Latitude * nmPerDegree);

        var p = Project(point);
        var a = Project(start);
        var b = Project(end);
        var dx = b.X - a.X;
        var dy = b.Y - a.Y;
        var lengthSquared = dx * dx + dy * dy;
        var fraction = lengthSquared <= 1e-12 ? 0 :
            Math.Clamp(((p.X - a.X) * dx + (p.Y - a.Y) * dy) / lengthSquared, 0, 1);
        var nearestX = a.X + fraction * dx;
        var nearestY = a.Y + fraction * dy;
        return (Math.Sqrt(Math.Pow(p.X - nearestX, 2) + Math.Pow(p.Y - nearestY, 2)), fraction);
    }
}
