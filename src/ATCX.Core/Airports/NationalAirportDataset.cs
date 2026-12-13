using ATCX.Core.Acc;

namespace ATCX.Core.Airports;

public sealed record NationalAirportRecord(
    string Ident, string? IcaoCode, string? IataCode, string Name,
    string Type, string? Municipality, string RegionCode, string CountryCode,
    GeoPoint Position, double? ElevationFeet, bool Closed);

public sealed record NationalRunwayRecord(
    string AirportIdent, int? LengthFeet, int? WidthFeet, string? Surface,
    bool Closed, string? LowEndIdent, string? HighEndIdent,
    double? LowEndHeading, double? HighEndHeading);

public sealed record NationalFrequencyRecord(
    string AirportIdent, string Type, string? Description, double FrequencyMhz);

public sealed record NationalNavaidRecord(
    string Ident, string Name, string Type, double FrequencyKhz,
    GeoPoint Position, string? AssociatedAirport);

public sealed record NationalAirportDataset(
    IReadOnlyList<NationalAirportRecord> Airports,
    IReadOnlyList<NationalRunwayRecord> Runways,
    IReadOnlyList<NationalFrequencyRecord> Frequencies,
    IReadOnlyList<NationalNavaidRecord> Navaids)
{
    public static readonly string[] IncludedRegionCodes = ["CN", "HK", "MO", "TW"];

    public IReadOnlyList<NationalAirportRecord> GetAirports(string? regionCode = null) =>
        Airports.Where(x => regionCode is null ||
            string.Equals(x.CountryCode, regionCode, StringComparison.OrdinalIgnoreCase)).ToArray();

    public IReadOnlyList<NationalRunwayRecord> GetRunways(string airportIdent) =>
        Runways.Where(x => string.Equals(x.AirportIdent, airportIdent, StringComparison.OrdinalIgnoreCase)).ToArray();

    public IReadOnlyList<NationalFrequencyRecord> GetFrequencies(string airportIdent) =>
        Frequencies.Where(x => string.Equals(x.AirportIdent, airportIdent, StringComparison.OrdinalIgnoreCase)).ToArray();

    public IReadOnlyList<NationalAirportPoint> ToAirspacePoints() =>
        Airports.Where(x => !x.Closed).Select(x =>
            new NationalAirportPoint(x.Ident, x.CountryCode, x.Position)).ToArray();
}
