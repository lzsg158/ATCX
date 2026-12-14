using System.Text;\nusing System.Text.Json;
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
    string? Error = null);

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
            var fixes = JsonFixes(navlog, out var hasNavlog);

            var format = Property(root, "params") is null
                ? FlightPlanFormat.JsonLegacy : FlightPlanFormat.JsonV2;
            return new(true, format,
                new NavigationEvidence(origin, destination, cycle),
                Text(atc, "callsign", "flight_number"),
                Text(aircraft, "icao_code", "icao", "type"),
                hasNavlog, fixes);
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
            var fixes = navlog?.Elements().Where(x => NameIs(x, "fix"))
                .Select(x => ElementText(x, "ident")).Where(x => !string.IsNullOrWhiteSpace(x))
                .Select(x => x!).ToArray() ?? Array.Empty<string>();

            return new(true, FlightPlanFormat.Xml,
                new NavigationEvidence(origin, destination, cycle),
                ElementText(atc, "callsign", "flight_number"),
                ElementText(aircraft, "icao_code", "icao", "type"),
                navlog is not null, fixes);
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

    private static IReadOnlyList<string> JsonFixes(JsonElement? navlog, out bool hasNavlog)
    {
        hasNavlog = navlog.HasValue;
        if (!navlog.HasValue) return Array.Empty<string>();
        var value = navlog.Value;
        if (value.ValueKind == JsonValueKind.Object)
            value = Property(value, "fix") ?? value;
        if (value.ValueKind == JsonValueKind.Array)
            return value.EnumerateArray().Select(x => Text(x, "ident"))
                .Where(x => !string.IsNullOrWhiteSpace(x)).Select(x => x!).ToArray();
        if (value.ValueKind == JsonValueKind.Object)
        {
            var ident = Text(value, "ident");
            return string.IsNullOrWhiteSpace(ident) ? Array.Empty<string>() : [ident];
        }
        return Array.Empty<string>();
    }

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
