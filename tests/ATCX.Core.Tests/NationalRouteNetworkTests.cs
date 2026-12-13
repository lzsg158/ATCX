using ATCX.Core.Acc;
using Xunit;

namespace ATCX.Core.Tests;

public class NationalRouteNetworkTests
{
    private static readonly NationalAirportPoint[] FourRegions =
    [
        new("ZBAA", "CN", new GeoPoint(40.08, 116.58)),
        new("ZSPD", "CN", new GeoPoint(31.14, 121.80)),
        new("VHHH", "HK", new GeoPoint(22.31, 113.91)),
        new("VMMC", "MO", new GeoPoint(22.15, 113.59)),
        new("RCTP", "TW", new GeoPoint(25.08, 121.23))
    ];

    [Fact]
    public void BuildsRouteFixesAndSyntheticLinksAcrossAllFourRegions()
    {
        var result = new NationalRouteNetworkBuilder().Build(FourRegions, nearestNeighbours: 2);

        Assert.Equal(5, result.Fixes.Count);
        Assert.NotEmpty(result.Airways);
        Assert.Contains(result.Fixes, x => x.Ident == "APT-ZBAA");
        Assert.Contains(result.Fixes, x => x.Ident == "APT-VHHH");
        Assert.Contains(result.Fixes, x => x.Ident == "APT-VMMC");
        Assert.Contains(result.Fixes, x => x.Ident == "APT-RCTP");
        Assert.True(result.CrossRegionLinkCount > 0);
        Assert.Empty(result.IsolatedAirportIdents);
        Assert.Contains("Synthetic", result.DataClassification);
    }

    [Fact]
    public void GeneratedNetworkCanBeLoadedByExistingRouteDirectory()
    {
        var result = new NationalRouteNetworkBuilder().Build(FourRegions);
        var directory = new SimulatedRouteDirectory(result.Fixes, result.Airways);

        var routeFixes = directory.GetRouteFixes(result.Airways[0].Ident);\n        Assert.Equal(2, routeFixes.Count);\n        var airway = routeFixes[0];
        Assert.StartsWith("APT-", airway.Ident);
        Assert.NotNull(directory.FindAirway(result.Airways[0].Ident));
    }

    [Fact]
    public void CanRestrictLinksToWithinRegion()
    {
        var result = new NationalRouteNetworkBuilder().Build(
            FourRegions, nearestNeighbours: 2, allowCrossRegionLinks: false);

        Assert.Equal(0, result.CrossRegionLinkCount);
        Assert.Contains("VHHH", result.IsolatedAirportIdents);
        Assert.Contains("VMMC", result.IsolatedAirportIdents);
        Assert.Contains("RCTP", result.IsolatedAirportIdents);
    }

    [Fact]
    public void ReportsIsolatedAirportsWhenLegDistanceIsTooShort()
    {
        var points = new[]
        {
            new NationalAirportPoint("A", "CN", new GeoPoint(0, 0)),
            new NationalAirportPoint("B", "CN", new GeoPoint(0, 1)),
            new NationalAirportPoint("C", "CN", new GeoPoint(30, 100))
        };

        var result = new NationalRouteNetworkBuilder().Build(points, 1, 100);

        Assert.Contains("C", result.IsolatedAirportIdents);
        Assert.Single(result.Airways);
    }

    [Fact]
    public void RejectsInvalidNetworkOptionsAndTooFewAirports()
    {
        var builder = new NationalRouteNetworkBuilder();
        Assert.Throws<ArgumentOutOfRangeException>(() => builder.Build(FourRegions, 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => builder.Build(FourRegions, 2, 0));
        Assert.Throws<ArgumentException>(() => builder.Build(
            new[] { FourRegions[0] }));
    }
}
