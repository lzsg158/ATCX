namespace ATCX.Core.Acc;

public sealed record NationalAirportPoint(string AirportCode, string RegionCode, GeoPoint Position);
public sealed record NationalAirspaceBuildResult(
    IReadOnlyList<AccSector> Sectors,
    IReadOnlyDictionary<string, (double South, double West, double North, double East)> RegionBounds,
    int GridCellDegrees,
    string DataClassification);

/// <summary>
/// Builds a complete synthetic grid over the geographic envelope of supplied domestic
/// airport coordinates. Grid cells are simulation sectors, not published FIR/CTA boundaries.
/// </summary>
public sealed class NationalAirspaceBuilder
{
    private static readonly (AccAltitudeBand Band, int Floor, int Ceiling)[] Bands =
    [
        (AccAltitudeBand.Low, 0, 18000),
        (AccAltitudeBand.High, 18000, 36000),
        (AccAltitudeBand.Upper, 36000, 60000)
    ];

    public NationalAirspaceBuildResult Build(
        IEnumerable<NationalAirportPoint> airportPoints,
        int gridCellDegrees = 5,
        int minimumPaddingDegrees = 1)
    {
        ArgumentNullException.ThrowIfNull(airportPoints);
        if (gridCellDegrees is < 1 or > 10) throw new ArgumentOutOfRangeException(nameof(gridCellDegrees));
        if (minimumPaddingDegrees < 0 || minimumPaddingDegrees > 5)
            throw new ArgumentOutOfRangeException(nameof(minimumPaddingDegrees));

        var points = airportPoints
            .Where(x => !string.IsNullOrWhiteSpace(x.AirportCode) &&
                        !string.IsNullOrWhiteSpace(x.RegionCode) &&
                        x.Position.Latitude is >= -90 and <= 90 &&
                        x.Position.Longitude is >= -180 and <= 180)
            .ToArray();
        if (points.Length == 0) throw new ArgumentException("At least one valid airport coordinate is required.", nameof(airportPoints));

        var sectors = new List<AccSector>();
        var bounds = new Dictionary<string, (double South, double West, double North, double East)>(StringComparer.OrdinalIgnoreCase);
        foreach (var group in points.GroupBy(x => x.RegionCode.Trim().ToUpperInvariant()))
        {
            var south = Math.Max(-90, Math.Floor(group.Min(x => x.Position.Latitude)) - minimumPaddingDegrees);
            var north = Math.Min(90, Math.Ceiling(group.Max(x => x.Position.Latitude)) + minimumPaddingDegrees);
            var west = Math.Max(-180, Math.Floor(group.Min(x => x.Position.Longitude)) - minimumPaddingDegrees);
            var east = Math.Min(180, Math.Ceiling(group.Max(x => x.Position.Longitude)) + minimumPaddingDegrees);
            bounds[group.Key] = (south, west, north, east);

            var row = 0;
            for (var lat = south; lat < north; lat += gridCellDegrees, row++)
            {
                var column = 0;
                for (var lon = west; lon < east; lon += gridCellDegrees, column++)
                {
                    var cellNorth = Math.Min(north, lat + gridCellDegrees);
                    var cellEast = Math.Min(east, lon + gridCellDegrees);
                    foreach (var band in Bands)
                    {
                        var id = $"{group.Key}-G{row:00}{column:00}-{BandCode(band.Band)}";
                        var frequency = SimulatedFrequency(sectors.Count);
                        sectors.Add(new AccSector(id, $"{group.Key} simulated grid {row + 1}-{column + 1} {band.Band}",
                            $"SIM-ACC-{group.Key}", frequency, band.Band, band.Floor, band.Ceiling,
                            new[]
                            {
                                new GeoPoint(lat, lon), new GeoPoint(lat, cellEast),
                                new GeoPoint(cellNorth, cellEast), new GeoPoint(cellNorth, lon)
                            }));
                    }
                }
            }
        }

        return new NationalAirspaceBuildResult(sectors, bounds, gridCellDegrees,
            "Synthetic training airspace generated from imported domestic airport coordinate extents; not real FIR/CTA/sector data.");
    }

    private static string BandCode(AccAltitudeBand band) => band switch
    {
        AccAltitudeBand.Low => "L",
        AccAltitudeBand.High => "H",
        _ => "U"
    };

    private static string SimulatedFrequency(int index)
    {
        // Deliberately labelled as synthetic training frequencies, not operational assignments.
        var khz = 118000 + (index % 760) * 25;
        return $"{khz / 1000}.{khz % 1000:000}";
    }
}
