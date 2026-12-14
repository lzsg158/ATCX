using System.Text.Json;
using ATCX.Core.Acc;

namespace ATCX.Core.Airports;

/// <summary>
/// Imports an explicit GeoJSON FeatureCollection supplied by an operator.
/// It never upgrades the source to official/verified trust; review is a separate step.
/// Supported geometry: Point, LineString and Polygon (outer ring).
/// </summary>
public sealed class AirportGroundGeoJsonImporter
{
    public AirportGroundDataset Import(
        string airportIcao,
        string geoJson,
        string datasetVersion,
        string sourceName,
        string sourceUri,
        DateTimeOffset publishedAtUtc,
        DateTimeOffset? expiresAtUtc,
        DateTimeOffset? importedAtUtc = null)
    {
        if (string.IsNullOrWhiteSpace(airportIcao) || airportIcao.Trim().Length != 4)
            throw new ArgumentException("A four-character ICAO airport code is required.", nameof(airportIcao));
        if (string.IsNullOrWhiteSpace(geoJson))
            throw new ArgumentException("GeoJSON content is required.", nameof(geoJson));
        if (string.IsNullOrWhiteSpace(datasetVersion) || string.IsNullOrWhiteSpace(sourceName) ||
            string.IsNullOrWhiteSpace(sourceUri))
            throw new ArgumentException("Dataset version, source name and source URI are required.");
        if (expiresAtUtc is not null && expiresAtUtc <= publishedAtUtc)
            throw new ArgumentException("Dataset expiry must be later than publication time.", nameof(expiresAtUtc));

        using var document = JsonDocument.Parse(geoJson);
        var root = document.RootElement;
        if (root.ValueKind != JsonValueKind.Object ||
            !root.TryGetProperty("type", out var type) || type.GetString() != "FeatureCollection" ||
            !root.TryGetProperty("features", out var features) || features.ValueKind != JsonValueKind.Array)
            throw new InvalidDataException("Expected a GeoJSON FeatureCollection with a features array.");

        var parsed = new List<AirportFeature>();
        var ids = new HashSet<string>(StringComparer.Ordinal);
        foreach (var feature in features.EnumerateArray())
        {
            if (!feature.TryGetProperty("type", out var featureType) || featureType.GetString() != "Feature" ||
                !feature.TryGetProperty("properties", out var properties) ||
                properties.ValueKind != JsonValueKind.Object ||
                !feature.TryGetProperty("geometry", out var geometry) ||
                geometry.ValueKind != JsonValueKind.Object)
                throw new InvalidDataException("Each GeoJSON item must be a Feature with properties and geometry.");

            var id = ReadString(feature, "id") ?? ReadString(properties, "id");
            if (string.IsNullOrWhiteSpace(id))
                throw new InvalidDataException("Every airport feature must have a stable id.");
            if (!ids.Add(id))
                throw new InvalidDataException($"Duplicate airport feature id: {id}");

            var kindText = ReadString(properties, "feature_kind") ?? ReadString(properties, "kind");
            if (!TryParseKind(kindText, out var kind))
                throw new InvalidDataException($"Feature '{id}' has an unsupported or missing feature_kind.");
            var name = ReadString(properties, "name") ?? ReadString(properties, "ident") ?? id;
            var coordinates = ReadGeometry(geometry);
            var surface = ReadString(properties, "surface");
            var linkedTaxiwayId = ReadString(properties, "linked_taxiway_id");
            parsed.Add(new AirportFeature(id, kind, name, coordinates, surface, linkedTaxiwayId));
        }

        if (parsed.Count == 0)
            throw new InvalidDataException("The GeoJSON FeatureCollection contains no airport features.");

        var importedAt = (importedAtUtc ?? DateTimeOffset.UtcNow).ToUniversalTime();
        var provenance = new AirportDataProvenance(
            datasetVersion.Trim(), sourceName.Trim(), sourceUri.Trim(),
            publishedAtUtc.ToUniversalTime(), importedAt,
            expiresAtUtc?.ToUniversalTime(), AirportDataTrust.ImportedUnverified);
        return new AirportGroundDataset(airportIcao.Trim().ToUpperInvariant(), provenance, parsed);
    }

