using ATCX.Core.Continuity;
using Xunit;

namespace ATCX.Core.Tests;

public sealed class RouteCompatibilityTests
{
    [Fact]
    public void ValidImportedSimBriefPlanCanBeComparedDirectlyWithAircraftRoute()
    {
        var imported = FlightPlanCompatibility.Parse("""
            {
              "origin": { "icao_code": "ZBAD" },
              "destination": { "icao_code": "ZSJN" },
              "navlog": [
                { "ident": "DOVPA" },
                { "ident": "PIMOL" }
              ]
            }
            """);
        var result = RouteCompatibility.Compare(imported, ["DOVPA", "PIMOL"]);
        Assert.Equal(RouteComparisonStatus.Matching, result.Status);
    }

    [Fact]
    public void InvalidImportedPlanCannotBeComparedAsMatching()
    {
        var imported = FlightPlanCompatibility.Parse("{");
        var result = RouteCompatibility.Compare(imported, ["FIXA"]);
        Assert.Equal(RouteComparisonStatus.Unavailable, result.Status);
    }

    [Fact]
    public void IdenticalRoutesMatchIgnoringCaseAndWhitespace()
    {
        var result = RouteCompatibility.Compare(
            ["DOVPA", "  PIMOL ", "LONAM"],
            ["dovpa", "PIMOL", "lonam"]);

        Assert.Equal(RouteComparisonStatus.Matching, result.Status);
        Assert.False(result.OrderDiffers);
        Assert.Empty(result.MissingFromAircraft);
        Assert.Empty(result.UnexpectedInAircraft);
    }

    [Fact]
    public void MissingAndUnexpectedFixesAreReportedWithoutInventingReplacements()
    {
        var result = RouteCompatibility.Compare(
            ["DOVPA", "PIMOL", "LONAM"],
            ["DOVPA", "NEWFIX", "LONAM"]);

        Assert.Equal(RouteComparisonStatus.PartialMatch, result.Status);
        Assert.Equal(["PIMOL"], result.MissingFromAircraft);
        Assert.Equal(["NEWFIX"], result.UnexpectedInAircraft);
    }

    [Fact]
    public void ReorderedRouteIsFlaggedEvenWhenFixSetsAreIdentical()
    {
        var result = RouteCompatibility.Compare(
            ["DOVPA", "PIMOL", "LONAM"],
            ["DOVPA", "LONAM", "PIMOL"]);

        Assert.Equal(RouteComparisonStatus.PartialMatch, result.Status);
        Assert.True(result.OrderDiffers);
        Assert.Empty(result.MissingFromAircraft);
        Assert.Empty(result.UnexpectedInAircraft);
    }

    [Fact]
    public void NoSharedFixesIsMismatch()
    {
        var result = RouteCompatibility.Compare(["FIXA", "FIXB"], ["FIXC", "FIXD"]);
        Assert.Equal(RouteComparisonStatus.Mismatch, result.Status);
        Assert.Equal(["FIXA", "FIXB"], result.MissingFromAircraft);
        Assert.Equal(["FIXC", "FIXD"], result.UnexpectedInAircraft);
    }

    [Theory]
    [InlineData(null, new string[] { "FIXA" })]
    [InlineData(new string[] { "FIXA" }, null)]
    [InlineData(new string[0], new string[] { "FIXA" })]
    [InlineData(new string[] { "FIXA" }, new string[0])]
    public void EmptyOrUnavailableRouteEvidenceNeverClaimsMatch(string[]? plan, string[]? aircraft)
    {
        var result = RouteCompatibility.Compare(plan, aircraft);
        Assert.Equal(RouteComparisonStatus.Unavailable, result.Status);
    }

    [Fact]
    public void DuplicateFixesRemainOrderedEvidenceRatherThanBeingSilentlyCollapsed()
    {
        var result = RouteCompatibility.Compare(
            ["FIXA", "FIXB", "FIXB", "FIXC"],
            ["FIXA", "FIXB", "FIXC"]);

        Assert.Equal(RouteComparisonStatus.PartialMatch, result.Status);
        Assert.True(result.OrderDiffers);
        Assert.Empty(result.MissingFromAircraft);
        Assert.Empty(result.UnexpectedInAircraft);
    }
}
