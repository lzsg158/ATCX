namespace ATCX.Core.Acc;

public sealed record NationalRouteNetworkResult(
    IReadOnlyList<RouteFix> Fixes,
    IReadOnlyList<SimulatedAirway> Airways,
    IReadOnlyList<string> IsolatedAirportIdents,
    int CrossRegionLinkCount,
    string DataClassification);

/// <summary>
/// Creates a synthetic airport-to-airport route graph for training from imported airport
/// coordinates. These links are not published airways, flight plans, or operational routes.
/// </summary>
public sealed class NationalRouteNetworkBuilder
{
    public NationalRouteNetworkResult Build(
        IEnumerable<NationalAirportPoint> airportPoints,
        int nearestNeighbours = 3,
        double maximumLegDistanceNm = 900,
        bool allowCrossRegionLinks = true)
    {
        ArgumentNullException.ThrowIfNull(airportPoints);
        if (nearestNeighbours is < 1 or > 20) throw new ArgumentOutOfRangeException(nameof(nearestNeighbours));
        if (!double.IsFinite(maximumLegDistanceNm) || maximumLegDistanceNm <= 0)
            throw new ArgumentOutOfRangeException(nameof(maximumLegDistanceNm));

        var points = airportPoints
            .Where(x => !string.IsNullOrWhiteSpace(x.AirportCode) &&
                        !string.IsNullOrWhiteSpace(x.RegionCode) &&
                        double.IsFinite(x.Position.Latitude) &&
                        double.IsFinite(x.Position.Longitude) &&
                        x.Position.Latitude is >= -90 and <= 90 &&
                        x.Position.Longitude is >= -180 and <= 180)
            .GroupBy(x => x.AirportCode.Trim(), StringComparer.OrdinalIgnoreCase)
            .Select(x => x.First())
            .OrderBy(x => x.AirportCode, StringComparer.OrdinalIgnoreCase)
            .ToArray();

        if (points.Length < 2)
            throw new ArgumentException("At least two unique valid airport points are required.", nameof(airportPoints));

        var fixes = points.Select(x => new RouteFix(FixIdent(x.AirportCode), x.Position)).ToArray();
        var links = new Dictionary<string, (int A, int B)>(StringComparer.OrdinalIgnoreCase);

        for (var i = 0; i < points.Length; i++)
        {
            var candidates = new List<(int Index, double Distance)>();
            for (var j = 0; j < points.Length; j++)
            {
                if (i == j) continue;
                if (!allowCrossRegionLinks &&
                    !string.Equals(points[i].RegionCode, points[j].RegionCode, StringComparison.OrdinalIgnoreCase))
                    continue;

                var distance = AccConflictDetector.DistanceNm(points[i].Position, points[j].Position);
                if (distance <= maximumLegDistanceNm)
                    candidates.Add((j, distance));
            }

            foreach (var candidate in candidates.OrderBy(x => x.Distance).ThenBy(x => points[x.Index].AirportCode, StringComparer.OrdinalIgnoreCase).Take(nearestNeighbours))
            {
                var a = Math.Min(i, candidate.Index);
                var b = Math.Max(i, candidate.Index);
                var key = $"{a:D6}-{b:D6}";
                links.TryAdd(key, (a, b));
            }
        }

        var airways = links.Values
            .OrderBy(x => x.A).ThenBy(x => x.B)
            .Select((pair, index) => new SimulatedAirway(
                $"SIM-{index + 1:D5}",
                new[] { fixes[pair.A].Ident, fixes[pair.B].Ident }))
            .ToArray();

        var connected = links.Values.SelectMany(x => new[] { x.A, x.B }).ToHashSet();
        var isolated = points.Where((_, index) => !connected.Contains(index))
            .Select(x => x.AirportCode).ToArray();
        var crossRegion = links.Values.Count(x =>
            !string.Equals(points[x.A].RegionCode, points[x.B].RegionCode, StringComparison.OrdinalIgnoreCase));

        return new NationalRouteNetworkResult(
            fixes, airways, isolated, crossRegion,
            "Synthetic nearest-neighbour airport graph generated from imported coordinates; not official airway or route data.");
    }

    private static string FixIdent(string airportCode)
    {
        var normalized = new string(airportCode.Trim().ToUpperInvariant()
            .Where(char.IsLetterOrDigit).ToArray());
        if (normalized.Length == 0) throw new ArgumentException("Airport code must contain letters or digits.", nameof(airportCode));
        return $"APT-{normalized}";
    }
}
