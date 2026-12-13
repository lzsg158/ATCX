using ATCX.Core.Radio;
using Xunit;

namespace ATCX.Core.Tests;

public class AircraftRadioProfileRegistryTests
{
    [Fact]
    public void UnknownAircraftIsReadOnly()
    {
        var result = AircraftRadioProfileRegistry.Empty.Detect("Some Payware Airbus");
        Assert.False(result.IsKnown);
        Assert.Null(result.Profile);
    }

    [Fact]
    public void SingleExplicitTitleMatchSelectsProfile()
    {
        var profile = new AircraftRadioProfile("default-c172", "Default C172",
            new[] { "Asobo C172" }, RadioAdapterKind.SimConnectGeneric,
            true, true, true, false, false, "Generic verified profile");
        var result = new AircraftRadioProfileRegistry(new[] { profile }).Detect("Asobo C172 G1000");
        Assert.True(result.IsKnown);
        Assert.Equal("default-c172", result.Profile!.ProfileId);
    }

    [Fact]
    public void AmbiguousMatchesAreRejected()
    {
        var profiles = new[]
        {
            new AircraftRadioProfile("one", "One", new[] { "Airbus" }, RadioAdapterKind.SimConnectGeneric, true, true, true, false, false, ""),
            new AircraftRadioProfile("two", "Two", new[] { "A320" }, RadioAdapterKind.AircraftSpecific, true, true, true, false, false, "")
        };
        var result = new AircraftRadioProfileRegistry(profiles).Detect("Airbus A320");
        Assert.False(result.IsKnown);
        Assert.Contains("多个", result.Message);
    }
}
