using ATCX.Core.Acc;
using Xunit;

namespace ATCX.Core.Tests;

public class NationalRoutePathAndTrackingTests
{
    private static NationalRouteNetworkResult CreateNetwork()
    {
        var points = new[]
        {
            new NationalAirportPoint("ZBAA", "CN", new GeoPoint(40.08, 116.58)),
            new NationalAirportPoint("ZSPD", "CN", new GeoPoint(31.14, 121.80)),
            new NationalAirportPoint("VHHH", "HK", new GeoPoint(22.31, 113.91)),
            new NationalAirportPoint("VMMC", "MO", new GeoPoint(22.15, 113.59)),
            new NationalAirportPoint("RCTP", "TW", new GeoPoint(25.08, 121.23))
        };
        return new NationalRouteNetworkBuilder().Build(points, nearestNeighbours: 2);
    }

    [Fact]
    public void ExpandsLongAirportLegsIntoIntermediateGreatCircleFixes()
    {
        var network = CreateNetwork();
        var path = new NationalRoutePathBuilder().Build(network, maximumSegmentLengthNm: 80);

        Assert.True(path.IntermediateFixCount > 0);
        Assert.Equal(network.Airways.Count, path.Airways.Count);
        Assert.True(path.Fixes.Count > network.Fixes.Count);

        foreach (var airway in path.Airways)
        {
            var fixes = airway.FixIdents.Select(id => path.Fixes.Single(x => x.Ident == id)).ToArray();
            for (var i = 1; i < fixes.Length; i++)
                Assert.True(AccConflictDetector.DistanceNm(fixes[i - 1].Position, fixes[i].Position) <= 80.001);
        }
    }

    [Fact]
    public void PathCanBeLoadedAndAircraftTrackedOnRoute()
    {
        var path = new NationalRoutePathBuilder().Build(CreateNetwork(), 80);
        var directory = new SimulatedRouteDirectory(path.Fixes, path.Airways);
        var route = path.Airways.First(x => x.FixIdents.Count > 2);
        var fixes = directory.GetRouteFixes(route.Ident);
        var midpoint = NationalRoutePathBuilder.InterpolateGreatCircle(
            fixes[0].Position, fixes[1].Position, 0.5);

        var result = new AccRouteTracker(directory).Track(new AccAircraftTrack(
            "CCA123", midpoint, 28000, 420, 90, route.Ident));

        Assert.False(result.IsDeviating);
        Assert.InRange(result.CrossTrackDistanceNm, 0, 0.1);
        Assert.NotNull(result.NextFixIdent);
        Assert.Equal(route.Ident, result.RouteIdent);
    }

    [Fact]
    public void DetectsAircraftFarAwayFromAssignedRoute()
    {
        var path = new NationalRoutePathBuilder().Build(CreateNetwork(), 80);
        var directory = new SimulatedRouteDirectory(path.Fixes, path.Airways);
        var route = path.Airways[0];

        var result = new AccRouteTracker(directory, deviationThresholdNm: 5).Track(
            new AccAircraftTrack("CSN456", new GeoPoint(-30, -120), 30000, 400, 180, route.Ident));

        Assert.True(result.IsDeviating);
        Assert.True(result.CrossTrackDistanceNm > 5);
        Assert.Equal("Route deviation", result.Status);
    }

    [Fact]
    public void ReportsMissingRouteWithoutGuessing()
    {
        var directory = new SimulatedRouteDirectory(
            new[] { new RouteFix("A", new GeoPoint(0, 0)), new RouteFix("B", new GeoPoint(0, 1)) },
            new[] { new SimulatedAirway("SIM-1", new[] { "A", "B" }) });

        var result = new AccRouteTracker(directory).Track(
            new AccAircraftTrack("TEST1", new GeoPoint(0, 0), 10000, 200, 90, "UNKNOWN"));

        Assert.Equal("Route unavailable", result.Status);
        Assert.False(result.IsDeviating);
        Assert.True(double.IsNaN(result.CrossTrackDistanceNm));
    }

    [Fact]
    public void RejectsInvalidSpacingAndDeviationThreshold()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            new NationalRoutePathBuilder().Build(CreateNetwork(), 0));
        var directory = new SimulatedRouteDirectory(
            new[] { new RouteFix("A", new GeoPoint(0, 0)), new RouteFix("B", new GeoPoint(0, 1)) },
            new[] { new SimulatedAirway("SIM-1", new[] { "A", "B" }) });
        Assert.Throws<ArgumentOutOfRangeException>(() => new AccRouteTracker(directory, 0));
    }
}
