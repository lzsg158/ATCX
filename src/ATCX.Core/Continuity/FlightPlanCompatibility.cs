using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Xml;
using System.Xml.Linq;

namespace ATCX.Core.Continuity;

public enum FlightPlanFormat { Unknown, JsonV2, JsonLegacy, Xml }

/// <summary>
/// Offline importer for SimBrief OFP JSON/XML and partial legacy plan documents.
/// Extracted labels are evidence only: this class never creates a route or procedure clearance.
/// </summary>
public sealed record FlightPlanImportResult(
    bool IsValid,
    FlightPlanFormat Format,
    NavigationEvidence Navigation,
    string? Callsign,
    string? Aircraft,
    bool HasNavlog,
    IReadOnlyList<string> FixIdents,
    string? Error = null,
    IReadOnlyList<RouteFixEvidence>? FixEvidence = null)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? DepartureRunway { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? ArrivalRunway { get; init; }
}

public static class FlightPlanCompatibility
{
    public static FlightPlanImportResult Parse(string content)
    {
        if (content is null)
            return Invalid("Flight plan is empty.");
        if (Encoding.UTF8.GetByteCount(content) > 8 * 1024 * 1024)
            return Invalid("Flight plan exceeds the 8 MB import limit.");
        if (string.IsNullOrWhiteSpace(content))
            return Invalid("Flight plan is empty.");

        var trimmed = content.TrimStart('\uFEFF', ' ', '\t', '\r', '\n');
        return trimmed.StartsWith("<", StringComparison.Ordinal)
            ? ParseXml(trimmed)
            : ParseJson(trimmed);
    }

    private static FlightPlanImportResult ParseJson(string content)
    {
        try
        {
            using var document = JsonDocument.Parse(content);
            if (document.RootElement.ValueKind != JsonValueKind.Object)
                return Invalid("JSON root must be an object.");

            var root = Property(document.RootElement, "ofp") is { ValueKind: JsonValueKind.Object } wrapped
                ? wrapped : document.RootElement;
            var origin = Text(Section(root, "origin"), "icao_code", "icao", "ident");
            var destination = Text(Section(root, "destination"), "icao_code", "icao", "ident");
            var parameters = Section(root, "params");
            var general = Section(root, "general");
            var cycle = Text(parameters, "airac") ?? Text(general, "airac") ?? Text(root, "airac");
            var atc = Section(root, "atc");
            var aircraft = Section(root, "aircraft");
            var navlog = Property(root, "navlog");
            var fixEvidence = JsonFixEvidence(navlog, out var gap);
            var fixes = fixEvidence.Select(f => f.Ident).ToArray();

            var format = Property(root, "params") is null
                ? FlightPlanFormat.JsonLegacy : FlightPlanFormat.JsonV2;
            return new(true, format,
                new NavigationEvidence(origin, destination, cycle, MissingFix: gap),
                Text(atc, "callsign", "flight_number"),
                Text(aircraft, "icao_code", "icao", "type"),
                navlog.HasValue, fixes, FixEvidence: fixEvidence)
            {
                DepartureRunway = Text(Section(root, "origin"), "plan_rwy"),
                ArrivalRunway = Text(Section(root, "destination"), "plan_rwy")
            };
        }
        catch (JsonException)
        {
            return Invalid("Malformed JSON flight plan.");
        }
    }

