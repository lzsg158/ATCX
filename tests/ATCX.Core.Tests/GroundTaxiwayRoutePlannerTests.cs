using ATCX.Core.Acc;
using ATCX.Core.Airports;
using Xunit;

namespace ATCX.Core.Tests;

public sealed class GroundTaxiwayRoutePlannerTests
{
    private static readonly DateTimeOffset Now = DateTimeOffset.UtcNow;
    private const string Version = "airport-data-2026.12";

    private static AirportGroundDataset Dataset() => new("ZBAD",
        new AirportDataProvenance(Version, "verified test fixture", "test://fixture",
            Now, Now, Now.AddDays(30), AirportDataTrust.VerifiedOfficial),
        [new AirportFeature("TWY-A", AirportFeatureKind.Taxiway, "A",
            [new GeoPoint(39.5, 116.4), new GeoPoint(39.501, 116.401)])]);

    private static AirportTaxiwayNetwork Network() => new("ZBAD", Version,
        [
            new TaxiwayGraphNode("A", new GeoPoint(39.5, 116.4)),
            new TaxiwayGraphNode("B", new GeoPoint(39.5005, 116.4005)),
            new TaxiwayGraphNode("C", new GeoPoint(39.501, 116.401), true, "18L"),
            new TaxiwayGraphNode("D", new GeoPoint(39.5, 116.401))
        ],
        [
            new TaxiwayGraphEdge("A", "B", "TWY-A"),
            new TaxiwayGraphEdge("B", "C", "TWY-A"),
            new TaxiwayGraphEdge("A", "D", "TWY-A"),
            new TaxiwayGraphEdge("D", "C", "TWY-A")
        ]);

    [Fact]
    public void PlansShortestPathFromRealGraphAndPreservesHoldShortNode()
    {
        var result = new GroundTaxiwayRoutePlanner().Plan(Dataset(), Network(),
            new GeoPoint(39.5, 116.4), new GeoPoint(39.501, 116.401), "TAXI-1");

        Assert.True(result.Success);
        Assert.NotNull(result.Route);
        Assert.Equal(new[] { "A", "B", "C" }, result.Route!.Nodes.Select(n => n.Ident));
        Assert.True(result.Route.Nodes[^1].IsHoldShort);
        Assert.Equal("18L", result.Route.Nodes[^1].RunwayIdent);
        Assert.Equal(Version, result.Route.DatasetVersion);
    }

    [Fact]
    public void RejectsDisconnectedTaxiwayGraph()
    {
        var graph = Network() with { Edges = [new TaxiwayGraphEdge("A", "B", "TWY-A")] };
        var result = new GroundTaxiwayRoutePlanner().Plan(Dataset(), graph,
            new GeoPoint(39.5, 116.4), new GeoPoint(39.501, 116.401), "TAXI-1");
        Assert.False(result.Success);
        Assert.Null(result.Route);
    }

    [Fact]
    public void RejectsGraphVersionMismatch()
    {
        var result = new GroundTaxiwayRoutePlanner().Plan(Dataset(),
            Network() with { DatasetVersion = "old" },
            new GeoPoint(39.5, 116.4), new GeoPoint(39.501, 116.401), "TAXI-1");
        Assert.False(result.Success);
    }

    [Fact]
    public void RejectsPointsTooFarFromKnownTaxiwayNodes()
    {
        var result = new GroundTaxiwayRoutePlanner().Plan(Dataset(), Network(),
            new GeoPoint(39.52, 116.42), new GeoPoint(39.501, 116.401), "TAXI-1");
        Assert.False(result.Success);
    }

    [Fact]
    public void RejectsEdgesReferencingUnknownTaxiwayFeature()
    {
        var graph = Network() with
        {
            Edges = [new TaxiwayGraphEdge("A", "B", "SYNTHETIC-TWY")]
        };
        var result = new GroundTaxiwayRoutePlanner().Plan(Dataset(), graph,
            new GeoPoint(39.5, 116.4), new GeoPoint(39.5005, 116.4005), "TAXI-1");
        Assert.False(result.Success);
    }
}
