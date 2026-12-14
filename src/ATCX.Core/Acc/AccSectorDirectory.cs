namespace ATCX.Core.Acc;

/// <summary>Configurable simulated sectors. These are ATCX training sectors, not real-world airspace data.</summary>
public sealed class AccSectorDirectory
{
    private readonly IReadOnlyList<AccSector> sectors;

    public AccSectorDirectory(IEnumerable<AccSector> sectors)
    {
        ArgumentNullException.ThrowIfNull(sectors);
        this.sectors = sectors.ToArray();
        if (this.sectors.Select(x => x.Id).Distinct(StringComparer.OrdinalIgnoreCase).Count() != this.sectors.Count)
            throw new ArgumentException("Sector IDs must be unique.", nameof(sectors));
        foreach (var sector in this.sectors)
        {
            if (string.IsNullOrWhiteSpace(sector.Id) || sector.Boundary.Count < 3 ||
                sector.FloorFeet < 0 || sector.CeilingFeet <= sector.FloorFeet ||
                string.IsNullOrWhiteSpace(sector.Frequency))
                throw new ArgumentException($"Invalid sector definition: {sector.Id}", nameof(sectors));
        }
    }

    public IReadOnlyList<AccSector> GetAll() => sectors;

    public AccSector? FindById(string id) =>
        sectors.FirstOrDefault(x => string.Equals(x.Id, id, StringComparison.OrdinalIgnoreCase));

    public AccSector? FindFor(GeoPoint point, double altitudeFeet) =>
        FindCovering(point, altitudeFeet).FirstOrDefault();

    // Keep the radar's stable first-match behavior. Authority transfers must
    // additionally detect ties, including overlaps between training regions.
    internal IEnumerable<AccSector> FindCovering(GeoPoint point, double altitudeFeet) =>
        sectors.Where(x => altitudeFeet >= x.FloorFeet && altitudeFeet < x.CeilingFeet &&
                Contains(x.Boundary, point))
            .OrderBy(x => x.CeilingFeet - x.FloorFeet);

    private static bool Contains(IReadOnlyList<GeoPoint> polygon, GeoPoint point)
    {
        var inside = false;
        for (int i = 0, j = polygon.Count - 1; i < polygon.Count; j = i++)
        {
            var a = polygon[i];
            var b = polygon[j];
            var crosses = (a.Longitude > point.Longitude) != (b.Longitude > point.Longitude) &&
                point.Latitude < (b.Latitude - a.Latitude) * (point.Longitude - a.Longitude) /
                ((b.Longitude - a.Longitude) == 0 ? double.Epsilon : (b.Longitude - a.Longitude)) + a.Latitude;
            if (crosses) inside = !inside;
        }
        return inside;
    }
}
