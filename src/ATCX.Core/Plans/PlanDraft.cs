using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;
using ATCX.Core.Continuity;

namespace ATCX.Core.Plans;

public sealed record ImportedIdentity(FlightPlanFormat Format, string? Origin, string? Destination,
    string? Callsign, string? Aircraft);

/// <summary>The route string may contain airways and DCT. Never treat its tokens as verified fixes.</summary>
public sealed record PlanDraft(FlightPlanImportResult Plan, string Route, bool IsManual)
{
    // Unedited OFPs keep the original fields in Plan. A derived manual draft preserves
    // only their provenance, separately from the pilot's selection. Omit null for v1 cache hashes.
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public ImportedIdentity? DerivedFrom { get; init; }

    internal const int MaxBytes = 8 * 1024 * 1024;
    public bool HasEndpoints => Plan.Navigation is { } nav && Airport(nav.Origin) && Airport(nav.Destination);
    private static bool Airport(string? value) => value != null && Regex.IsMatch(value, @"\A[A-Za-z]{4}\z");

    internal static async Task<string> ReadLimitedAsync(Stream stream, CancellationToken token)
    {
        var buffer = new byte[32768];
        using var bytes = new MemoryStream();
        while (true)
        {
            var count = await stream.ReadAsync(buffer.AsMemory(), token).ConfigureAwait(false);
            if (count == 0) break;
            if (bytes.Length + count > MaxBytes) throw new InvalidDataException("计划超过 8 MiB。");
            bytes.Write(buffer, 0, count);
        }
        bytes.Position = 0;
        using var reader = new StreamReader(bytes, new UTF8Encoding(false, true), detectEncodingFromByteOrderMarks: true);
        return await reader.ReadToEndAsync(token).ConfigureAwait(false);
    }

    public static async Task<PlanDraft> LoadAsync(string path, CancellationToken token)
    {
        await using var source = File.OpenRead(path);
        var text = await ReadLimitedAsync(source, token).ConfigureAwait(false);
        return Import(text);
    }

    public static PlanDraft Import(string content)
    {
        var plan = FlightPlanCompatibility.Parse(content);
        if (!plan.IsValid) throw new InvalidDataException(plan.Error ?? "无法读取计划。");
        var route = ReadRoute(content.TrimStart('\uFEFF', ' ', '\r', '\n', '\t'), plan.Format);
        return new(plan, Normalize(string.IsNullOrWhiteSpace(route)
            ? string.Join(" ", plan.FixIdents) : route), false);
    }

    public PlanDraft Edit(FlightIdentity flight, string text)
    {
        var route = Normalize(text);
        static bool Same(string? declared, string? selected) =>
            !string.IsNullOrWhiteSpace(declared) &&
            string.Equals(declared.Trim(), selected?.Trim(), StringComparison.OrdinalIgnoreCase);

        if (Same(Plan.Navigation.Origin, flight.Origin) && Same(Plan.Navigation.Destination, flight.Destination) &&
            Same(Plan.Callsign, flight.Callsign) && Same(Plan.Aircraft, flight.Aircraft) && route == Route)
            return this;

        var source = IsManual ? DerivedFrom : new ImportedIdentity(Plan.Format,
            Plan.Navigation.Origin, Plan.Navigation.Destination, Plan.Callsign, Plan.Aircraft);
        return Manual(flight, route) with { DerivedFrom = source };
    }

    public static PlanDraft Manual(FlightIdentity flight, string text)
    {
        var route = Normalize(text);
        if (!Airport(flight.Origin) || !Airport(flight.Destination) ||
            !Regex.IsMatch(route, @"\A[A-Z0-9/+.\- ]{1,8192}\z") || !route.Any(char.IsAsciiLetterOrDigit))
            throw new ArgumentException("请输入两场四字码和有效航路文本，最长 8192 个字符。");
        // Replacing the route invalidates all navlog geometry, procedure and cycle evidence.
        return new(new FlightPlanImportResult(true, FlightPlanFormat.Unknown,
            new(flight.Origin.ToUpperInvariant(), flight.Destination.ToUpperInvariant()),
            flight.Callsign, flight.Aircraft, false, Array.Empty<string>()), route, true);
    }

    private static string Normalize(string text) =>
        string.Join(" ", text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)).ToUpperInvariant();

    private static string? ReadRoute(string text, FlightPlanFormat format)
    {
        if (format == FlightPlanFormat.Xml)
        {
            using var reader = XmlReader.Create(new StringReader(text),
                new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null });
            var root = XDocument.Load(reader).Root;
            var section = root?.Elements().FirstOrDefault(x => x.Name.LocalName.Equals("general", StringComparison.OrdinalIgnoreCase));
            return section?.Elements().FirstOrDefault(x => x.Name.LocalName.Equals("route", StringComparison.OrdinalIgnoreCase))?.Value;
        }
        static JsonElement Find(JsonElement parent, string key)
        {
            if (parent.ValueKind == JsonValueKind.Object)
                foreach (var field in parent.EnumerateObject())
                    if (field.Name.Equals(key, StringComparison.OrdinalIgnoreCase)) return field.Value;
            return default;
        }
        using var json = JsonDocument.Parse(text);
        var ofp = Find(json.RootElement, "ofp");
        var general = Find(ofp.ValueKind == JsonValueKind.Object ? ofp : json.RootElement, "general");
        var route = Find(general, "route");
        return route.ValueKind == JsonValueKind.String ? route.GetString() : null;
    }
}
