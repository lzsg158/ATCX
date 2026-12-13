namespace ATCX.Core.Acc;

public sealed record NationalRoutePathResult(
    IReadOnlyList<RouteFix> Fixes,
    IReadOnlyList<SimulatedAirway> Airways,
    int IntermediateFixCount,
    double MaximumSegmentLengthNm,
    string DataClassification);

/// <summary>Expands synthetic airport links into sampled great-circle training paths.</summary>
public sealed class NationalRoutePathBuilder
{
    public NationalRoutePathResult Build(NationalRouteNetworkResult network, double maximumSegmentLengthNm = 80)
    {
        ArgumentNullException.ThrowIfNull(network);
        if (!double.IsFinite(maximumSegmentLengthNm) || maximumSegmentLengthNm <= 0 || maximumSegmentLengthNm > 500)
            throw new ArgumentOutOfRangeException(nameof(maximumSegmentLengthNm));

        var fixes = network.Fixes.ToDictionary(x => x.Ident, StringComparer.OrdinalIgnoreCase);
        var outputFixes = network.Fixes.ToList();
        var outputAirways = new List<SimulatedAirway>();
        var intermediateCount = 0;
        var airwayIndex = 0;

        foreach (var airway in network.Airways)
        {
            if (airway.FixIdents.Count < 2 || airway.FixIdents.Any(x => !fixes.ContainsKey(x)))
                throw new ArgumentException($"Airway {airway.Ident} contains missing or insufficient fixes.", nameof(network));

            var path = new List<string> { airway.FixIdents[0] };
            for (var leg = 0; leg < airway.FixIdents.Count - 1; leg++)
            {
                var from = fixes[airway.FixIdents[leg]].Position;
                var to = fixes[airway.FixIdents[leg + 1]].Position;
                var distance = AccConflictDetector.DistanceNm(from, to);
                var segments = Math.Max(1, (int)Math.Ceiling(distance / maximumSegmentLengthNm));
                for (var step = 1; step < segments; step++)
                {
                    var position = InterpolateGreatCircle(from, to, (double)step / segments);
                    var ident = $"SIMW-{++airwayIndex:D7}";
                    outputFixes.Add(new RouteFix(ident, position));
                    fixes.Add(ident, new RouteFix(ident, position));
                    path.Add(ident);
                    intermediateCount++;
                }
                path.Add(airway.FixIdents[leg + 1]);
            }

            outputAirways.Add(new SimulatedAirway(airway.Ident, path));
        }

        return new NationalRoutePathResult(outputFixes, outputAirways, intermediateCount,
            maximumSegmentLengthNm,
            "Synthetic great-circle sampled training paths; not official airway centerlines or navigational fixes.");
    }

    internal static GeoPoint InterpolateGreatCircle(GeoPoint from, GeoPoint to, double fraction)
    {
        if (!double.IsFinite(fraction) || fraction < 0 || fraction > 1)
            throw new ArgumentOutOfRangeException(nameof(fraction));

        static double Rad(double value) => value * Math.PI / 180;
        static double Deg(double value) => value * 180 / Math.PI;

        var lat1 = Rad(from.Latitude);
        var lon1 = Rad(from.Longitude);
        var lat2 = Rad(to.Latitude);
        var lon2 = Rad(to.Longitude);
        var delta = 2 * Math.Asin(Math.Sqrt(
            Math.Pow(Math.Sin((lat2 - lat1) / 2), 2) +
            Math.Cos(lat1) * Math.Cos(lat2) * Math.Pow(Math.Sin((lon2 - lon1) / 2), 2)));

        if (delta < 1e-12) return from;
        var a = Math.Sin((1 - fraction) * delta) / Math.Sin(delta);
        var b = Math.Sin(fraction * delta) / Math.Sin(delta);
        var x = a * Math.Cos(lat1) * Math.Cos(lon1) + b * Math.Cos(lat2) * Math.Cos(lon2);
        var y = a * Math.Cos(lat1) * Math.Sin(lon1) + b * Math.Cos(lat2) * Math.Sin(lon2);
        var z = a * Math.Sin(lat1) + b * Math.Sin(lat2);
        return new GeoPoint(Deg(Math.Atan2(z, Math.Sqrt(x * x + y * y))),
            ((Deg(Math.Atan2(y, x)) + 540) % 360) - 180);
    }
}
