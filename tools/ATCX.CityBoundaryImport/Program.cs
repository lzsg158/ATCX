using System.Security.Cryptography;
using System.Text.Json;
using ATCX.Core.Acc;
using NetTopologySuite.Geometries;

// Offline authoring tool. Input is a reviewed, pre-partitioned snapshot, not an
// arbitrary layer from which the program infers city names or administrative rank.
if (args.Length is not (3 or 4) || (args.Length == 4 && args[3] != "--allow-partial"))
{
    Console.Error.WriteLine("Usage: ATCX.CityBoundaryImport source.geojson review.json NEW.geojson [--allow-partial]");
    return 2;
}

try
{
    var source = ReadBounded(args[0], 64 * 1024 * 1024);
    var review = ReadBounded(args[1], 1024 * 1024);
    var digest = Convert.ToHexString(SHA256.HashData(source));
    using var manifest = Parse(review);
    var spec = manifest.RootElement;
    Fields(spec, "sha256", "reviewRef", "atcx", "idProperty", "mapping");
    Require(digest.Equals(Text(spec.GetProperty("sha256")), StringComparison.OrdinalIgnoreCase),
        "Snapshot SHA-256 differs from the review.");
    var reviewRef = Text(spec.GetProperty("reviewRef"));
    var key = Text(spec.GetProperty("idProperty"));
    var map = spec.GetProperty("mapping").EnumerateObject()
        .ToDictionary(p => p.Name, p => Text(p.Value), StringComparer.Ordinal);

    using var input = Parse(source);
    var root = input.RootElement;
    Fields(root, "type", "features", "bbox", "name");
    Require(Text(root.GetProperty("type")) == "FeatureCollection", "Expected FeatureCollection.");
    var features = root.GetProperty("features");
    Require(map.Count > 0 && map.Count <= SimulatedCityDirectory.LoadDefault().Cities.Count &&
        map.Count == features.GetArrayLength(), "Expected exactly one mapping per source feature.");

    var cities = new SortedDictionary<string, JsonElement>(StringComparer.Ordinal);
    foreach (var feature in features.EnumerateArray())
    {
        Fields(feature, "type", "properties", "geometry", "id", "bbox");
        Require(Text(feature.GetProperty("type")) == "Feature", "Expected Feature.");
        var id = Text(feature.GetProperty("properties").GetProperty(key));
        if (!map.Remove(id, out var cityId) || !cities.TryAdd(cityId, feature.GetProperty("geometry")))
            throw new InvalidDataException("Missing mapping, repeated source key or repeated city.");
    }

    // Only schema fields reach the application. Let the real importer enforce
    // the roster, topology, pair budget, WGS84 limits and metadata constraints.
    var output = JsonSerializer.SerializeToUtf8Bytes(new
    {
        type = "FeatureCollection", atcx = spec.GetProperty("atcx"),
        features = cities.Select(pair => new
        {
            type = "Feature", properties = new { city_id = pair.Key }, geometry = pair.Value
        })
    });
    using var stream = new MemoryStream(output, writable: false);
    var index = SimulatedCityBoundaryIndex.Load(stream);
    if (args.Length == 3 && index.MissingCityIds.Count != 0)
        throw new InvalidDataException($"Incomplete roster: {index.MissingCityIds.Count} missing; use --allow-partial only for reviewed subsets.");

    CheckPartition(cities);
    var now = DateTimeOffset.UtcNow;
    Require(index.EffectiveUtc <= now && now < index.ExpiresUtc, "Snapshot is not currently effective.");
    var report = JsonSerializer.Serialize(new
    {
        reviewRef, inputSha256 = digest, reviewSha256 = Convert.ToHexString(SHA256.HashData(review)),
        outputSha256 = index.Sha256, count = index.CityCount, missing = index.MissingCityIds
    });
    SaveNew(Path.GetFullPath(args[2]), output);
    Console.WriteLine(report);
    return 0;
}
catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException
    or JsonException or InvalidOperationException or KeyNotFoundException or ArgumentException
    or FormatException or OverflowException or TopologyException)
{
    Console.Error.WriteLine($"Import failed: {ex.Message}");
    return 1;
}

