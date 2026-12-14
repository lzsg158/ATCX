using ATCX.Core.Continuity;
using Xunit;

namespace ATCX.Core.Tests;

public sealed class ProcedureCompatibilityTests
{
    private static ProcedureEvidence Procedure(string ident = "RNAV1", string runway = "RWY36L",
        string cycle = "2610", params string[] fixes) =>
        new(ProcedureKind.Sid, ident, runway, cycle, fixes);

    [Fact]
    public void MatchingLabelsAndTransitionSequenceAreOnlyLabelMatch()
    {
        var result = ProcedureCompatibility.Compare(
            Procedure(fixes: ["FIXA", "FIXB"]),
            Procedure(runway: "36L", fixes: ["FIXA", "FIXB"]));
        Assert.Equal(ProcedureComparisonStatus.MatchingLabelsOnly, result.Status);
        Assert.Contains("validity is not established", result.Summary);
    }

    [Fact]
    public void DifferentProcedureRunwayCycleOrTransitionIsFlagged()
    {
        var result = ProcedureCompatibility.Compare(
            Procedure("RNAV1", "RWY36L", "2610", "FIXA", "FIXB"),
            Procedure("RNAV2", "RWY18R", "2609", "FIXA", "FIXC"));
        Assert.Equal(ProcedureComparisonStatus.PartialMatch, result.Status);
        Assert.Equal(4, result.Differences.Count);
    }

    [Fact]
    public void MissingEvidenceNeverClaimsProcedureMatch()
    {
        Assert.Equal(ProcedureComparisonStatus.Unavailable,
            ProcedureCompatibility.Compare(null, Procedure(fixes: ["FIXA"])).Status);
    }

    [Fact]
    public void ProcedureKindMismatchIsReported()
    {
        var plan = Procedure(fixes: ["FIXA"]);
        var aircraft = Procedure(fixes: ["FIXA"]) with { Kind = ProcedureKind.Approach };
        var result = ProcedureCompatibility.Compare(plan, aircraft);
        Assert.Equal(ProcedureComparisonStatus.PartialMatch, result.Status);
        Assert.Contains(result.Differences, x => x.Contains("kind"));
    }

    [Fact]
    public void MissingRunwayIsNotTreatedAsMatching()
    {
        var result = ProcedureCompatibility.Compare(
            Procedure(runway: "", fixes: ["FIXA"]),
            Procedure(runway: "36L", fixes: ["FIXA"]));
        Assert.Equal(ProcedureComparisonStatus.PartialMatch, result.Status);
    }
}
