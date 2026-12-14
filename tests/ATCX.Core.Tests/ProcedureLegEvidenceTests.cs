using System.Text.Json;
using ATCX.Core.Continuity;
using Xunit;

namespace ATCX.Core.Tests;

// Synthetic coordinates, labels, cycles and limits. No real procedure.
public class ProcedureLegEvidenceTests
{
    private static readonly DateTimeOffset Now = DateTimeOffset.UnixEpoch;
    private static readonly FlightIdentity Flight = new("ZBAD","ZSJN","CCA1234","A320");
    private static readonly FlightPlanImportResult Plan = FlightPlanCompatibility.Parse("""
        {"origin":{"icao":"ZBAD"},"destination":{"icao":"ZSJN"},"params":{"airac":"2001"},
        "navlog":[{"ident":"T1","lat":1,"lon":2,"region":"XX"},{"ident":"T2","lat":2,"lon":3,"region":"XX"}]}
        """);
    private static readonly RouteFixEvidence[] Fixes = Plan.FixEvidence!.ToArray();
    private static readonly ProcedureDetail Detail = new("ZSJN", "TEST", 0, "synthetic", "r1", true,
        Now.AddDays(-1), Now.AddDays(1), [new("IF", Fixes[0]), new("TF", Fixes[1], "MIN:5000FT", "MAX:210KT")]);

    private static NavigationReview Review(ProcedureDetail detail, ProcedureKind kind = ProcedureKind.Star,
        bool gap = false, string? entered = null)
    {
        var left = new ProcedureEvidence(kind,"TEST1","RWY01","2001",["T1","T2"])
            { Detail = Detail with { Airport = kind == ProcedureKind.Sid ? "ZBAD" : "ZSJN" } };
        var right = left with { Detail = detail };
        var snapshot = new NavigationSnapshot(Flight, Now, "2001", Fixes, [left], [right]);
        return NavigationSnapshot.Review(Flight, Plan,
            NavigationSnapshot.Parse(JsonSerializer.Serialize(snapshot, new JsonSerializerOptions
            { Converters = { new System.Text.Json.Serialization.JsonStringEnumConverter() } })), entered, gap, Now);
    }

    [Theory]
    [InlineData(ProcedureKind.Sid,"ZBAD")]
    [InlineData(ProcedureKind.Star,"ZSJN")]
    [InlineData(ProcedureKind.Approach,"ZSJN")]
    public void OrderedEvidenceIsBoundedAndNeverAuthority(ProcedureKind kind, string airport)
    {
        var result = Review(Detail with { Airport = airport, Source = "fixture-b" }, kind).Procedures[kind];
        Assert.Equal(ProcedureComparisonStatus.MatchingLegEvidence, result.Status);
        var handoff = Assert.IsType<ProcedureEvidenceV1>(result.Handoff);
        Assert.True(handoff.IsSynthetic);
        Assert.False(handoff.IndependentlyVerified);
        Assert.Equal(Now.AddMinutes(15), handoff.ExpiresUtc);
        Assert.Equal("MAX:210KT", handoff.Legs[1].IndicatedSpeed);
        Assert.Equal("fixture-b", handoff.AircraftSource);
    }

    [Fact]
    public void LabelAgreementCannotOverrideContradictions()
    {
        var x = Detail.Legs[0];
        var y = Detail.Legs[1];
        foreach (var variant in new[] {
            Detail with { Airport = "ZBAD" }, Detail with { Transition = "OTHER" },
            Detail with { RouteStart = int.MaxValue }, Detail with { Revision = "" },
            Detail with { IsSynthetic = false }, Detail with { Source = "" },
            Detail with { EffectiveUtc = Now.AddHours(1) }, Detail with { ExpiresUtc = Now },
            Detail with { Legs = [y,x] }, Detail with { Legs = [x, y with { Path = "RF" }] },
            Detail with { Legs = [x, y with { Altitude = null }] },
            Detail with { Legs = [x, y with { Fix = y.Fix with { Region = "YY" } }] },
            Detail with { Legs = [x, y with { Fix = y.Fix with { Longitude = 10 } }] } })
        {
            var result = Review(variant);
            Assert.True(result.HasConflict);
            Assert.Null(result.Procedures[ProcedureKind.Star].Handoff);
        }
        Assert.Null(Review(Detail, gap: true).Procedures[ProcedureKind.Star].Handoff);
        Assert.Null(Review(Detail, entered: "2610").Procedures[ProcedureKind.Star].Handoff);
    }

    [Theory]
    [InlineData("""{"destination":{"plan_rwy":"09"}}""")]
    [InlineData("<OFP><destination><plan_rwy>09</plan_rwy></destination></OFP>")]
    public void ParentRunwayConflictWithMatchingLabelsWithdrawsLimits(string content)
    {
        var runway = FlightPlanCompatibility.Parse(content).ArrivalRunway;
        Assert.Equal("09", runway);
        var p = new ProcedureEvidence(ProcedureKind.Star, "TEST1","01","2001",["T1","T2"]) { Detail = Detail };
        var snapshot = new NavigationSnapshot(Flight, Now, "2001", Fixes, [p], [p]);
        var review = NavigationSnapshot.Review(Flight, Plan with { ArrivalRunway = runway }, snapshot, null, false, Now);
        Assert.True(review.HasConflict);
        Assert.Null(review.Procedures[ProcedureKind.Star].Handoff);
    }

    [Theory]
    [InlineData("RouteStart")]
    [InlineData("IsSynthetic")]
    public void MissingFieldsDoNotDefaultToRouteStartOrRealData(string field)
    {
        var json = System.Text.Json.Nodes.JsonNode.Parse(JsonSerializer.Serialize(Detail))!.AsObject();
        json.Remove(field);
        Assert.Throws<JsonException>(() => json.Deserialize<ProcedureDetail>());
    }

    [Fact]
    public void DivergentArrivalRunwaysWithdrawBothHandoffs()
    {
        var star = new ProcedureEvidence(ProcedureKind.Star,"TEST1","01","2001",["T1","T2"]) { Detail = Detail };
        var app = star with { Kind = ProcedureKind.Approach, Runway = "02" };
        var snapshot = new NavigationSnapshot(Flight, Now, "2001", Fixes, [star,app], [star,app]);
        var review = NavigationSnapshot.Review(Flight, Plan, snapshot, null, false, Now);
        Assert.True(review.HasConflict);
        Assert.All(review.Procedures.Values, p => Assert.Null(p.Handoff));
    }
}
