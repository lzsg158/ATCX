using System.Security.Cryptography;
using System.Text.Json;

namespace ATCX.Core.Acc;

/// <summary>Local, unverified administrative polygons for simulated announcements only.
/// No nearest-city guess, frequency, airport, sector, handoff or clearance authority.
/// Source and license are declarations, not independently attested facts.</summary>
public sealed partial class SimulatedCityBoundaryIndex
{
    public const int MaximumBytes = 32 * 1024 * 1024;
    private readonly Entry[] entries;
    public int CityCount { get; }
    public IReadOnlyList<string> MissingCityIds { get; }
    public string Sha256 { get; }
    public string Source { get; }
    public string License { get; }
    public string Version { get; }
    public DateTimeOffset EffectiveUtc { get; }
    public DateTimeOffset ExpiresUtc { get; }

    private readonly record struct Point(double X, double Y);
    private sealed record Ring(Point[] Points, double West, double South, double East, double North);
    private sealed record Entry(SimulatedCity City, Ring[] Rings);
    private enum Hit { Outside, Inside, Edge }

    private SimulatedCityBoundaryIndex(JsonElement root, string digest)
    {
        Fields(root, "type", "atcx", "features");
        Require(Text(root,"type") == "FeatureCollection");
        var meta = root.GetProperty("atcx");
        Fields(meta,"source","license","version","effectiveUtc","expiresUtc","crs");
        Require(Text(meta,"crs") == "WGS84");
        Source = Text(meta,"source");
        Require(Uri.TryCreate(Source, UriKind.Absolute, out var uri) && uri.Scheme == "https" &&
            uri.UserInfo.Length == 0 && uri.Query.Length == 0 && uri.Fragment.Length == 0);
        License = Text(meta,"license");
        Version = Text(meta,"version");
        EffectiveUtc = Time(meta,"effectiveUtc");
        ExpiresUtc = Time(meta,"expiresUtc");
        Require(EffectiveUtc < ExpiresUtc);
        Sha256 = digest;

        var roster = SimulatedCityDirectory.LoadDefault();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var polygons = new List<Entry>();
        var budget = new Budget();
        var features = root.GetProperty("features");
        Require(features.GetArrayLength() > 0 && features.GetArrayLength() <= roster.Cities.Count);
        foreach (var feature in features.EnumerateArray())
        {
            Fields(feature,"type","properties","geometry");
            Require(Text(feature,"type") == "Feature");
            var properties = feature.GetProperty("properties");
            Fields(properties,"city_id");
            var id = Text(properties,"city_id");
            if (roster.FindById(id) is not { } city || city.Id != id || !seen.Add(id))
                throw new InvalidDataException("Unknown, noncanonical or repeated city_id.");
            var geometry = feature.GetProperty("geometry");
            Fields(geometry,"type","coordinates");
            var coordinates = geometry.GetProperty("coordinates");
            var first = polygons.Count;
            switch (Text(geometry,"type"))
            {
                case "Polygon": Add(coordinates); break;
                case "MultiPolygon":
                    Require(coordinates.GetArrayLength() is > 0 and <= 256);
                    foreach (var part in coordinates.EnumerateArray()) Add(part);
                    break;
                default: throw new InvalidDataException("Expected Polygon or MultiPolygon.");
            }

            void Add(JsonElement part)
            {
                Require(polygons.Count < 8192 && part.GetArrayLength() is > 0 and <= 128);
                var rings = part.EnumerateArray().Select(r => ReadRing(r,budget)).ToArray();
                for (var i = 1; i < rings.Length; i++)
                {
                    // Holes must be strictly interior, pairwise disjoint and not nested.
                    Require(Locate(rings[0],rings[i].Points[0]) == Hit.Inside);
                    for (var j = 0; j < i; j++)
                    {
                        DisjointEdges(rings[i],rings[j],budget);
                        if (j > 0) Require(Locate(rings[i],rings[j].Points[0]) == Hit.Outside &&
                            Locate(rings[j],rings[i].Points[0]) == Hit.Outside);
                    }
                }
                var entry = new Entry(city,rings);
                for (var i = first; i < polygons.Count; i++)
                {
                    var other = polygons[i];
                    Require(Locate(other,rings[0].Points[0]) == Hit.Outside &&
                        Locate(entry,other.Rings[0].Points[0]) == Hit.Outside);
                    foreach (var a in other.Rings)
                        foreach (var b in rings) DisjointEdges(a,b,budget);
                }
                polygons.Add(entry);
            }
        }
        CityCount = seen.Count;
        MissingCityIds = Array.AsReadOnly(roster.Cities.Select(c => c.Id).Where(id => !seen.Contains(id)).ToArray());
        entries = polygons.OrderBy(p => p.Rings[0].West).ToArray();
    }