static void CheckPartition(SortedDictionary<string, JsonElement> cities)
{
    // DE-9IM interior/interior, not Overlaps(): containment and identical
    // polygons must also fail. Shared border points and edges are permissible.
    var factory = new GeometryFactory();
    var pieces = new List<(string City, Polygon Shape)>();
    LinearRing Ring(JsonElement ring) => factory.CreateLinearRing(ring.EnumerateArray()
        .Select(p => new Coordinate(p[0].GetDouble(), p[1].GetDouble())).ToArray());

    foreach (var (city, geometry) in cities)
    {
        var coords = geometry.GetProperty("coordinates");
        if (geometry.GetProperty("type").GetString() == "Polygon") Add(coords);
        else foreach (var part in coords.EnumerateArray()) Add(part);

        void Add(JsonElement part)
        {
            var polygon = factory.CreatePolygon(Ring(part[0]), part.EnumerateArray().Skip(1).Select(Ring).ToArray());
            Require(polygon.IsValid, $"Invalid polygon: {city}.");
            pieces.Add((city, polygon));
        }
    }

    var ordered = pieces.OrderBy(p => p.Shape.EnvelopeInternal.MinX).ToArray();
    long budget = 20_000_000;
    for (int i = 0; i < ordered.Length; i++)
    {
        var (city, a) = ordered[i];
        for (int j = i + 1; j < ordered.Length; j++)
        {
            var (other, b) = ordered[j];
            if (b.EnvelopeInternal.MinX > a.EnvelopeInternal.MaxX) break;
            if (city == other || !a.EnvelopeInternal.Intersects(b.EnvelopeInternal)) continue;
            Require((budget -= a.NumPoints + b.NumPoints) >= 0, "Excessive candidate pair complexity.");
            Require(!a.Relate(b, "T********"), $"Overlapping city interiors: {city}, {other}.");
        }
    }
}

static byte[] ReadBounded(string path, int limit)
{
    using var stream = File.OpenRead(path);
    var length = stream.Length;
    Require(length > 0 && length <= limit, "Invalid input size.");
    var buffer = new byte[(int)length];
    stream.ReadExactly(buffer);
    Require(stream.ReadByte() == -1, "Input changed while reading.");
    return buffer;
}

static JsonDocument Parse(byte[] data)
{
    var doc = JsonDocument.Parse(data, new JsonDocumentOptions { MaxDepth = 12 });
    try { Unique(doc.RootElement); return doc; }
    catch { doc.Dispose(); throw; }

    static void Unique(JsonElement node)
    {
        if (node.ValueKind == JsonValueKind.Object)
        {
            var keys = new HashSet<string>(StringComparer.Ordinal);
            foreach (var p in node.EnumerateObject())
            {
                Require(keys.Add(p.Name), "Duplicate JSON field.");
                Unique(p.Value);
            }
        }
        else if (node.ValueKind == JsonValueKind.Array)
            foreach (var item in node.EnumerateArray()) Unique(item);
    }
}

static void Fields(JsonElement obj, params string[] allowed)
{
    foreach (var p in obj.EnumerateObject())
        Require(allowed.Contains(p.Name, StringComparer.Ordinal), "Unexpected field or CRS declaration.");
}

static string Text(JsonElement item)
{
    var s = item.GetString();
    if (s is not { Length: > 0 and <= 512 } || s.Trim() != s || s.Any(char.IsControl))
        throw new InvalidDataException("Expected a nonempty canonical string.");
    return s;
}

static void SaveNew(string path, byte[] data)
{
    var temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
    var output = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None);
    try
    {
        using (output) output.Write(data);
        File.Move(temp, path, overwrite: false);
    }
    catch
    {
        File.Delete(temp);
        throw;
    }
}

static void Require(bool condition, string error)
{
    if (!condition) throw new InvalidDataException(error);
}
