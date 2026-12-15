using System.Security.Cryptography;
using System.Text.Json;
using ATCX.Core.Acc;
using ATCX.Core.Continuity;
using ATCX.Core.Control;
using ATCX.Core.Engine;

namespace ATCX.Core.Airports;

// Attach a trusted data-service method, never take an approval bit from JSON.
// The digest covers geometry, topology and the exact ordered routes together.
public delegate bool GroundReview(string region, string airport, string version, string airac,
    string sha256, DateTimeOffset now);

public enum GroundLeg { Pushback, TaxiOut, TaxiIn }
public sealed record GroundPath(string Id, GroundLeg Leg, IReadOnlyList<string> NodeIds);
public sealed record GroundPackage(string Region, string Airac, string SourceName, string SourceUri,
    DateTimeOffset Published, DateTimeOffset Expires, string GeoJson, AirportTaxiwayNetwork Network,
    IReadOnlyList<GroundPath> Paths);

/// <summary>Load, activate and roll back reviewed simulator geometry. Never mints an ATC clearance.
/// Mutation is serialized on the flight loop. Keep the external review service current.</summary>
public sealed class GroundDeployment(GroundReview review)
{
    private sealed record Bundle(GroundPackage Input, string Digest, AirportGroundDataset Dataset,
        Dictionary<string, (GroundLeg Leg, GroundRoute Route)> Routes);
    private Bundle? active, previous;
    private DateTimeOffset watermark;
    internal DateTimeOffset Activated { get; private set; }
    public long Revision { get; private set; }
    public string? CurrentVersion => active?.Dataset.Provenance.DatasetVersion;

    public bool Activate(ReadOnlySpan<byte> bytes, DateTimeOffset now)
    {
        if (now < watermark || bytes.Length is 0 or > 8388608) return false;
        watermark = now;
        try
        {
            // Parse the same owned bytes that are hashed, not a mutable source array.
            var copy = bytes.ToArray();
            var input = JsonSerializer.Deserialize<GroundPackage>(copy,
                new JsonSerializerOptions { MaxDepth = 16, UnmappedMemberHandling =
                    System.Text.Json.Serialization.JsonUnmappedMemberHandling.Disallow });
            if (input?.Network is not { } graph || graph.AirportIcao is not { Length: 4 } ||
                !graph.AirportIcao.All(char.IsAsciiLetterUpper) || !NavigationEvidence.Valid(input.Airac) ||
                input.Region is not ("CN" or "HK" or "MO" or "TW") ||
                string.IsNullOrWhiteSpace(graph.DatasetVersion) || input.Published > now || input.Expires <= now ||
                input.Paths is not { Count: > 0 and <= 1024 } || graph.Nodes is not { Count: >= 2 and <= 30000 }
                || graph.Edges is not { Count: > 0 and <= 60000 }) return false;
            var hash = Convert.ToHexString(SHA256.HashData(copy));
            if (!Approved(input, hash, now)) return false;
            var imported = new AirportGroundGeoJsonImporter().Import(graph.AirportIcao, input.GeoJson,
                graph.DatasetVersion, input.SourceName, input.SourceUri, input.Published, input.Expires, now);
            if (imported.Provenance.DatasetVersion != graph.DatasetVersion) return false;
            // Keep GeoJSON importer trust: reviewed simulator eligibility never changes legal provenance.
            var data = imported with { Features = Array.AsReadOnly(imported.Features.Select(f =>
                f with { Geometry = Array.AsReadOnly(f.Geometry.ToArray()) }).ToArray()) };
            var routes = Index(graph, input.Paths, data);
            if (routes is null || active?.Digest == hash) return false;
            (previous, active) = (active, new(input, hash, data, routes));
            Activated = now;
            Revision++;
            return true;
        }
        catch (Exception ex) when (ex is JsonException or ArgumentException or InvalidOperationException
            or InvalidDataException or FormatException or OverflowException) { return false; }
    }

    public bool Rollback(DateTimeOffset now)
    {
        if (now < watermark || previous is not { } prior || !Approved(prior.Input, prior.Digest, now))
            return false;
        (previous, active) = (active, prior);
        Activated = watermark = now;
        Revision++;
        return true;
    }

    private bool Approved(GroundPackage package, string digest, DateTimeOffset now)
    {
        try
        {
            return package.Published <= now && now < package.Expires &&
                review(package.Region, package.Network.AirportIcao, package.Network.DatasetVersion,
                    package.Airac, digest, now);
        }
        catch (Exception) { return false; } // Never expose errors or substitute an older source.
    }

    public AirportGroundDataset? Current(DateTimeOffset now)
    {
        if (now < watermark || active is null) return null;
        watermark = now;
        if (Approved(active.Input, active.Digest, now)) return active.Dataset;
        // A revoked or expired package needs explicit fresh activation.
        active = null;
        Revision++;
        return null;
    }

    public GroundRoute? Resolve(FlightIdentity flight, FlightPhase phase, ClearanceInstruction instruction,
        DateTimeOffset now)
    {
        if (Current(now) is not { } data || instruction.Route is not { } id ||
            instruction.Runway is not null || instruction.AltitudeFeet is not null ||
            !active!.Routes.TryGetValue(id, out var item)) return null;
        var airport = phase == FlightPhase.TaxiIn ? flight.Destination : flight.Origin;
        if (data.AirportIcao != airport) return null;
        return (item.Leg, instruction.Kind, phase) switch
        {
            (GroundLeg.Pushback, ClearanceKind.Pushback, FlightPhase.AtStand or FlightPhase.Pushback) => item.Route,
            (GroundLeg.TaxiOut, ClearanceKind.Taxi, FlightPhase.TaxiOut or FlightPhase.Pushback) => item.Route,
            (GroundLeg.TaxiIn, ClearanceKind.Taxi, FlightPhase.TaxiIn) => item.Route,
            _ => null
        };
    }

