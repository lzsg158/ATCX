using ATCX.Core.Acc;
using ATCX.Core.Airports;
using Xunit;

namespace ATCX.Core.Tests;

// Entirely synthetic. Not an active scenery feed and never passed to the live map.
public sealed class GroundPlannerBoundaryTests
{
    private static readonly GeoPoint Start = new(0,0), Stop = new(0,.001), End = new(0,.002);
    private static readonly TaxiwayGraphNode[] Nodes = [new("A",Start),new("B",Stop,true,"18"),new("C",End)];
    private static readonly TaxiwayGraphEdge[] Edges = [new("A","B","T"),new("B","C","T"),new("A","C","T")];
    private static readonly GeoPoint[] Ring = [
        new(-.0002,.0004),new(-.0002,.0006),new(.0002,.0006),new(.0002,.0004),new(-.0002,.0004)];

    private static GroundRoutePlanningResult Plan(TaxiwayGraphNode[] nodes, TaxiwayGraphEdge[] edges,
        GeoPoint start, GeoPoint end, params AirportFeature[] extra)
    {
        var now = DateTimeOffset.UtcNow;
        var dataset = new AirportGroundDataset("TEST",
            new("V","Fixture","local://test",now,now,now.AddDays(1),AirportDataTrust.SyntheticTraining),
            [new("T",AirportFeatureKind.Taxiway,"T",[Start,End]),..extra]);
        return new GroundTaxiwayRoutePlanner().Plan(dataset, new("TEST","V",nodes,edges), start, end,"R");
    }

    [Fact]
    public void HoldCanTerminateButCannotBeDepartedCrossedOrBypassed()
    {
        Assert.True(Plan(Nodes,Edges,Start,Stop).Success);
        Assert.True(Plan(Nodes,Edges,End,Stop).Success);
        Assert.False(Plan(Nodes,Edges,Stop,End).Success);
        Assert.False(Plan(Nodes,Edges,Start,End).Success);
        Assert.False(Plan(Nodes,Edges,End,Start).Success);
    }

    [Fact]
    public void UnflaggedDatasetHoldDisablesPlanning()
    {
        var nodes = new[] {Nodes[0],Nodes[2]};
        Assert.False(Plan(nodes,[Edges[2]],Start,End,
            new AirportFeature("H",AirportFeatureKind.HoldShortPoint,"H",[Stop])).Success);
    }

    [Theory]
    [InlineData(AirportFeatureKind.Runway)]
    [InlineData(AirportFeatureKind.RestrictedArea)]
    public void CannotCrossProtectedPolygonOrSnapThroughIt(AirportFeatureKind kind)
    {
        var barrier = new AirportFeature("R",kind,"R",Ring);
        var nodes = new[] {Nodes[0],Nodes[2]};
        Assert.False(Plan(nodes,[Edges[2]],Start,End,barrier).Success);
        Assert.False(Plan(nodes,[Edges[2]],Start,End,barrier with { Geometry=Ring[..^1] }).Success);
        var snapBarrier = barrier with { Geometry=Ring.Select(p=>new GeoPoint(p.Latitude,p.Longitude-.0008)).ToArray() };
        Assert.False(Plan(nodes,[Edges[2]],new(0,-.0005),End,snapBarrier).Success);
        Assert.False(Plan(nodes,[Edges[2]],End,new(0,-.0005),snapBarrier).Success);
    }

    [Fact]
    public void FindsSafeAlternativeInsteadOfShorterBlockedEdge()
    {
        var result = Plan([..Nodes,new("D",new(.001,.001))],
            [..Edges,new("A","D","T"),new("D","C","T")],Start,End,
            new AirportFeature("X",AirportFeatureKind.RestrictedArea,"X",Ring));
        Assert.True(result.Success);
        Assert.Equal(new[]{"A","D","C"},result.Route!.Nodes.Select(n=>n.Ident));
    }
}
