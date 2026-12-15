using ATCX.Core.Continuity;
using Xunit;

namespace ATCX.Core.Tests;

// Synthetic records only. Agreement between the two inputs is not procedure authorization.
public sealed class ProcedureChainTests
{
    private static readonly DateTimeOffset Now = DateTimeOffset.UnixEpoch;
    private static readonly FlightIdentity Flight = new("ZBAD", "ZSJN", "CCA1234", "A320");
    private static readonly RouteFixEvidence[] Fixes =
        [new("A", 1, 1, "XX"), new("B", 2, 2, "XX"), new("C", 3, 3, "XX"), new("D", 4, 4, "XX")];
    private static readonly FlightPlanImportResult Plan = new(true, FlightPlanFormat.JsonV2,
        new("ZBAD", "ZSJN", "2001"), "CCA1234", "A320", true, Fixes.Select(f => f.Ident).ToArray(),
        FixEvidence: Fixes);

    private static ProcedureEvidence Selection(ProcedureKind kind, int start, int count)
    {
        var fixes = Fixes.Skip(start).Take(count).ToArray();
        var departure = kind == ProcedureKind.Sid;
        return new(kind, "TEST1", departure ? "09" : "01", "2001", fixes.Select(f => f.Ident).ToArray())
        {
            Detail = new(departure ? "ZBAD" : "ZSJN", "TEST", start, "fixture", "r1", true,
                Now.AddDays(-1), Now.AddDays(1),
                fixes.Select((f, i) => new ProcedureLegEvidence(i == 0 ? "IF" : "TF", f)).ToArray())
        };
    }

    private static NavigationCompatibility Assess(ProcedureEvidence[] planned,
        ProcedureEvidence[]? aircraft = null, FlightPlanImportResult? plan = null) =>
        NavigationCompatibility.Assess(Flight, plan ?? Plan,
            new(Flight, Now, "2001", Fixes, planned, aircraft ?? planned), null, false, Now,
            TrackingMode.PilotReports, "2612");

    private static void AssertConflict(NavigationCompatibility result)
    {
        Assert.Equal(CompatibilityStatus.Conflict, result.Status);
        Assert.True(result.Review.HasConflict);
        Assert.True(result.Review.Evidence.MissingFix);
        Assert.False(result.Capabilities.HasFlag(NavigationCapabilities.InspectLegs));
        Assert.All(result.Review.Procedures.Values, p => Assert.Null(p.Handoff));
        Assert.Contains("人工报告", result.NextAction);
    }

    [Fact]
    public void OldCycleAndSharedBoundariesRemainInspectableRegardlessOfInputOrder()
    {
        var sid = Selection(ProcedureKind.Sid, 0, 2);
        var star = Selection(ProcedureKind.Star, 1, 2);
        var approach = Selection(ProcedureKind.Approach, 2, 2) with { Runway = "RWY 01" };
        var result = Assess([approach, sid, star], [star, approach, sid]);
        Assert.Equal(CycleRelation.Older, result.Cycles);
        Assert.Equal(CompatibilityStatus.MatchingLegs, result.Status);
        Assert.True(result.Capabilities.HasFlag(NavigationCapabilities.InspectLegs));
        Assert.All(result.Review.Procedures.Values, p =>
        {
            Assert.NotNull(p.Handoff);
            Assert.False(p.Handoff.IndependentlyVerified);
        });
    }

    [Theory]
    [InlineData(ProcedureKind.Sid, 2, 2, ProcedureKind.Star, 0, 2)]
    [InlineData(ProcedureKind.Sid, 2, 2, ProcedureKind.Approach, 0, 2)]
    [InlineData(ProcedureKind.Star, 0, 4, ProcedureKind.Approach, 1, 2)]
    public void LaterProcedureCannotStartOrEndBeforeEarlierOne(ProcedureKind first, int a, int n,
        ProcedureKind second, int b, int m) =>
        AssertConflict(Assess([Selection(first, a, n), Selection(second, b, m)]));

    [Fact]
    public void SyntheticDepartureCannotBeCombinedWithUnmarkedArrival()
    {
        var star = Selection(ProcedureKind.Star, 2, 2);
        AssertConflict(Assess([Selection(ProcedureKind.Sid, 0, 2),
            star with { Detail = star.Detail! with { IsSynthetic = false } }]));
    }

    [Fact]
    public void LabelsAloneCanContradictArrivalOrParentRunway()
    {
        var app = Selection(ProcedureKind.Approach, 2, 2) with { Detail = null, Runway = "02" };
        var star = Selection(ProcedureKind.Star, 1, 2);
        AssertConflict(Assess([star, app]));
        AssertConflict(Assess([star], [app, star]));
        AssertConflict(Assess([app], plan: Plan with { ArrivalRunway = "01" }));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void SharedFixToleranceIsNotTransitive(bool aircraftOnly)
    {
        var star = Selection(ProcedureKind.Star, 1, 2);
        var app = Selection(ProcedureKind.Approach, 2, 2);
        // Both offsets match the route individually (~0.36 NM). They disagree with each other.
        var shiftedStar = Selection(ProcedureKind.Star, 1, 2);
        var shiftedApp = Selection(ProcedureKind.Approach, 2, 2);
        var legs = shiftedStar.Detail!.Legs;
        legs[1] = legs[1] with { Fix = Fixes[2] with { Latitude = 3.006 } };
        legs = shiftedApp.Detail!.Legs;
        legs[0] = legs[0] with { Fix = Fixes[2] with { Latitude = 2.994 } };
        AssertConflict(aircraftOnly ? Assess([star, app], [shiftedStar, shiftedApp])
            : Assess([shiftedStar, app], [star, shiftedApp]));
    }
}
