using ATCX.Core.Continuity;
using Xunit;

namespace ATCX.Core.Tests;

public class SimulatorNavigationTests
{
    [Fact]
    public void LiveGpsObservationIsLimitedToOneFixAndExpires()
    {
        var now = DateTimeOffset.UnixEpoch;
        var gps = SimulatorNavigation.Decode(now, -1, 3, 1, 2, "TEST")!;
        Assert.Equal(NavigationSource.SimulatorGps, gps.Source);
        Assert.True(gps.Fresh(now.AddSeconds(5)));
        Assert.False(gps.Fresh(now.AddSeconds(6)));
        Assert.False(gps.Fresh(now.AddTicks(-1)));
        Assert.Equal(FixIdentityStatus.Different,
            NavigationFixIdentity.Compare(gps.Next, new("TEST", 3, 2)).Status);
    }

    [Theory]
    [InlineData(0, 3, 1, 2, "TEST")]
    [InlineData(1, 0, 1, 2, "TEST")]
    [InlineData(1, 2.5, 1, 2, "TEST")]
    [InlineData(1, 3, double.NaN, 2, "TEST")]
    [InlineData(1, 3, 1, 181, "TEST")]
    [InlineData(1, 3, 1, 2, null)]
    [InlineData(1, 3, 1, 2, "?!")]
    public void InvalidOrInactiveGpsIsUnknown(double active, double count, double lat, double lon, string? ident) =>
        Assert.Null(SimulatorNavigation.Decode(DateTimeOffset.UnixEpoch, active, count, lat, lon, ident));
}