    private static FlightPlanImportResult ParseXml(string content)
    {
        try
        {
            var settings = new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null };
            using var input = new StringReader(content);
            using var reader = XmlReader.Create(input, settings);
            var document = XDocument.Load(reader, LoadOptions.None);
            var root = document.Root;
            if (root is null) return Invalid("XML document has no root element.");

            var origin = ElementText(Child(root, "origin"), "icao_code", "icao", "ident");
            var destination = ElementText(Child(root, "destination"), "icao_code", "icao", "ident");
            var parameters = Child(root, "params");
            var general = Child(root, "general");
            var cycle = ElementText(parameters, "airac") ?? ElementText(general, "airac");
            var atc = Child(root, "atc");
            var aircraft = Child(root, "aircraft");
            var navlog = Child(root, "navlog");
            var fixElements = navlog?.Elements().Where(x => NameIs(x, "fix")).ToArray()
                ?? Array.Empty<XElement>();
            var gap = navlog is not null &&
                (navlog.Elements().Any(x => !NameIs(x, "fix")) ||
                 navlog.Nodes().OfType<XText>().Any(t => !string.IsNullOrWhiteSpace(t.Value)));
            var fixEvidence = new List<RouteFixEvidence>();
            foreach (var x in fixElements)
            {
                var ident = ElementText(x, "ident");
                if (ident is null || !RouteCompatibility.ValidIdent(ident))
                {
                    gap = true;
                    continue;
                }
                fixEvidence.Add(new RouteFixEvidence(ident,
                    ParseCoordinate(ElementText(x, "pos_lat", "lat", "latitude"), 90),
                    ParseCoordinate(ElementText(x, "pos_long", "lon", "long", "longitude"), 180),
                    ElementText(x, "region", "country_code"),
                    ElementText(x, "type", "facility_type")));
            }
            var fixes = fixEvidence.Select(f => f.Ident).ToArray();

            return new(true, FlightPlanFormat.Xml,
                new NavigationEvidence(origin, destination, cycle, MissingFix: gap),
                ElementText(atc, "callsign", "flight_number"),
                ElementText(aircraft, "icao_code", "icao", "type"),
                navlog is not null, fixes, FixEvidence: fixEvidence)
            {
                DepartureRunway = ElementText(Child(root, "origin"), "plan_rwy"),
                ArrivalRunway = ElementText(Child(root, "destination"), "plan_rwy")
            };
        }
        catch (XmlException)
        {
            return Invalid("Malformed or unsafe XML flight plan.");
        }
        catch (InvalidOperationException)
        {
            return Invalid("Flight plan XML could not be read.");
        }
    }

    private static IReadOnlyList<RouteFixEvidence> JsonFixEvidence(JsonElement? navlog, out bool gap)
    {
        gap = false;
        if (!navlog.HasValue) return Array.Empty<RouteFixEvidence>();
        var value = navlog.Value;
        if (value.ValueKind == JsonValueKind.Object)
            value = Property(value, "fix") ?? value;
        if (value.ValueKind is not (JsonValueKind.Array or JsonValueKind.Object))
        {
            gap = true;
            return Array.Empty<RouteFixEvidence>();
        }
        IEnumerable<JsonElement> items = value.ValueKind == JsonValueKind.Array
            ? value.EnumerateArray() : new[] { value };
        var result = new List<RouteFixEvidence>();
        foreach (var item in items)
        {
            var ident = Text(item, "ident");
            if (ident is null || !RouteCompatibility.ValidIdent(ident))
            {
                gap = true;
                continue;
            }
            result.Add(new RouteFixEvidence(ident,
                ParseCoordinate(Text(item, "pos_lat", "lat", "latitude"), 90),
                ParseCoordinate(Text(item, "pos_long", "lon", "long", "longitude"), 180),
                Text(item, "region", "country_code"),
                Text(item, "type", "facility_type")));
        }
        return result;
    }

    private static double? ParseCoordinate(string? value, int limit) =>
        double.TryParse(value, System.Globalization.NumberStyles.Float,
            System.Globalization.CultureInfo.InvariantCulture, out var result) &&
        Math.Abs(result) <= limit ? result : null;

    private static FlightPlanImportResult Invalid(string error) =>
        new(false, FlightPlanFormat.Unknown, new(), null, null, false, Array.Empty<string>(), error);

    private static JsonElement? Section(JsonElement root, string name)
    {
        var value = Property(root, name);
        return value is { ValueKind: JsonValueKind.Object } section ? section : null;
    }

    private static JsonElement? Property(JsonElement? element, string name) =>
        element.HasValue ? Property(element.Value, name) : null;

    private static JsonElement? Property(JsonElement element, string name)
    {
        if (element.ValueKind != JsonValueKind.Object) return null;
        foreach (var property in element.EnumerateObject())
            if (Normalize(property.Name) == Normalize(name)) return property.Value;
        return null;
    }

    private static string? Text(JsonElement? element, params string[] names)
    {
        if (!element.HasValue) return null;
        foreach (var name in names)
        {
            var value = Property(element.Value, name);
            if (value.HasValue && value.Value.ValueKind is JsonValueKind.String or JsonValueKind.Number)
            {
                var text = value.Value.ToString().Trim();
                if (text.Length > 0) return text;
            }
        }
        return null;
    }

    private static XElement? Child(XElement? element, string name) =>
        element?.Elements().FirstOrDefault(x => NameIs(x, name));

    private static string? ElementText(XElement? element, params string[] names)
    {
        if (element is null) return null;
        foreach (var name in names)
        {
            var child = element.Elements().FirstOrDefault(x => NameIs(x, name));
            var value = child?.Value.Trim();
            if (!string.IsNullOrWhiteSpace(value)) return value;
        }
        return null;
    }

    private static bool NameIs(XElement element, string name) =>
        Normalize(element.Name.LocalName) == Normalize(name);

    private static string Normalize(string value) =>
        new(value.Where(char.IsLetterOrDigit).Select(char.ToLowerInvariant).ToArray());
}
