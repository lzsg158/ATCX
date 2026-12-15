using ATCX.Core.Acc;

namespace ATCX.Core.Airports;

/// <summary>Explicit, source-derived taxiway graph. No airport geometry is generated here.</summary>
public sealed record TaxiwayGraphNode(
    string Id, GeoPoint Position, bool IsHoldShort = false, string? RunwayIdent = null);

public sealed record TaxiwayGraphEdge(
    string FromNodeId, string ToNodeId, string TaxiwayIdent, bool Bidirectional = true);

public sealed record AirportTaxiwayNetwork(
    string AirportIcao, string DatasetVersion,
    IReadOnlyList<TaxiwayGraphNode> Nodes,
    IReadOnlyList<TaxiwayGraphEdge> Edges);

public sealed record GroundRoutePlanningResult(
    bool Success, GroundRoute? Route, string Status);

/// <summary>
/// Shortest-path planner over explicitly supplied taxiway topology.
/// Edge costs are geodesic distances calculated from the supplied node coordinates.
/// </summary>
public sealed class GroundTaxiwayRoutePlanner
{
    public GroundRoutePlanningResult Plan(
        AirportGroundDataset dataset,
        AirportTaxiwayNetwork network,
        GeoPoint aircraftPosition,
        GeoPoint destinationPosition,
        string routeId,
        double maximumSnapDistanceMeters = 250)
    {
        ArgumentNullException.ThrowIfNull(dataset);
        ArgumentNullException.ThrowIfNull(network);
        ArgumentNullException.ThrowIfNull(aircraftPosition);
        ArgumentNullException.ThrowIfNull(destinationPosition);

        if (!string.Equals(dataset.AirportIcao, network.AirportIcao, StringComparison.OrdinalIgnoreCase) ||
            !string.Equals(dataset.Provenance.DatasetVersion, network.DatasetVersion, StringComparison.Ordinal))
            return Failed("机场数据与滑行道拓扑版本不一致。");
        if (!dataset.IsFresh(DateTimeOffset.UtcNow))
            return Failed("机场地面数据已过期，不能规划路线。");
        if (!Valid(aircraftPosition) || !Valid(destinationPosition) ||
            !double.IsFinite(maximumSnapDistanceMeters) || maximumSnapDistanceMeters <= 0)
            return Failed("起点、终点或吸附距离无效。");
        if (network.Nodes.Count < 2 || network.Edges.Count == 0 ||
            network.Nodes.Any(n => n is null || string.IsNullOrWhiteSpace(n.Id) || !Valid(n.Position)) ||
            network.Nodes.Select(n => n.Id).Distinct(StringComparer.Ordinal).Count() != network.Nodes.Count)
            return Failed("滑行道拓扑节点缺失、重复或坐标无效。");

        var nodes = network.Nodes.ToDictionary(n => n.Id, StringComparer.Ordinal);
        // Training planner only; a taxi edge is not a runway crossing clearance.
        // Use the same closed borders and hold buffer as GroundDeployment.
        if (dataset.Features.Any(f => f is null || f.Geometry is null || f.Geometry.Any(p => !Valid(p))))
            return Failed("机场几何数据包含无效坐标。");
        var barriers = dataset.Features.Where(f => f.Kind is AirportFeatureKind.Runway or AirportFeatureKind.RestrictedArea).ToArray();
        if (barriers.Any(f => !GroundBoundary.Polygon(f.Geometry)))
            return Failed("跑道或限制区域缺少可靠边界。");
        var holds = network.Nodes.Where(n => n.IsHoldShort).Select(n => n.Position).ToHashSet();
        if (dataset.Features.Any(f => f.Kind == AirportFeatureKind.HoldShortPoint &&
            (f.Geometry.Count != 1 || !holds.Contains(f.Geometry[0]))))
            return Failed("机场等待点与滑行道拓扑不一致。");
        bool Blocked(GeoPoint from, GeoPoint to, TaxiwayGraphNode? terminal = null) =>
            barriers.Any(f => GroundBoundary.Intersects(from, to, f.Geometry)) ||
            holds.Any(p => !(terminal is { IsHoldShort: true } && terminal.Position == p) &&
                GroundBoundary.Distance(p, from, to) <= 25);

        var taxiwayIds = dataset.Features.Where(f => f.Kind == AirportFeatureKind.Taxiway)
            .SelectMany(f => new[] { f.Id, f.Name }).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var adjacency = nodes.Keys.ToDictionary(id => id, _ => new List<(string To, double Cost, string Taxiway)>(),
            StringComparer.Ordinal);

        foreach (var edge in network.Edges)
        {
            if (edge is null || string.IsNullOrWhiteSpace(edge.FromNodeId) || string.IsNullOrWhiteSpace(edge.ToNodeId) ||
                !nodes.ContainsKey(edge.FromNodeId) || !nodes.ContainsKey(edge.ToNodeId) ||
                edge.FromNodeId == edge.ToNodeId || string.IsNullOrWhiteSpace(edge.TaxiwayIdent) ||
                !taxiwayIds.Contains(edge.TaxiwayIdent))
                return Failed("拓扑边引用未知节点或未在机场数据中登记的滑行道。");

            var cost = DistanceMeters(nodes[edge.FromNodeId].Position, nodes[edge.ToNodeId].Position);
            if (!double.IsFinite(cost) || cost <= 0) return Failed("拓扑边长度无效。");
            var from = nodes[edge.FromNodeId];
            var to = nodes[edge.ToNodeId];
            if (!from.IsHoldShort && !Blocked(from.Position, to.Position, to))
                adjacency[from.Id].Add((to.Id, cost, edge.TaxiwayIdent));
            if (edge.Bidirectional && !to.IsHoldShort && !Blocked(to.Position, from.Position, from))
                adjacency[to.Id].Add((from.Id, cost, edge.TaxiwayIdent));
        }

        var start = Snap(aircraftPosition);
        var finish = Snap(destinationPosition);
        if (start.Distance > maximumSnapDistanceMeters || finish.Distance > maximumSnapDistanceMeters)
            return Failed("飞机或目的地距离已知滑行道节点过远，无法安全吸附到路线。");
        // Snapping must not silently move the aircraft or the destination through a boundary.
        if (Blocked(aircraftPosition, start.Node.Position) ||
            Blocked(finish.Node.Position, destinationPosition, finish.Node))
            return Failed("起点或终点吸附越过安全边界。");
        if (start.Node.Id == finish.Node.Id)
            return Failed("起点与目的地吸附到同一个拓扑节点。");

        var distances = nodes.Keys.ToDictionary(id => id, _ => double.PositiveInfinity, StringComparer.Ordinal);
        var previous = new Dictionary<string, (string NodeId, string Taxiway)>(StringComparer.Ordinal);
        var queue = new PriorityQueue<string, double>();
        distances[start.Node.Id] = 0;
        queue.Enqueue(start.Node.Id, 0);

        while (queue.TryDequeue(out var current, out var priority))
        {
            if (priority > distances[current]) continue;
            if (current == finish.Node.Id) break;
            foreach (var edge in adjacency[current])
            {
                var candidate = priority + edge.Cost;
                if (candidate >= distances[edge.To]) continue;
                distances[edge.To] = candidate;
                previous[edge.To] = (current, edge.Taxiway);
                queue.Enqueue(edge.To, candidate);
            }
        }

        if (!double.IsFinite(distances[finish.Node.Id]))
            return Failed("滑行道拓扑中起点与目的地不连通。");

        var path = new List<string> { finish.Node.Id };
        while (path[^1] != start.Node.Id)
        {
            if (!previous.TryGetValue(path[^1], out var step))
                return Failed("路线回溯失败，未生成可用路线。");
            path.Add(step.NodeId);
        }
        path.Reverse();

        var routeNodes = path.Select((id, index) =>
        {
            var node = nodes[id];
            var taxiway = index == 0 ? null : previous[id].Taxiway;
            return new GroundRouteNode(node.Id, node.Position, taxiway, node.IsHoldShort, node.RunwayIdent);
        }).ToArray();

        return new GroundRoutePlanningResult(true,
            new GroundRoute(dataset.AirportIcao, routeId, Array.AsReadOnly(routeNodes), dataset.Provenance.DatasetVersion),
            $"已根据滑行道拓扑规划 {routeNodes.Length} 个节点。");

        (TaxiwayGraphNode Node, double Distance) Snap(GeoPoint point) =>
            network.Nodes.Select(n => (Node: n, Distance: DistanceMeters(point, n.Position)))
                .OrderBy(x => x.Distance).First();

        static GroundRoutePlanningResult Failed(string status) => new(false, null, status);
    }

    private static bool Valid(GeoPoint? point) =>
        point is not null && double.IsFinite(point.Latitude) && point.Latitude is >= -90 and <= 90 &&
        double.IsFinite(point.Longitude) && point.Longitude is >= -180 and <= 180;

    private static double DistanceMeters(GeoPoint a, GeoPoint b)
    {
        const double radius = 6371008.8;
        var lat1 = a.Latitude * Math.PI / 180;
        var lat2 = b.Latitude * Math.PI / 180;
        var deltaLat = (b.Latitude - a.Latitude) * Math.PI / 180;
        var deltaLon = (b.Longitude - a.Longitude) * Math.PI / 180;
        var h = Math.Pow(Math.Sin(deltaLat / 2), 2) +
            Math.Cos(lat1) * Math.Cos(lat2) * Math.Pow(Math.Sin(deltaLon / 2), 2);
        return radius * 2 * Math.Asin(Math.Min(1, Math.Sqrt(h)));
    }
}