    private static IReadOnlyList<GeoPoint> ReadGeometry(JsonElement geometry)
    {
        var geometryType = ReadString(geometry, "type");
        if (!geometry.TryGetProperty("coordinates", out var coordinates))
            throw new InvalidDataException("GeoJSON geometry has no coordinates array.");

        JsonElement points = geometryType switch
        {
            "Point" => WrapPoint(coordinates),
            "LineString" => coordinates,
            "Polygon" => FirstPolygonRing(coordinates),
            _ => throw new InvalidDataException($"Unsupported GeoJSON geometry type '{geometryType}'.")
        };

        if (points.ValueKind != JsonValueKind.Array)
            throw new InvalidDataException("GeoJSON coordinates must be arrays.");
        var result = points.EnumerateArray().Select(ReadPoint).ToArray();
        if (result.Length == 0 ||
            (geometryType == "LineString" && result.Length < 2) ||
            (geometryType == "Polygon" && result.Length < 4))
            throw new InvalidDataException("Airport feature geometry has too few coordinates.");
        return result;
    }

    private static JsonElement WrapPoint(JsonElement point)
    {
        if (point.ValueKind != JsonValueKind.Array) throw new InvalidDataException("Point coordinates must be an array.");
        using var doc = JsonDocument.Parse("[" + point.GetRawText() + "]");
        return doc.RootElement.Clone();
    }

    private static JsonElement FirstPolygonRing(JsonElement polygon)
    {
        if (polygon.ValueKind != JsonValueKind.Array || polygon.GetArrayLength() == 0)
            throw new InvalidDataException("Polygon coordinates must contain an outer ring.");
        return polygon[0];
    }

    private static GeoPoint ReadPoint(JsonElement coordinate)
    {
        if (coordinate.ValueKind != JsonValueKind.Array || coordinate.GetArrayLength() < 2)
            throw new InvalidDataException("A GeoJSON coordinate must contain longitude and latitude.");
        var longitude = ReadFiniteNumber(coordinate[0]);
        var latitude = ReadFiniteNumber(coordinate[1]);
        if (latitude is < -90 or > 90 || longitude is < -180 or > 180)
            throw new InvalidDataException("GeoJSON coordinate is outside WGS84 latitude/longitude bounds.");
        return new GeoPoint(latitude, longitude);
    }

    private static double ReadFiniteNumber(JsonElement value)
    {
        if (value.ValueKind != JsonValueKind.Number || !value.TryGetDouble(out var number) ||
            !double.IsFinite(number))
            throw new InvalidDataException("GeoJSON coordinates must be finite numbers.");
        return number;
    }

    private static string? ReadString(JsonElement element, string property) =>
        element.TryGetProperty(property, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : element.TryGetProperty(property, out value) && value.ValueKind == JsonValueKind.Number
                ? value.GetRawText()
                : null;

    private static bool TryParseKind(string? value, out AirportFeatureKind kind)
    {
        var normalized = (value ?? string.Empty).Replace("_", string.Empty, StringComparison.Ordinal)
            .Replace("-", string.Empty, StringComparison.Ordinal)
            .Replace(" ", string.Empty, StringComparison.Ordinal);
        foreach (var candidate in Enum.GetValues<AirportFeatureKind>())
        {
            var name = candidate.ToString();
            if (string.Equals(name, normalized, StringComparison.OrdinalIgnoreCase) ||
                (candidate == AirportFeatureKind.HoldShortPoint && normalized.Equals("HoldShort", StringComparison.OrdinalIgnoreCase)) ||
                (candidate == AirportFeatureKind.RestrictedArea && normalized.Equals("Restricted", StringComparison.OrdinalIgnoreCase)))
            {
                kind = candidate;
                return true;
            }
        }
        kind = default;
        return false;
    }
}
