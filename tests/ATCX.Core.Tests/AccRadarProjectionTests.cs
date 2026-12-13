using ATCX.Core.Acc;
using Xunit;

namespace ATCX.Core.Tests;

public class AccRadarProjectionTests
{
    [Fact]
    public void CenterProjectsToOrigin()
    {
        var projection = new AccRadarProjection(new GeoPoint(31.2, 121.4));
        var result = projection.Project(new GeoPoint(31.2, 121.4));
        Assert.Equal(0, result.EastNm, 6);
        Assert.Equal(0, result.NorthNm, 6);
    }

    [Fact]
    public void OneDegreeLatitudeIsApproximatelySixtyNauticalMiles()
    {
        var projection = new AccRadarProjection(new GeoPoint(30, 120));
        var result = projection.Project(new GeoPoint(31, 120));
        Assert.InRange(result.NorthNm, 59.9, 60.1);
        Assert.Equal(0, result.EastNm, 6);
    }

    [Fact]
    public void LongitudeProjectionAccountsForLatitude()
    {
        var equator = new AccRadarProjection(new GeoPoint(0, 120)).Project(new GeoPoint(0, 121));
        var highLatitude = new AccRadarProjection(new GeoPoint(60, 120)).Project(new GeoPoint(60, 121));
        Assert.InRange(equator.EastNm, 59.9, 60.1);
        Assert.InRange(highLatitude.EastNm, 29.9, 30.1);
    }

    [Fact]
    public void ProjectionHandlesDateLineCrossing()
    {
        var projection = new AccRadarProjection(new GeoPoint(10, 179.5));
        var result = projection.Project(new GeoPoint(10, -179.5));
        Assert.InRange(result.EastNm, 58, 60);
        Assert.InRange(Math.Abs(result.NorthNm), 0, 0.01);
    }

    [Fact]
    public void RejectsInvalidCenterAndTargetCoordinates()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new AccRadarProjection(new GeoPoint(91, 0)));
        var projection = new AccRadarProjection(new GeoPoint(0, 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => projection.Project(new GeoPoint(0, 181)));
    }
}
