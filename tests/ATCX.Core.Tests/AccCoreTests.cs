using ATCX.Core.Acc;
using Xunit;

namespace ATCX.Core.Tests;

public class AccCoreTests
{
    private static AccSector Sector(string id, double west, double east, int floor = 0, int ceiling = 45000) =>
        new(id, id + " simulated sector", "SIM-ACC", "132.000",
            AccAltitudeBand.High, floor, ceiling,
            new[] { new GeoPoint(0, west), new GeoPoint(0, east),
                    new GeoPoint(10, east), new GeoPoint(10, west) });

    [Fact]
    public void AssignsAircraftToSectorUsingPositionAndAltitude()
    {
        var directory = new AccSectorDirectory(new[] { Sector("A", 100, 110) });
        Assert.Equal("A", directory.FindFor(new GeoPoint(5, 105), 30000)?.Id);
        Assert.Null(directory.FindFor(new GeoPoint(5, 115), 30000));
        Assert.Null(directory.FindFor(new GeoPoint(5, 105), 45000));
    }

    [Fact]
    public void RejectsDuplicateSectorIds()
    {
        Assert.Throws<ArgumentException>(() =>
            new AccSectorDirectory(new[] { Sector("A", 100, 110), Sector("A", 110, 120) }));
    }

    [Fact]
    public void GeneratesSectorAssignmentAndHandoffRecommendation()
    {
        var directory = new AccSectorDirectory(new[]
        {
            Sector("WEST", 100, 105),
            Sector("EAST", 105, 110)
        });
        var engine = new AccAutomationEngine(directory);
        var snapshot = engine.Evaluate(new[]
        {
            new AccAircraftTrack("CCA123", new GeoPoint(5, 107), 30000, 420, 90, "R1", "WEST")
        });

        Assert.Equal("EAST", Assert.Single(snapshot.Assignments).SectorId);
        var handoff = Assert.Single(snapshot.Handoffs);
        Assert.Equal("WEST", handoff.FromSectorId);
        Assert.Equal("EAST", handoff.ToSectorId);
        Assert.Contains("132.000", handoff.Message);
    }

    [Fact]
    public void NoSectorProducesAdvisoryInsteadOfInventingAssignment()
    {
        var engine = new AccAutomationEngine(new AccSectorDirectory(new[] { Sector("A", 100, 110) }));
        var snapshot = engine.Evaluate(new[]
        {
            new AccAircraftTrack("CCA123", new GeoPoint(5, 120), 30000, 420, 90)
        });
        Assert.Null(Assert.Single(snapshot.Assignments).SectorId);
        Assert.Empty(snapshot.Handoffs);
        Assert.Single(snapshot.Advisories);
    }

    [Fact]
    public void DetectsAircraftWithinConfigurableProximityThresholds()
    {
        var detector = new AccConflictDetector(5, 1000);
        var alerts = detector.Detect(new[]
        {
            new AccAircraftTrack("CCA123", new GeoPoint(5, 105), 30000, 420, 90),
            new AccAircraftTrack("CES456", new GeoPoint(5.03, 105), 30500, 410, 270)
        });
        var alert = Assert.Single(alerts);
        Assert.Equal(AccAlertLevel.Caution, alert.Level);
        Assert.True(alert.HorizontalNm <= 5);
        Assert.Equal(500, alert.VerticalFeet);
    }

    [Fact]
    public void DoesNotAlertWhenVerticalSeparationExceedsThreshold()
    {
        var alerts = new AccConflictDetector().Detect(new[]
        {
            new AccAircraftTrack("CCA123", new GeoPoint(5, 105), 30000, 420, 90),
            new AccAircraftTrack("CES456", new GeoPoint(5.01, 105), 32000, 410, 270)
        });
        Assert.Empty(alerts);
    }

    [Fact]
    public void SimulatedRouteDirectoryResolvesAirwayFixSequence()
    {
        var fixes = new[]
        {
            new RouteFix("FIXA", new GeoPoint(1, 101)),
            new RouteFix("FIXB", new GeoPoint(2, 102)),
            new RouteFix("FIXC", new GeoPoint(3, 103))
        };
        var directory = new SimulatedRouteDirectory(fixes,
            new[] { new SimulatedAirway("A1", new[] { "FIXA", "FIXB", "FIXC" }) });
        Assert.Equal(new[] { "FIXA", "FIXB", "FIXC" },
            directory.GetRouteFixes("A1").Select(x => x.Ident));
        Assert.Null(directory.FindFix("UNKNOWN"));
    }

    [Fact]
    public void RejectsAirwayWithUnknownFix()
    {
        Assert.Throws<ArgumentException>(() => new SimulatedRouteDirectory(
            new[] { new RouteFix("FIXA", new GeoPoint(1, 101)) },
            new[] { new SimulatedAirway("A1", new[] { "FIXA", "MISSING" }) }));
    }
}
