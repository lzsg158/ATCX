using ATCX.Core.Continuity;
using Xunit;

namespace ATCX.Core.Tests;

public sealed class RouteIdentityCompatibilityTests
{
    private static FlightPlanImportResult Plan(string ident = "FIXA", double lat = 39, double lon = 116) =>
        FlightPlanCompatibility.Parse($$"""
            {
              "origin": { "icao_code": "ZBAD" },
              "destination": { "icao_code": "ZSJN" },
              "navlog": [{ "ident": "{{ident}}", "pos_lat": "{{lat}}", "pos_long": "{{lon}}" }]
            }
            """);

    [Fact]
    public void ImportedPlanAndAircraftSnapshotMatchOnlyWithCoordinates()
    {
        var result = RouteIdentityCompatibility.Compare(Plan(),
            [new("FIXA", 39.001, 116.001)]);
        Assert.Equal(RouteComparisonStatus.Matching, result.Status);
        Assert.Equal(FixIdentityStatus.VerifiedSame, result.Fixes[0].Status);
    }

    [Fact]
    public void SameFixNameAtDifferentCoordinatesIsReportedAsDifference()
    {
        var result = RouteIdentityCompatibility.Compare(Plan(),
            [new("FIXA", 41, 119)]);
        Assert.Equal(RouteComparisonStatus.PartialMatch, result.Status);
        Assert.Equal(FixIdentityStatus.Different, result.Fixes[0].Status);
    }

    [Fact]
    public void MissingAircraftCoordinatesRemainUnverified()
    {
        var result = RouteIdentityCompatibility.Compare(Plan(),
            [new("FIXA", null, null)]);
        Assert.Equal(RouteComparisonStatus.Unavailable, result.Status);
        Assert.Equal(FixIdentityStatus.Ambiguous, result.Fixes[0].Status);
    }

    [Fact]
    public void MissingStructuredPlanEvidenceDoesNotFallBackToIdentOnlyMatch()
    {
        var imported = FlightPlanCompatibility.Parse("""
            { "origin": { "icao_code": "ZBAD" }, "destination": { "icao_code": "ZSJN" },
              "navlog": [{ "ident": "FIXA" }] }
            """);
        var result = RouteIdentityCompatibility.Compare(imported, [new("FIXA", 39, 116)]);
        Assert.Equal(RouteComparisonStatus.Unavailable, result.Status);
    }

    [Fact]
    public void DifferentFixCountsCannotClaimFullMatch()
    {
        var result = RouteIdentityCompatibility.Compare(Plan(),
            [new("FIXA", 39, 116), new("FIXB", 40, 117)]);
        Assert.NotEqual(RouteComparisonStatus.Matching, result.Status);
    }
}
