using ATCX.Core.Acc;

namespace ATCX.Core.Airports;

// Only local airport-scale geometry. Safety fences include edges and vertices.
internal static class GroundBoundary
{
    private static double Side(GeoPoint a, GeoPoint b, GeoPoint p) =>
        (b.Longitude - a.Longitude) * (p.Latitude - a.Latitude) -
        (b.Latitude - a.Latitude) * (p.Longitude - a.Longitude);

    public static double Distance(GeoPoint p, GeoPoint start, GeoPoint end)
    {
        var lon = 111195 * Math.Cos(p.Latitude * Math.PI / 180);
        var x = (start.Longitude - p.Longitude) * lon;
        var y = (start.Latitude - p.Latitude) * 111195;
        var dx = (end.Longitude - start.Longitude) * lon;
        var dy = (end.Latitude - start.Latitude) * 111195;
        var d = dx * dx + dy * dy;
        var t = d == 0 ? 0 : Math.Clamp(-(dx * x + dy * y) / d, 0, 1);
        return Math.Sqrt(Math.Pow(x + t * dx, 2) + Math.Pow(y + t * dy, 2));
    }

    private static bool Touch(GeoPoint a, GeoPoint b, GeoPoint c, GeoPoint d) =>
        Distance(a, c, d) <= 0.25 || Distance(b, c, d) <= 0.25 ||
        Distance(c, a, b) <= 0.25 || Distance(d, a, b) <= 0.25 ||
        Side(a, b, c) * Side(a, b, d) < 0 && Side(c, d, a) * Side(c, d, b) < 0;

    public static bool Polygon(IReadOnlyList<GeoPoint> ring)
    {
        if (ring.Count is < 4 or > 2048 || ring[0] != ring[^1] ||
            ring.Take(ring.Count - 1).Distinct().Count() != ring.Count - 1) return false;
        double twiceArea = 0;
        for (int i = 0; i < ring.Count - 1; i++)
        {
            twiceArea += Side(ring[0], ring[i], ring[i + 1]);
            for (int j = i + 2; j < ring.Count - 1; j++)
            {
                if (i == 0 && j == ring.Count - 2) continue;
                if (Touch(ring[i], ring[i + 1], ring[j], ring[j + 1])) return false;
            }
        }
        return Math.Abs(twiceArea) > 1e-12;
    }

    public static bool Intersects(GeoPoint a, GeoPoint b, IReadOnlyList<GeoPoint> ring)
    {
        bool inside = false;
        for (int i = 0, j = ring.Count - 1; i < ring.Count; j = i++)
        {
            var p = ring[j]; var q = ring[i];
            if (Touch(a, b, p, q)) return true;
            if ((p.Latitude > a.Latitude) != (q.Latitude > a.Latitude) &&
                a.Longitude < (q.Longitude - p.Longitude) * (a.Latitude - p.Latitude) /
                    (q.Latitude - p.Latitude) + p.Longitude) inside = !inside;
        }
        return inside;
    }
}
