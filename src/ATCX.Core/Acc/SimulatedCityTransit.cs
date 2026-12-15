using ATCX.Core.Continuity;

namespace ATCX.Core.Acc;

// Deliberately not a SimulatedCityCall: an estimated, already departed city cannot be spoken or tuned.
public sealed record SimulatedCityTransit(string CityId, string Name, string Channel);

public sealed partial class SimulatedCityBoundaryIndex
{
    private readonly record struct Cut(double T, Point A, Point B);

    // Only invoked between two uniquely resolved samples from one live track.
    // null = no defensible segment; empty = no complete intermediate city.
    internal IReadOnlyList<SimulatedCityTransit>? Trace(
        (double Latitude, double Longitude) from, FlightSample previous,
        (double Latitude, double Longitude) to, FlightSample current)
    {
        var a = new Point(from.Longitude, from.Latitude);
        var b = new Point(to.Longitude, to.Latitude);
        var seconds = (current.At - previous.At).TotalSeconds;
        if (seconds is <= 0 or > 3 || previous.GroundSpeedKnots <= 0 || current.GroundSpeedKnots <= 0 ||
            Math.Abs(a.X - b.X) > 0.1 || Math.Max(Math.Abs(a.Y), Math.Abs(b.Y)) > 80) return null;

        // Conservative simulation guard, not navigation: reject slews and long segments.
        var dx = (b.X - a.X) * Math.Cos((a.Y + b.Y) * Math.PI / 360);
        var dy = b.Y - a.Y;
        var meters = Math.Sqrt(dx * dx + dy * dy) * 111195;
        var reachable = Math.Max(previous.GroundSpeedKnots, current.GroundSpeedKnots) * 1852 / 3600 * seconds;
        if (meters > 1500 || meters > reachable * 1.25 + 5) return null;
        if (a == b) return [];

        var candidates = new List<Entry>();
        var cuts = new List<Cut>();
        var remaining = 32768;
        var west = Math.Min(a.X, b.X) - Epsilon;
        var east = Math.Max(a.X, b.X) + Epsilon;
        var south = Math.Min(a.Y, b.Y) - Epsilon;
        var north = Math.Max(a.Y, b.Y) + Epsilon;
        foreach (var entry in entries)
        {
            var outer = entry.Rings[0];
            if (outer.West > east) break;
            if (outer.East < west || outer.South > north || outer.North < south) continue;
            candidates.Add(entry);
            foreach (var ring in entry.Rings)
            {
                if ((remaining -= ring.Points.Length) < 0) return null;
                for (var i = 1; i < ring.Points.Length; i++)
                {
                    var p = ring.Points[i - 1];
                    var q = ring.Points[i];
                    if (Math.Max(p.X,q.X) < west || Math.Min(p.X,q.X) > east ||
                        Math.Max(p.Y,q.Y) < south || Math.Min(p.Y,q.Y) > north) continue;
                    var pSide = Side(a,b,p);
                    var qSide = Side(a,b,q);
                    var aSide = Side(p,q,a);
                    var bSide = Side(p,q,b);
                    // A vertex, tangent or collinear contact is not a robust interior crossing.
                    if ((pSide == 0 && Within(a,b,p)) || (qSide == 0 && Within(a,b,q)) ||
                        (aSide == 0 && Within(p,q,a)) || (bSide == 0 && Within(p,q,b))) return null;
                    if (pSide * qSide >= 0 || aSide * bSide >= 0) continue;
                    var start = Cross(p,q,a);
                    var t = start / (start - Cross(p,q,b));
                    if (!(t > 0 && t < 1) || cuts.Count >= 64) return null;
                    cuts.Add(new(t,p,q));
                }
            }
        }
        if (cuts.Count == 0) return [];
        if (cuts.Count % 2 != 0) return null;
        cuts.Sort((x,y) => x.T.CompareTo(y.T));

        // Every transition must have a coincident exit and entry. Do not round away
        // a gap, tiny overlap or different pair of crossing lines by grouping nearby T values.
        var cities = new List<SimulatedCityTransit>();
        var lower = 0d;
        for (var i = 0; i <= cuts.Count; i += 2)
        {
            var upper = 1d;
            if (i < cuts.Count)
            {
                var exit = cuts[i];
                var next = cuts[i + 1];
                if (Math.Abs(exit.T - next.T) > 1e-9 ||
                    Cross(exit.A,exit.B,next.A) != 0 || Cross(exit.A,exit.B,next.B) != 0) return null;
                upper = exit.T;
            }
            if (upper - lower <= 1e-9) return null;
            var t = (lower + upper) / 2;
            var mid = new Point(a.X + t * (b.X - a.X), a.Y + t * (b.Y - a.Y));
            SimulatedCity? city = null;
            foreach (var entry in candidates)
            {
                var hit = Locate(entry, mid);
                if (hit == Hit.Outside) continue;
                if (hit != Hit.Inside || city is not null) return null;
                city = entry.City;
            }
            if (city is null) return null;
            if (i != 0 && i != cuts.Count)
                cities.Add(new(city.Id, city.Name.EndsWith('市') ? city.Name[..^1] : city.Name, city.Channels[0]));
            lower = upper;
        }
        return cities.AsReadOnly();
    }

    private static double Cross(Point a, Point b, Point p) =>
        (b.X-a.X)*(p.Y-a.Y) - (b.Y-a.Y)*(p.X-a.X);
}
