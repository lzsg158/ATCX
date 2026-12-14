using ATCX.Core.Continuity;
using Xunit;

namespace ATCX.Core.Tests;

public sealed class NavigationFixIdentityTests
{
    [Fact]
    public void SameIdentAndNearbyCoordinatesAreVerified()
    {
        var result = NavigationFixIdentity.Compare(
            new("PIMOL", 39.0, 116.0, "CN", "ENROUTE"),
            new("pimol", 39.001, 116.001, "CN", "ENROUTE"));
        Assert.Equal(FixIdentityStatus.VerifiedSame, result.Status);
        Assert.InRange(result.DistanceNm!.Value, 0, 0.5);
    }

    [Fact]
    public void SameIdentFarAwayCoordinatesAreDifferent()
    {
        var result = NavigationFixIdentity.Compare(
            new("PIMOL", 39.0, 116.0),
            new("PIMOL", 40.0, 117.0));
        Assert.Equal(FixIdentityStatus.Different, result.Status);
        Assert.True(result.DistanceNm > 0.5);
    }

    [Fact]
    public void SameIdentWithoutCoordinatesIsAmbiguousNotMatching()
    {
        var result = NavigationFixIdentity.Compare(
            new("PIMOL", null, null),
            new("PIMOL", 39.0, 116.0));
        Assert.Equal(FixIdentityStatus.Ambiguous, result.Status);
        Assert.Null(result.DistanceNm);
    }

    [Theory]
    [InlineData("CN", "JP", "ENROUTE", "ENROUTE")]
    [InlineData("CN", "CN", "VOR", "NDB")]
    public void SameIdentWithConflictingRegionOrFacilityTypeIsDifferent(
        string regionA, string regionB, string typeA, string typeB)
    {
        var result = NavigationFixIdentity.Compare(
            new("FIX1", 39, 116, regionA, typeA),
            new("FIX1", 39, 116, regionB, typeB));
        Assert.Equal(FixIdentityStatus.Different, result.Status);
        Assert.Null(result.DistanceNm);
    }

    [Fact]
    public void InvalidCoordinatesAreAmbiguous()
    {
        var result = NavigationFixIdentity.Compare(
            new("FIX1", 120, 200),
            new("FIX1", 39, 116));
        Assert.Equal(FixIdentityStatus.Ambiguous, result.Status);
    }

    [Fact]
    public void DifferentIdentifiersAreDifferentEvenWhenCoordinatesMatch()
    {
        var result = NavigationFixIdentity.Compare(
            new("FIX1", 39, 116),
            new("FIX2", 39, 116));
        Assert.Equal(FixIdentityStatus.Different, result.Status);
    }
}