    public static SimulatedCityBoundaryIndex Load(Stream input)
    {
        ArgumentNullException.ThrowIfNull(input);
        using var buffer = new MemoryStream();
        var block = new byte[65536];
        int count;
        while ((count = input.Read(block,0,block.Length)) != 0)
        {
            Require(buffer.Length + count <= MaximumBytes);
            buffer.Write(block,0,count);
        }
        var bytes = buffer.GetBuffer().AsMemory(0,(int)buffer.Length);
        try
        {
            using var json = JsonDocument.Parse(bytes,new JsonDocumentOptions { MaxDepth = 12 });
            return new(json.RootElement,Convert.ToHexString(SHA256.HashData(bytes.Span)));
        }
        catch (Exception e) when (e is JsonException or InvalidOperationException or FormatException or OverflowException)
        {
            throw new InvalidDataException("Malformed city boundary package.",e);
        }
    }

    public SimulatedCity? Resolve(double latitude, double longitude, DateTimeOffset now)
    {
        var point = new Point(longitude,latitude);
        if (!Valid(point) || now < EffectiveUtc || now >= ExpiresUtc) return null;
        SimulatedCity? result = null;
        foreach (var entry in entries)
        {
            if (entry.Rings[0].West > longitude + Epsilon) break;
            var hit = Locate(entry,point);
            if (hit == Hit.Outside) continue;
            if (hit == Hit.Edge || result != null) return null;
            result = entry.City;
        }
        return result;
    }

    private static Hit Locate(Entry entry, Point point)
    {
        var outer = Locate(entry.Rings[0],point);
        if (outer != Hit.Inside) return outer;
        for (var i = 1; i < entry.Rings.Length; i++)
        {
            var hole = Locate(entry.Rings[i],point);
            if (hole != Hit.Outside) return hole == Hit.Edge ? Hit.Edge : Hit.Outside;
        }
        return Hit.Inside;
    }

    private const double Epsilon = 1e-9;
    private static Hit Locate(Ring ring, Point p)
    {
        if (p.X < ring.West - Epsilon || p.X > ring.East + Epsilon ||
            p.Y < ring.South - Epsilon || p.Y > ring.North + Epsilon) return Hit.Outside;
        bool inside = false;
        for (var i = 1; i < ring.Points.Length; i++)
        {
            var a = ring.Points[i-1]; var b = ring.Points[i];
            var side = Side(a,b,p);
            if (side == 0 && Within(a,b,p)) return Hit.Edge;
            if ((a.Y > p.Y) != (b.Y > p.Y) && (side > 0) == (b.Y > a.Y)) inside = !inside;
        }
        return inside ? Hit.Inside : Hit.Outside;
    }

    private static int Side(Point a, Point b, Point p)
    {
        var dx = b.X-a.X; var dy = b.Y-a.Y;
        var d = dx*(p.Y-a.Y) - dy*(p.X-a.X);
        return Math.Abs(d) <= Epsilon*(Math.Abs(dx)+Math.Abs(dy)) ? 0 : Math.Sign(d);
    }
    private static bool Within(Point a, Point b, Point p) =>
        p.X >= Math.Min(a.X,b.X)-Epsilon && p.X <= Math.Max(a.X,b.X)+Epsilon &&
        p.Y >= Math.Min(a.Y,b.Y)-Epsilon && p.Y <= Math.Max(a.Y,b.Y)+Epsilon;

