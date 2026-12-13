using System.Globalization;
using ATCX.Core.Acc;

namespace ATCX.Core.Airports;

/// <summary>
/// Imports the user-provided OurAirports CSV exports. It filters to CN/HK/MO/TW
/// and joins runways/frequencies by airport_ident. No external data access required.
/// </summary>
public sealed class OurAirportsCsvImporter
{
    public NationalAirportDataset Import(
        TextReader airportsCsv, TextReader runwaysCsv,
        TextReader frequenciesCsv, TextReader navaidsCsv)
    {
        ArgumentNullException.ThrowIfNull(airportsCsv);
        ArgumentNullException.ThrowIfNull(runwaysCsv);
        ArgumentNullException.ThrowIfNull(frequenciesCsv);
        ArgumentNullException.ThrowIfNull(navaidsCsv);

        var airportsRows = ReadRows(airportsCsv);
        var included = airportsRows.Select(row => new
        {
            Row = row,
            Country = Get(row, "iso_country")
        }).Where(x => NationalAirportDataset.IncludedRegionCodes.Contains(
            x.Country, StringComparer.OrdinalIgnoreCase)).ToArray();

        var airportRecords = included.Select(x => new NationalAirportRecord(
            Get(x.Row, "ident"), NullIfEmpty(Get(x.Row, "icao_code")),
            NullIfEmpty(Get(x.Row, "iata_code")), Get(x.Row, "name"),
            Get(x.Row, "type"), NullIfEmpty(Get(x.Row, "municipality")),
            Get(x.Row, "iso_region"), x.Country,
            new GeoPoint(Number(x.Row, "latitude_deg") ?? double.NaN, Number(x.Row, "longitude_deg") ?? double.NaN),
            Number(x.Row, "elevation_ft"), IsTrue(Get(x.Row, "closed")) ||
                string.Equals(Get(x.Row, "type"), "closed", StringComparison.OrdinalIgnoreCase)))
            .Where(x => !string.IsNullOrWhiteSpace(x.Ident) &&
                        NumberFromPosition(x.Position) &&
                        x.Position.Latitude is >= -90 and <= 90 &&
                        x.Position.Longitude is >= -180 and <= 180)
            .ToArray();

        var airportIdents = airportRecords.Select(x => x.Ident).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var runwayRecords = ReadRows(runwaysCsv)
            .Where(x => airportIdents.Contains(Get(x, "airport_ident")))
            .Select(x => new NationalRunwayRecord(Get(x, "airport_ident"),
                Integer(x, "length_ft"), Integer(x, "width_ft"), NullIfEmpty(Get(x, "surface")),
                IsTrue(Get(x, "closed")), NullIfEmpty(Get(x, "le_ident")), NullIfEmpty(Get(x, "he_ident")),
                Number(x, "le_heading_degT"), Number(x, "he_heading_degT"))).ToArray();

        var frequencyRecords = ReadRows(frequenciesCsv)
            .Where(x => airportIdents.Contains(Get(x, "airport_ident")))
            .Select(x => new NationalFrequencyRecord(Get(x, "airport_ident"), Get(x, "type"),
                NullIfEmpty(Get(x, "description")), Number(x, "frequency_mhz") ?? 0))
            .Where(x => x.FrequencyMhz > 0).ToArray();

        var navaidRecords = ReadRows(navaidsCsv)
            .Where(x => NationalAirportDataset.IncludedRegionCodes.Contains(Get(x, "iso_country"),
                StringComparer.OrdinalIgnoreCase))
            .Select(x => new NationalNavaidRecord(Get(x, "ident"), Get(x, "name"), Get(x, "type"),
                Number(x, "frequency_khz") ?? 0,
                new GeoPoint(Number(x, "latitude_deg") ?? double.NaN, Number(x, "longitude_deg") ?? double.NaN),
                NullIfEmpty(Get(x, "associated_airport"))))
            .Where(x => x.Position.Latitude is >= -90 and <= 90 &&
                        x.Position.Longitude is >= -180 and <= 180).ToArray();

        return new NationalAirportDataset(airportRecords, runwayRecords, frequencyRecords, navaidRecords);
    }

    private static List<Dictionary<string, string>> ReadRows(TextReader reader)
    {
        var rows = new List<Dictionary<string, string>>();
        var header = ParseCsvLine(reader.ReadLine() ?? throw new InvalidDataException("CSV header missing."));
        string? line;
        while ((line = reader.ReadLine()) is not null)
        {
            if (string.IsNullOrWhiteSpace(line)) continue;
            var values = ParseCsvLine(line);
            var row = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            for (var i = 0; i < header.Count; i++)
                row[header[i]] = i < values.Count ? values[i] : "";
            rows.Add(row);
        }
        return rows;
    }

    private static List<string> ParseCsvLine(string line)
    {
        var values = new List<string>();
        var value = new System.Text.StringBuilder();
        var quoted = false;
        for (var i = 0; i < line.Length; i++)
        {
            var c = line[i];
            if (c == '"')
            {
                if (quoted && i + 1 < line.Length && line[i + 1] == '"')
                {
                    value.Append('"'); i++;
                }
                else quoted = !quoted;
            }
            else if (c == ',' && !quoted)
            {
                values.Add(value.ToString()); value.Clear();
            }
            else value.Append(c);
        }
        values.Add(value.ToString());
        return values;
    }

    private static string Get(IReadOnlyDictionary<string, string> row, string key) =>
        row.TryGetValue(key, out var value) ? value.Trim() : "";
    private static string? NullIfEmpty(string value) => string.IsNullOrWhiteSpace(value) ? null : value;
    private static bool IsTrue(string value) => value.Equals("yes", StringComparison.OrdinalIgnoreCase) || value == "1" || value.Equals("true", StringComparison.OrdinalIgnoreCase);
    private static double? Number(IReadOnlyDictionary<string, string> row, string key) =>
        double.TryParse(Get(row, key), NumberStyles.Float, CultureInfo.InvariantCulture, out var value) && double.IsFinite(value) ? value : null;
    private static int? Integer(IReadOnlyDictionary<string, string> row, string key) =>
        int.TryParse(Get(row, key), NumberStyles.Integer, CultureInfo.InvariantCulture, out var value) ? value : null;
    private static bool NumberFromPosition(GeoPoint point) =>
        !double.IsNaN(point.Latitude) && !double.IsNaN(point.Longitude);
}
