using ATCX.Core.Acc;
using Xunit;

namespace ATCX.Core.Tests;

public class AccRadarTrackTests
{
    [Fact]
    public void MapsValidSimulatedTelemetryToOwnAircraftRadarTrack()
    {
        var received = DateTimeOffset.UtcNow;
        var track = SimConnectAccTrackAdapter.FromOwnAircraft(31.2, 121.4, 28000, 430, 92, received, verticalSpeedFpm: 1200);

        Assert.Equal("MSFS-USER-AIRCRAFT", track.TrackId);
        Assert.Equal("OWN", track.Callsign);
        Assert.Equal(AccTrafficSource.OwnAircraft, track.Source);
        Assert.Equal(31.2, track.Position.Latitude);
        Assert.Equal(121.4, track.Position.Longitude);
        Assert.Equal(28000, track.AltitudeFeet);
        Assert.Equal(430, track.IndicatedAirspeedKnots);
        Assert.Equal(92, track.TrackDegrees);
        Assert.Equal(received, track.UpdatedAtUtc);
        Assert.Equal(1200, track.VerticalSpeedFpm);
    }

    [Theory]
    [InlineData(-91, 120)]
    [InlineData(91, 120)]
    [InlineData(30, -181)]
    [InlineData(30, 181)]
    [InlineData(double.NaN, 120)]
    public void RejectsInvalidCoordinates(double latitude, double longitude)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            SimConnectAccTrackAdapter.FromOwnAircraft(latitude, longitude, 10000, 250, 90, DateTimeOffset.UtcNow));
    }
    [Fact]
    public void MapsAiTelemetryWithGroundSpeedAndAiSource()
    {
        var received = DateTimeOffset.UtcNow;
        var track = SimConnectAccTrackAdapter.FromAiAircraft(
            "MSFS-AI-42", "CCA123", 31.2, 121.4, 28000, 440, 92, received, 800);

        Assert.Equal("MSFS-AI-42", track.TrackId);
        Assert.Equal("CCA123", track.Callsign);
        Assert.Equal(AccTrafficSource.AiAircraft, track.Source);
        Assert.Equal(440, track.GroundSpeedKnots);
        Assert.Equal(0, track.IndicatedAirspeedKnots);
        Assert.Equal(received, track.UpdatedAtUtc);
        Assert.Equal(800, track.VerticalSpeedFpm);
    }

    [Fact]
    public void RejectsInvalidAiTrackIdentityAndTelemetry()
    {
        Assert.Throws<ArgumentException>(() => SimConnectAccTrackAdapter.FromAiAircraft(
            "", "CCA123", 31.2, 121.4, 28000, 440, 92, DateTimeOffset.UtcNow));
        Assert.Throws<ArgumentOutOfRangeException>(() => SimConnectAccTrackAdapter.FromAiAircraft(
            "AI-1", "CCA123", 31.2, 181, 28000, 440, 92, DateTimeOffset.UtcNow));
        Assert.Throws<ArgumentOutOfRangeException>(() => SimConnectAccTrackAdapter.FromAiAircraft(
            "AI-1", "CCA123", 31.2, 121.4, 28000, 440, 360, DateTimeOffset.UtcNow));
    }

}