    // Pair budget also limits pathological dense or intersecting geometry.
    private sealed class Budget { public int Vertices = 500_000, Pairs = 20_000_000; }
    private static Ring ReadRing(JsonElement json, Budget budget)
    {
        int count = json.GetArrayLength();
        Require(count is >= 4 and <= 8192 && (budget.Vertices -= count) >= 0);
        var points = new Point[count];
        int index = 0;
        foreach (var pair in json.EnumerateArray())
        {
            Require(pair.GetArrayLength() == 2);
            var p = new Point(pair[0].GetDouble(),pair[1].GetDouble());
            Require(Valid(p));
            points[index++] = p;
        }
        Require(points[0] == points[^1] && points.Distinct().Count() == count-1);
        double area = 0;
        for (var i = 0; i < count-1; i++)
        {
            var a = points[i]; var b = points[i+1]; var c = points[(i+2)%(count-1)];
            Require(!Within(a,a,b) && Math.Abs(a.X-b.X) < 180);
            Require(Side(a,b,c) != 0 || (!Within(a,b,c) && !Within(b,c,a)));
            area += (a.X-points[0].X)*(b.Y-points[0].Y) - (a.Y-points[0].Y)*(b.X-points[0].X);
        }
        Require(Math.Abs(area) > 1e-12);
        var ring = new Ring(points,points.Min(p=>p.X),points.Min(p=>p.Y),points.Max(p=>p.X),points.Max(p=>p.Y));
        DisjointEdges(ring,ring,budget);
        return ring;
    }

    private static void DisjointEdges(Ring first, Ring second, Budget budget)
    {
        if (first.West > second.East + Epsilon || first.East < second.West - Epsilon ||
            first.South > second.North + Epsilon || first.North < second.South - Epsilon) return;
        var same = ReferenceEquals(first,second);
        var p = first.Points; var q = second.Points;
        // Sweep the west edge of each segment. Ordinary rings need only local
        // comparisons; a deliberately dense input still has a hard work limit.
        var order = Enumerable.Range(1,q.Length-1).OrderBy(i => Math.Min(q[i-1].X,q[i].X)).ToArray();
        for (var k = 0; k < p.Length-1; k++)
        {
            var i = same ? order[k] : k+1;
            var a = p[i-1]; var b = p[i];
            for (var l = same ? k+1 : 0; l < order.Length; l++)
            {
                var j = order[l];
                var c = q[j-1]; var d = q[j];
                if (Math.Min(c.X,d.X) > Math.Max(a.X,b.X)+Epsilon) break;
                if (same && (Math.Abs(i-j) == 1 || Math.Abs(i-j) == p.Length-2)) continue;
                Require(--budget.Pairs >= 0);
                if (Math.Max(a.X,b.X)+Epsilon < Math.Min(c.X,d.X) || Math.Max(c.X,d.X)+Epsilon < Math.Min(a.X,b.X) ||
                    Math.Max(a.Y,b.Y)+Epsilon < Math.Min(c.Y,d.Y) || Math.Max(c.Y,d.Y)+Epsilon < Math.Min(a.Y,b.Y)) continue;
                var ac = Side(a,b,c); var ad = Side(a,b,d); var ca = Side(c,d,a); var cb = Side(c,d,b);
                Require(!(ac*ad < 0 && ca*cb < 0 || ac == 0 && Within(a,b,c) || ad == 0 && Within(a,b,d) ||
                    ca == 0 && Within(c,d,a) || cb == 0 && Within(c,d,b)));
            }
        }
    }

    private static bool Valid(Point p) => p.X is >= -180 and <= 180 && p.Y is >= -90 and <= 90;
    private static void Fields(JsonElement node, params string[] names)
    {
        var allowed = names.ToHashSet(StringComparer.Ordinal);
        foreach (var field in node.EnumerateObject()) Require(allowed.Remove(field.Name));
        Require(allowed.Count == 0);
    }
    private static string Text(JsonElement node, string name)
    {
        var value = node.GetProperty(name).GetString();
        if (value is not { Length: > 0 and <= 512 } || value.Trim() != value || value.Any(char.IsControl))
            throw new InvalidDataException("Invalid city boundary metadata.");
        return value;
    }
    private static DateTimeOffset Time(JsonElement meta, string name)
    {
        Require(Text(meta,name).EndsWith('Z'));
        return meta.GetProperty(name).GetDateTimeOffset();
    }
    private static void Require(bool valid)
    {
        if (!valid) throw new InvalidDataException("Invalid or unsupported city boundary geometry or metadata.");
    }
}
