using ATCX.Core.Acc;
using Xunit;

namespace ATCX.Core.Tests;

public class AccRadarAutomationMonitorTests
{
    private static AccSector Sector(string id, double west, double east) =>
        new(id, id + " training sector", "SIM-ACC", "132.000",
            AccAltitudeBand.High, 18000, 36000,
            new[]
            {
                new GeoPoint(0, west), new GeoPoint(0, east),
                new GeoPoint(10, east), new GeoPoint(10, west)
            });

    [Fact]
    public void AssignsRadarTracksToConfiguredSector()
    {
        var monitor = new AccRadarAutomationMonitor(
            new AccSectorDirectory(new[] { Sector("EAST", 105, 110) }));
        var tracks = new[]
        {
            SimConnectAccTrackAdapter.FromAiAircraft("AI-1", "CCA123", 5, 107, 30000, 420, 90, DateTimeOffset.UtcNow)
        };

        var result = monitor.Evaluate(tracks);

        Assert.Equal("EAST", Assert.Single(result.Assignments).SectorId);
        Assert.Empty(result.Advisories);
    }

    [Fact]
    public void RecommendsHandoffOnlyWhenSectorChanges()
    {
        var monitor = new AccRadarAutomationMonitor(
            new AccSectorDirectory(new[] { Sector("WEST", 100, 105), Sector("EAST", 105, 110) }));
        var track = SimConnectAccTrackAdapter.FromAiAircraft(
            "AI-1", "CCA123", 5, 104.9, 30000, 420, 90, DateTimeOffset.UtcNow);

        var first = monitor.Evaluate(new[] { track });
        Assert.Equal("WEST", Assert.Single(first.Handoffs).ToSectorId);
        Assert.Null(first.Handoffs[0].FromSectorId);

        var crossed = track with { Position = new GeoPoint(5, 106) };
        var second = monitor.Evaluate(new[] { crossed });
        var handoff = Assert.Single(second.Handoffs);
        Assert.Equal("WEST", handoff.FromSectorId);
        Assert.Equal("EAST", handoff.ToSectorId);

        var stable = monitor.Evaluate(new[] { crossed });
        Assert.Empty(stable.Handoffs);
    }

    [Fact]
    public void DetectsConflictBetweenAiRadarTracks()
    {
        var monitor = new AccRadarAutomationMonitor(
            new AccSectorDirectory(new[] { Sector("EAST", 100, 110) }),
            new AccConflictDetector(5, 1000));
        var now = DateTimeOffset.UtcNow;
        var tracks = new[]
        {
            SimConnectAccTrackAdapter.FromAiAircraft("AI-1", "CCA123", 5, 105, 30000, 420, 90, now),
            SimConnectAccTrackAdapter.FromAiAircraft("AI-2", "CES456", 5.05, 105, 30500, 410, 270, now)
        };

        var alert = Assert.Single(monitor.Evaluate(tracks).Conflicts);
        Assert.Equal(AccAlertLevel.Caution, alert.Level);
        Assert.True(alert.HorizontalNm <= 5);
        Assert.Equal(500, alert.VerticalFeet);
    }

    [Fact]
    public void ClearsTrackSectorStateWhenTargetLeavesActiveSet()
    {
        var monitor = new AccRadarAutomationMonitor(
            new AccSectorDirectory(new[] { Sector("WEST", 100, 105), Sector("EAST", 105, 110) }));
        var first = SimConnectAccTrackAdapter.FromAiAircraft(
            "AI-1", "CCA123", 5, 104, 30000, 420, 90, DateTimeOffset.UtcNow);
        monitor.Evaluate(new[] { first });
        monitor.Evaluate(Array.Empty<AccRadarTrack>());

        var reappeared = first with { Position = new GeoPoint(5, 106) };
        var result = monitor.Evaluate(new[] { reappeared });
        Assert.Null(Assert.Single(result.Handoffs).FromSectorId);
    }
}
