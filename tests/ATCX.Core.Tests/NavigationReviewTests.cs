using ATCX.Core.Continuity;
using Xunit;

namespace ATCX.Core.Tests;

/// <summary>Artificial labels and coordinates only exercise comparisons. No published route or airport geometry.</summary>
public sealed class NavigationReviewTests
{
    private static readonly FlightIdentity Flight = new("ZBAD", "ZSJN", "CCA1234", "A320");
    private static readonly FlightPlanImportResult Plan = FlightPlanCompatibility.Parse("""
        {
          "origin":{"icao":"ZBAD"},"destination":{"icao":"ZSJN"},"params":{"airac":"2001"},
          "navlog":[{"ident":"TEST-A","lat":1,"lon":2,"region":"TEST","type":"wpt"}]
        }
        """);
    private static readonly RouteFixEvidence Point = new("test-a", 1, 2, "test", "WPT");

    [Theory]
    [InlineData("2001", NavigationMode.MatchingLabels)]
    [InlineData("2610", NavigationMode.Mismatch)]
    [InlineData("2614", NavigationMode.Partial)]
    [InlineData(null, NavigationMode.Partial)]
    public void LabelsAreIndependentOfCoordinateComparison(string? cycle, NavigationMode expected)
    {
        var review = NavigationReview.Compare(Flight, Plan, cycle, [Point]);
        Assert.Equal(expected, review.Labels);
        Assert.Equal(RouteComparisonStatus.Matching, review.Identity.Status);
        Assert.Equal(expected == NavigationMode.Mismatch, review.HasConflict);
        Assert.All(review.Procedures.Values, entry => Assert.Equal(ProcedureComparisonStatus.Unavailable, entry.Status));
    }

    [Fact]
    public void NoAircraftSnapshotMeansUnknownEvenWhenCycleLabelsAgree()
    {
        var review = NavigationReview.Compare(Flight, Plan, "2001", null);
        Assert.Equal(NavigationMode.MatchingLabels, review.Labels);
        Assert.Equal(RouteComparisonStatus.Unavailable, review.Identity.Status);
        Assert.Equal(RouteComparisonStatus.Unavailable, review.Sequence.Status);
        Assert.False(review.HasConflict);
        Assert.Equal(NavigationMode.Unavailable, NavigationReview.Compare(Flight, null, null, null).Labels);
    }

    [Theory]
    [InlineData("""{"origin":{"icao":"ZBAD"},"navlog":[{"ident":"TEST-A"},null,{"ident":"TEST-B"}]}""")]
    [InlineData("""{"origin":{"icao":"ZBAD"},"navlog":{"fix":[{"ident":"TEST-A"},{"ident":"?!?"},{"ident":"TEST-B"}]}}""")]
    [InlineData("<OFP><origin><icao>ZBAD</icao></origin><navlog><fix><ident>TEST-A</ident></fix><fix/><fix><ident>TEST-B</ident></fix></navlog></OFP>")]
    public void BrokenLegsMustNotDisappearIntoAnApparentMatch(string source)
    {
        var imported = FlightPlanCompatibility.Parse(source);
        Assert.True(imported.IsValid);
        Assert.Equal("ZBAD", imported.Navigation.Origin);
        Assert.True(imported.Navigation.MissingFix);
        var report = NavigationReview.Compare(Flight, imported, null, [Point, Point with { Ident = "TEST-B" }]);
        Assert.True(report.HasConflict);
        Assert.Equal(RouteComparisonStatus.Unavailable, report.Sequence.Status);
        Assert.Equal(RouteComparisonStatus.Unavailable, report.Identity.Status);
    }

    [Fact]
    public void MissingOrAmbiguousFixIdentityCannotBeVerified()
    {
        var partial = FlightPlanCompatibility.Parse("""{"navlog":[{"ident":"TEST-A","lat":"-91","lon":181}]}""");
        var fix = Assert.Single(partial.FixEvidence!);
        Assert.Null(fix.Latitude);
        Assert.Null(fix.Longitude);
        Assert.Equal(FixIdentityStatus.Unavailable,
            NavigationFixIdentity.Compare(Point with { Ident = "!" }, Point with { Ident = "?" }).Status);
        Assert.Equal(FixIdentityStatus.Different, NavigationFixIdentity.Compare(Point, Point with { Ident = "TESTA" }).Status);
        Assert.Equal(RouteComparisonStatus.Unavailable,
            RouteCompatibility.Compare(new[] { "TEST-A", "", "TEST-B" }, new[] { "TEST-A", "TEST-B" }).Status);
    }

    [Fact]
    public void RegionConflictAndExtraLegsOverrideLabelAgreement()
    {
        foreach (var points in new[] { new[] { Point with { Region = "OTHER" } }, new[] { Point, Point } })
        {
            var review = NavigationReview.Compare(Flight, Plan, "2001", points);
            Assert.Equal(NavigationMode.MatchingLabels, review.Labels);
            Assert.True(review.HasConflict);
            Assert.Equal(RouteComparisonStatus.PartialMatch, review.Identity.Status);
            Assert.Equal(NavigationMode.Mismatch, review.Evidence.Compare(Flight));
        }
    }

    [Fact]
    public void EditedRouteCannotBorrowCoordinatesFromOriginal()
    {
        var edited = Plan with { FixIdents = ["TEST-B"] };
        Assert.Equal(RouteComparisonStatus.Unavailable, RouteIdentityCompatibility.Compare(edited, [Point]).Status);
    }

    [Theory]
    [InlineData(ProcedureKind.Sid)]
    [InlineData(ProcedureKind.Star)]
    [InlineData(ProcedureKind.Approach)]
    public void ProcedureLabelsRequireUniqueSelectionAndConsistentParentCycles(ProcedureKind kind)
    {
        var p = new ProcedureEvidence(kind, "TEST", "RWY 01", "2001", ["TEST-A"]);
        var review = NavigationReview.Compare(Flight, Plan, "2001", [Point], [p], [p with { Runway = "01" }]);
        Assert.Equal(ProcedureComparisonStatus.MatchingLabelsOnly, review.Procedures[kind].Status);
        Assert.False(review.HasConflict);
        var other = p with { NavigationCycle = "2610" };
        Assert.True(NavigationReview.Compare(Flight, Plan, "2001", [Point], [other], [other]).HasConflict);
        Assert.True(NavigationReview.Compare(Flight, Plan, "2001", [Point], [p], [p, p]).HasConflict);
        foreach (var bad in new[] { p with { Runway = "00" }, p with { Runway = "RWY37" },
            p with { ProcedureIdent = "!!!" }, p with { NavigationCycle = "2014" },
            p with { TransitionFixes = ["TEST-A", ""] } })
            Assert.NotEqual(ProcedureComparisonStatus.MatchingLabelsOnly, ProcedureCompatibility.Compare(bad, bad).Status);
    }
}