    private static Dictionary<string, (GroundLeg, GroundRoute)>? Index(AirportTaxiwayNetwork graph,
        IReadOnlyList<GroundPath> paths, AirportGroundDataset data)
    {
        static bool Valid(GeoPoint? p) => p is { Latitude: >= -90 and <= 90, Longitude: >= -180 and <= 180 };
        if (graph.Nodes.Any(n => n is null || string.IsNullOrWhiteSpace(n.Id) || !Valid(n.Position)) ||
            graph.Nodes.Select(n => n.Position).Distinct().Count() != graph.Nodes.Count) return null;
        var nodes = graph.Nodes.ToDictionary(n => n.Id, StringComparer.Ordinal);
        var features = data.Features.ToDictionary(f => f.Id, StringComparer.Ordinal);
        var runways = data.Features.Where(f => f.Kind == AirportFeatureKind.Runway).ToArray();
        var barriers = data.Features.Where(f => f.Kind is AirportFeatureKind.Runway or AirportFeatureKind.RestrictedArea).ToArray();
        if (runways.Length == 0 || runways.Any(r => !RunwaySafetyGate.Identified(data.AirportIcao, r.Name)) ||
            barriers.Any(f => !GroundBoundary.Polygon(f.Geometry))) return null;

        foreach (var feature in data.Features.Where(f => f.Kind is AirportFeatureKind.HoldShortPoint or AirportFeatureKind.Stand))
            if (feature.Geometry.Count != 1 || !nodes.TryGetValue(feature.Id, out var n) ||
                n.Position != feature.Geometry[0] || n.IsHoldShort != (feature.Kind == AirportFeatureKind.HoldShortPoint))
                return null;
        foreach (var n in graph.Nodes.Where(n => n.IsHoldShort))
            if (features.GetValueOrDefault(n.Id)?.Kind != AirportFeatureKind.HoldShortPoint ||
                !runways.Any(r => r.Name == n.RunwayIdent)) return null;

        var edges = new Dictionary<(string, string), string>();
        foreach (var e in graph.Edges)
        {
            if (e is null || string.IsNullOrWhiteSpace(e.FromNodeId) || string.IsNullOrWhiteSpace(e.ToNodeId)
                || string.IsNullOrWhiteSpace(e.TaxiwayIdent) || !nodes.ContainsKey(e.FromNodeId)
                || !nodes.ContainsKey(e.ToNodeId) || e.FromNodeId == e.ToNodeId ||
                features.GetValueOrDefault(e.TaxiwayIdent)?.Kind != AirportFeatureKind.Taxiway ||
                !edges.TryAdd((e.FromNodeId, e.ToNodeId), e.TaxiwayIdent) ||
                e.Bidirectional && !edges.TryAdd((e.ToNodeId, e.FromNodeId), e.TaxiwayIdent)) return null;
        }
        // Accept exactly the reviewed ordered path; never recompute an authorized leg as
        // a shortest path or silently skip a hold. Crossing is a separate Tower operation.
        var routes = new Dictionary<string, (GroundLeg, GroundRoute)>(StringComparer.Ordinal);
        var holds = graph.Nodes.Where(n => n.IsHoldShort).ToArray();
        foreach (var path in paths)
        {
            if (path is null || path.NodeIds is not { Count: >= 2 and <= 512 } ||
                path.NodeIds.Distinct().Count() != path.NodeIds.Count || !Enum.IsDefined(path.Leg) ||
                path.Id is not { Length: > 0 and <= 64 } || !char.IsAsciiLetterOrDigit(path.Id[0]) ||
                !path.Id.All(c => char.IsAsciiLetterUpper(c) || char.IsAsciiDigit(c) || c is '-' or '/')) return null;
            var route = new List<GroundRouteNode>();
            foreach (var id in path.NodeIds)
            {
                if (string.IsNullOrWhiteSpace(id) || !nodes.TryGetValue(id, out var n)) return null;
                string? taxi = null;
                if (route.Count > 0)
                {
                    var last = route[^1];
                    if (last.IsHoldShort || !edges.TryGetValue((last.Ident, id), out taxi) ||
                        barriers.Any(f => GroundBoundary.Intersects(last.Position, n.Position, f.Geometry)) ||
                        holds.Any(h => h.Id != id && GroundBoundary.Distance(h.Position, last.Position, n.Position) <= 25))
                        return null;
                }
                route.Add(new(n.Id, n.Position, taxi, n.IsHoldShort, n.RunwayIdent));
            }
            if (path.Leg == GroundLeg.Pushback && features.GetValueOrDefault(route[0].Ident)?.Kind != AirportFeatureKind.Stand ||
                path.Leg == GroundLeg.TaxiIn && features.GetValueOrDefault(route[^1].Ident)?.Kind != AirportFeatureKind.Stand ||
                path.Leg == GroundLeg.TaxiOut && !route[^1].IsHoldShort) return null;
            if (!routes.TryAdd(path.Id, (path.Leg, new(graph.AirportIcao, path.Id, route.AsReadOnly(), graph.DatasetVersion))))
                return null;
        }
        return routes;
    }
}
