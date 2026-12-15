using System.Globalization;
using System.Text;

namespace ATCX.Core.Acc;

public sealed record SimulatedCity(
    string Id, string Region, string Province, string Name, string Level, string Parent, int Slot)
{
    public IReadOnlyList<string> Channels => SimulatedChannelAllocator.City(Slot);
}

/// <summary>
/// A place-name index for synthetic channels only. It has no boundaries, coordinates,
/// frequencies in MHz or authority to select or hand off an actual sector.
/// </summary>
public sealed class SimulatedCityDirectory
{
    private const string Header = "city_id,region,province,city,level,parent,slot";
    private readonly Dictionary<string, SimulatedCity> byId;

    private SimulatedCityDirectory(List<SimulatedCity> cities)
    {
        Cities = cities.AsReadOnly();
        byId = cities.ToDictionary(city => city.Id, StringComparer.OrdinalIgnoreCase);
    }

    public IReadOnlyList<SimulatedCity> Cities { get; }

    public SimulatedCity? FindById(string id) =>
        string.IsNullOrWhiteSpace(id) ? null : byId.GetValueOrDefault(id.Trim());

    public static SimulatedCityDirectory LoadDefault()
    {
        using var stream = typeof(SimulatedCityDirectory).Assembly
            .GetManifestResourceStream("ATCX.SimulatedCities.csv")
            ?? throw new InvalidDataException("Missing embedded ATCX city roster.");
        using var reader = new StreamReader(stream, new UTF8Encoding(false, true));
        return Parse(reader);
    }

    /// <summary>
    /// Reads an unquoted seven-field roster. A slot belongs to its stable city ID;
    /// refreshing the roster must retain its slot and never recycle retired slots.
    /// </summary>
    public static SimulatedCityDirectory Parse(TextReader reader)
    {
        ArgumentNullException.ThrowIfNull(reader);
        if (reader.ReadLine() != Header)
            throw new InvalidDataException("Invalid ATCX city roster header.");

        var cities = new List<SimulatedCity>();
        var keys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var slots = new HashSet<int>();
        var locations = new HashSet<(string Region, string Province, string Parent, string Name)>();
        while (reader.ReadLine() is { } line)
        {
            var row = line.Split(',');
            if (row.Length != 7 || row.Any(x => x != x.Trim() || x.Contains('"') || x.Any(char.IsControl)) ||
                !ValidId(row[0], row[1]) || row[2].Length == 0 || row[3].Length == 0 ||
                row[4].Length == 0 ||
                !int.TryParse(row[6], NumberStyles.None, CultureInfo.InvariantCulture, out var slot) ||
                slot is < 0 or > SimulatedChannelAllocator.MaxCitySlot ||
                !keys.Add(row[0]) || !slots.Add(slot) || !locations.Add((row[1], row[2], row[5], row[3])))
                throw new InvalidDataException($"Invalid or duplicate ATCX city at line {cities.Count + 2}.");

            cities.Add(new SimulatedCity(row[0], row[1], row[2], row[3], row[4], row[5], slot));
        }

        if (cities.Count == 0)
            throw new InvalidDataException("Empty ATCX city roster.");
        return new SimulatedCityDirectory(cities);
    }

    private static bool ValidId(string id, string region) =>
        region switch
        {
            "CN" => id.Length == 9 && id.StartsWith("CN-", StringComparison.Ordinal) && id[3..].All(char.IsAsciiDigit),
            "HK" => id == "HK-810000",
            "MO" => id == "MO-820000",
            "TW" => id.Length == 6 && id.StartsWith("TW-", StringComparison.Ordinal) && id[3..].All(char.IsAsciiDigit),
            _ => false
        };
}
