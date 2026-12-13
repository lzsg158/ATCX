using ATCX.Core.Acc;
using Xunit;

namespace ATCX.Core.Tests;

public class AccRadarTrackTests
{
    [Fact]
    public void MapsValidSimulatedTelemetryToOwnAircraftRadarTrack()
    {
        var received = DateTimeOffset.UtcNow;
        var track = SimConnectAccTrackAdapter.FromOwnAircraft(31.2, 121.4, 28000, 430, 92, received);

        Assert.Equal("MSFS-USER-AIRCRAFT", track.TrackId);
        Assert.Equal("OWN", track.Callsign);
        Assert.Equal(AccTrafficSource.OwnAircraft, track.Source);
        Assert.Equal(31.2, track.Position.Latitude);
        Assert.Equal(121.4, track.Position.Longitude);
        Assert.Equal(28000, track.AltitudeFeet);
        Assert.Equal(430, track.IndicatedAirspeedKnots);
        Assert.Equal(92, track.TrackDegrees);
        Assert.Equal(received, track.UpdatedAtUtc);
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
}
