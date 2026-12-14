using ATCX.Core.Continuity;
using ATCX.Core.Vertical;
using Xunit;

namespace ATCX.Core.Tests;

public sealed class ProcedureConstraintsTests
{
    // Synthetic geometry, procedures, cycle labels, verification windows and constraints only.
    private static readonly FlightIdentity Flight = new("AAAA", "BBBB", "TEST1", "SYN");
    private static readonly DateTimeOffset Now = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
    private static readonly NavigationEvidence Nav = new("AAAA", "BBBB", "2601", "2601");
    private static readonly RouteFixEvidence Fix = new("POINT", 0, 0, "XX", "FIX");
    private static readonly ProcedureEvidence Star = new(ProcedureKind.Star, "SYN1", "09", "2601",
        ["POINT", "TURN", "POINT"]);
    private static readonly ProcedureEvidence Approach = new(ProcedureKind.Approach, "SYN2", "RWY09",
        "2601", ["POINT", "NEXT"]);
    private static readonly ActiveProcedureLeg Arrival = new(Star, Star with { Runway = "RWY09" }, 2, 0, "SYN");
    private static readonly ActiveProcedureLeg Final = new(Approach, Approach, 0, 2, "FINAL");
    private static readonly PublishedProcedureLimit Row = new(Star, 2, Fix, "MIN:5000FT", "MAX:210KT");
    private static readonly PublishedProcedureLimit Other = new(Approach, 0, Fix,
        "BETWEEN:4500FT:5400FT", "BETWEEN:170KT:230KT");
    private static readonly VerifiedProcedureCrossing Proof =
        new(Flight, "synthetic", "rev-one", Now.AddSeconds(-5), Now.AddSeconds(30), true, [Row]);

    private static ProcedureConstraintResult Evaluate(VerifiedProcedureCrossing proof,
        ActiveProcedureLeg[]? legs = null, NavigationEvidence? nav = null) =>
        ProcedureConstraints.Evaluate(Flight, nav ?? Nav, Fix, legs ?? [Arrival],
            new SyntheticProcedureConstraints(proof), Now);

    private static ProcedureCrossingObservation Current(DateTimeOffset at, params ActiveProcedureLeg[] legs)
    {
        var inputs = new FlightInputs();
        inputs.Publish(FlightSource.Simulator, new(at, false, 5100, -600, 220), at);
        var frame = new VerticalSimulationFrame(Flight, FlightPhase.Descent, Nav, inputs.Observe(at), at);
        return new(frame, at, "route-1", Proof.Source, Proof.Revision, Fix, legs);
    }

    private static ProcedureConstraintResult Bound(ProcedureCrossingObservation observation,
        VerifiedProcedureCrossing? proof = null) =>
        ProcedureConstraints.Evaluate(observation,
            new SyntheticProcedureConstraints((proof ?? Proof) with { Observation = observation }));

    private static void AssertDeferred(ProcedureConstraintResult result)
    {
        Assert.False(result.IsVerified);
        Assert.False(result.Applies(Current(Now, Arrival)));
        Assert.False(result.AllowsAltitude(5000));
        Assert.False(result.AllowsSpeed(210));
        Assert.Null(result.MinAltitudeFeet);
        Assert.Null(result.MaxAltitudeFeet);
        Assert.Null(result.MinSpeedKnots);
        Assert.Null(result.MaxSpeedKnots);
        Assert.Contains("报告", result.Message);
        Assert.Contains("协调", result.Message);
    }

    [Fact]
    public void SameCrossingIntersectsAllBoundsInclusivelyAndRetainsProvenance()
    {
        var current = Current(Now, Arrival, Final);
        var result = Bound(current, Proof with { Rows = [Other, Row, Row] });
        Assert.True(result.Applies(current));
        Assert.False(result.Applies(current with { Legs = [Arrival] }));
        Assert.True(result.IsSynthetic);
        Assert.Contains("合成", result.Message);
        Assert.Equal(Proof.Source, result.Source);
        Assert.Equal(Proof.Revision, result.Revision);
        Assert.Equal(Proof.VerifiedAt, result.VerifiedAt);
        Assert.Equal(Proof.ExpiresAt, result.ExpiresAt);
        Assert.Equal("2601", result.Cycle);
        Assert.Equal(Fix.Ident, result.FixIdent);
        Assert.Equal(5000, result.MinAltitudeFeet);
        Assert.Equal(5400, result.MaxAltitudeFeet);
        Assert.Equal(170, result.MinSpeedKnots);
        Assert.Equal(210, result.MaxSpeedKnots);
        Assert.True(result.AllowsAltitude(5000));
        Assert.True(result.AllowsAltitude(5400));
        Assert.True(result.AllowsSpeed(170));
        Assert.True(result.AllowsSpeed(210));
        Assert.False(result.AllowsAltitude(4999.9));
        Assert.False(result.AllowsAltitude(5400.1));
        Assert.False(result.AllowsSpeed(169.9));
        Assert.False(result.AllowsSpeed(210.1));
        Assert.False(result.AllowsAltitude(double.NaN));
        Assert.False(result.AllowsSpeed(double.PositiveInfinity));
    }

    [Theory]
    [InlineData(ProcedureKind.Star, "2601")]
    [InlineData(ProcedureKind.Approach, "2401")]
    public void IndependentlyAttestedTrainingCycleSupportsExactAndOneSidedLimits(ProcedureKind kind, string cycle)
    {
        var exact = SyntheticProcedureConstraints.Evaluate(Flight, Now, cycle, cycle, kind, "AT:5000FT", "AT:200KT");
        Assert.True(exact.AllowsAltitude(5000));
        Assert.True(exact.AllowsSpeed(200));
        Assert.False(exact.AllowsAltitude(4999));
        Assert.False(exact.AllowsSpeed(201));
        var oneSided = SyntheticProcedureConstraints.Evaluate(Flight, Now, cycle, cycle, kind,
            "MAX:5000FT", "MIN:200KT");
        Assert.Null(oneSided.MinAltitudeFeet);
        Assert.Null(oneSided.MaxSpeedKnots);
        Assert.True(oneSided.AllowsAltitude(4999));
        Assert.True(oneSided.AllowsSpeed(201));
    }

    [Fact]
    public void AbsentDimensionNeverCreatesAReplacementValue()
    {
        var noSpeed = Evaluate(Proof with { Rows = [Row with { IndicatedSpeed = null }] });
        Assert.True(noSpeed.IsVerified);
        Assert.Null(noSpeed.MinSpeedKnots);
        Assert.Null(noSpeed.MaxSpeedKnots);
        var noAltitude = Evaluate(Proof with { Rows = [Row with { Altitude = null }] });
        Assert.True(noAltitude.IsVerified);
        Assert.Null(noAltitude.MinAltitudeFeet);
        Assert.Null(noAltitude.MaxAltitudeFeet);
    }

    [Theory]
    [InlineData("MAX:4999FT", null)]
    [InlineData(null, "MIN:211KT")]
    public void DisjointRestrictionsWithholdBothDimensions(string? altitude, string? speed)
    {
        var other = Other with { Altitude = altitude, IndicatedSpeed = speed };
        var result = Evaluate(Proof with { Rows = [Row, other] }, [Arrival, Final]);
        Assert.Equal(ProcedureConstraintStatus.Conflict, result.Status);
        AssertDeferred(result);
    }

    [Theory]
    [InlineData(null, null)]
    [InlineData("", "AT:200KT")]
    [InlineData("MAX:5000", null)]
    [InlineData("AT:5000M", null)]
    [InlineData("AT:FL050", null)]
    [InlineData("MIN:5000FT:6000FT", null)]
    [InlineData("BETWEEN:5000FT:4900FT", null)]
    [InlineData("BETWEEN:5000FT", null)]
    [InlineData("AT:-2001FT", null)]
    [InlineData("MIN:60001FT", null)]
    [InlineData("MIN:2147483648FT", null)]
    [InlineData("AT:5000.5FT", null)]
    [InlineData("AT:5000\0FT", null)]
    [InlineData("AT:5000FT", "")]
    [InlineData(null, "MAX:210GS")]
    [InlineData(null, "MAX:NaNKT")]
    [InlineData(null, "MAX:1501KT")]
    [InlineData(null, "AT:0KT")]
    [InlineData(null, "APPROX:200KT")]
    public void BadRowNeverLeaksEarlierValidRestrictions(string? altitude, string? speed)
    {
        var bad = Row with { Altitude = altitude, IndicatedSpeed = speed };
        var result = Evaluate(Proof with { Rows = [Row, bad] });
        Assert.Equal(ProcedureConstraintStatus.InvalidRestriction, result.Status);
        AssertDeferred(result);
    }

    [Theory]
    [InlineData("2601", "2401")]
    [InlineData("2401", "2601")]
    [InlineData(null, "2601")]
    [InlineData("2601", null)]
    [InlineData(null, null)]
    [InlineData("2614", "2614")]
    [InlineData("2600", "2600")]
    public void MissingInvalidOrMixedAiracRequiresCoordination(string? plan, string? aircraft)
    {
        var result = SyntheticProcedureConstraints.Evaluate(Flight, Now, plan, aircraft, ProcedureKind.Star,
            "AT:5000FT", "MAX:210KT");
        AssertDeferred(result);
        Assert.Contains("AIRAC", result.Message);
    }

    [Fact]
    public void MatchingLabelsAloneOrUnavailableProviderNeverProveCurrency()
    {
        foreach (var source in new IProcedureConstraintSource?[] { null, new SyntheticProcedureConstraints(null), new Offline() })
            AssertDeferred(ProcedureConstraints.Evaluate(Flight, Nav, Fix, [Arrival], source, Now));
        AssertDeferred(Evaluate(Proof with { Source = "" }));
        AssertDeferred(Evaluate(Proof with { Revision = " " }));
        AssertDeferred(Evaluate(Proof with { Flight = Flight with { Aircraft = "OTHER" } }));
        AssertDeferred(Evaluate(Proof with { VerifiedAt = Now.AddTicks(1) }));
        AssertDeferred(Evaluate(Proof with { ExpiresAt = Now }));
        AssertDeferred(Evaluate(Proof with { Rows = [] }));
        Assert.True(Evaluate(Proof).IsVerified);
    }

    private sealed class Offline : IProcedureConstraintSource
    {
        public VerifiedProcedureCrossing? Resolve(FlightIdentity flight, DateTimeOffset now) =>
            throw new IOException("Synthetic source offline");
    }

    [Fact]
    public void RecheckRejectsClockRollbackExpiryDifferentFlightAndChangedMatchingPair()
    {
        var current = Current(Now, Arrival);
        var result = Bound(current);
        Assert.True(result.Applies(current));
        Assert.False(result.Applies(null));
        Assert.False(result.Applies(Current(Now.AddTicks(-1), Arrival)));
        AssertDeferred(Bound(Current(Proof.ExpiresAt, Arrival)));
        var last = Current(Proof.ExpiresAt.AddTicks(-1), Arrival);
        Assert.True(Bound(last).Applies(last));
        var frame = current.Frame;
        AssertDeferred(Bound(current with { Frame = frame with { Flight = Flight with { Callsign = "TEST2" } } }));
        AssertDeferred(Bound(current with { Frame = frame with { Navigation = Nav with { MissingFix = true } } }));
        var changed = Nav with { PlanCycle = "2602", AircraftCycle = "2602" };
        AssertDeferred(Bound(current with { Frame = frame with { Navigation = changed } }));
    }

    [Theory]
    [InlineData("route-version")]
    [InlineData("provider")]
    [InlineData("dataset-revision")]
    [InlineData("runway")]
    [InlineData("procedure")]
    [InlineData("transition")]
    [InlineData("occurrence")]
    [InlineData("route-offset")]
    [InlineData("sequence")]
    [InlineData("aircraft")]
    [InlineData("geometry")]
    [InlineData("time")]
    [InlineData("frame")]
    public void SameCycleAndFixIdentCannotReuseOtherCrossing(string change)
    {
        var current = Current(Now, Arrival);
        var original = Bound(current);
        Assert.True(original.Applies(current));

        ProcedureCrossingObservation WithLeg(ActiveProcedureLeg leg) => current with { Legs = [leg] };
        ProcedureCrossingObservation WithProcedure(ProcedureEvidence procedure) =>
            WithLeg(Arrival with { Planned = procedure, Aircraft = procedure });
        var changed = change switch
        {
            "route-version" => current with { RouteRevision = "route-2" },
            "provider" => current with { Source = "other" },
            "dataset-revision" => current with { Revision = "rev-two" },
            "runway" => WithProcedure(Star with { Runway = "27" }),
            "procedure" => WithProcedure(Star with { ProcedureIdent = "SYN2" }),
            "transition" => WithLeg(Arrival with { Transition = "ALT" }),
            "occurrence" => WithLeg(Arrival with { FixIndex = 0 }),
            "route-offset" => WithLeg(Arrival with { RouteStart = 3 }),
            "sequence" => WithProcedure(Star with { TransitionFixes = ["TURN", "POINT", "POINT"] }),
            "aircraft" => WithLeg(Arrival with { Aircraft = Star with { Runway = "27" } }),
            "geometry" => current with { Fix = Fix with { Longitude = 1 } },
            "time" => current with { ObservedAt = Now.AddTicks(-1) },
            "frame" => current with { Frame = current.Frame with { } },
            _ => throw new ArgumentOutOfRangeException(nameof(change))
        };

        Assert.False(original.Applies(changed));
        var stale = new SyntheticProcedureConstraints(Proof with { Observation = current });
        AssertDeferred(ProcedureConstraints.Evaluate(changed, stale));
    }

    [Fact]
    public void DirectlyBoundSourceCannotOmitRequiredCrossingEvidence()
    {
        var current = Current(Now, Arrival);
        AssertDeferred(ProcedureConstraints.Evaluate(current, new SyntheticProcedureConstraints(Proof)));
        Assert.False(Evaluate(Proof).Applies(current)); // unbound numerical analysis only
        AssertDeferred(Bound(current with { RouteRevision = " " }));
        AssertDeferred(Bound(current with { Legs = [Arrival with { RouteStart = null }] }));
        AssertDeferred(Bound(current with { Legs = [Arrival with { Transition = null }] }));
        AssertDeferred(Bound(current with { ObservedAt = Now.AddTicks(-1) }));
        AssertDeferred(Bound(current with { ObservedAt = Now.AddTicks(1) }));
        AssertDeferred(Bound(current, Proof with { Revision = "rev-two" }));
        AssertDeferred(Bound(current, Proof with { Source = "other" }));
    }

    [Fact]
    public void MutationOfAdapterOwnedLegsAndTransitionListsCannotRetargetResult()
    {
        var sequence = Star.TransitionFixes.ToArray();
        var procedure = Star with { TransitionFixes = sequence };
        var legs = new[] { Arrival with { Planned = procedure, Aircraft = procedure } };
        var current = Current(Now, legs);
        var result = Bound(current);
        Assert.True(result.Applies(current));
        sequence[1] = "OTHER";
        Assert.False(result.Applies(current));
        sequence[1] = "TURN";
        legs[0] = Arrival with { FixIndex = 0 };
        Assert.False(result.Applies(current));
    }

    [Fact]
    public void SameFixNameNeverSelectsDifferentOccurrenceGeometryOrProcedure()
    {
        foreach (var invalid in new[]
        {
            Row with { FixIndex = 0 }, Row with { Fix = Fix with { Longitude = 10 } },
            Row with { Fix = Fix with { Latitude = null } }, Row with { Fix = Fix with { Region = "YY" } },
            Row with { Procedure = Star with { ProcedureIdent = "OTHER" } },
            Row with { Procedure = Star with { NavigationCycle = "2401" } },
            Row with { Procedure = Star with { Runway = "18" } },
            Row with { Procedure = Star with { TransitionFixes = ["TURN", "POINT", "POINT"] } }, Other
        }) AssertDeferred(Evaluate(Proof with { Rows = [invalid] }));
        AssertDeferred(Evaluate(Proof, [Arrival with { FixIndex = -1 }]));
        AssertDeferred(Evaluate(Proof, [Arrival with { FixIndex = 3 }]));
        AssertDeferred(Evaluate(Proof, [Arrival with { Aircraft = Star with { Runway = "18" } }]));
        AssertDeferred(Evaluate(Proof, nav: Nav with { PlanCycle = "2401", AircraftCycle = "2401" }));
        AssertDeferred(Evaluate(Proof, nav: Nav with { MissingFix = true }));
        AssertDeferred(Evaluate(Proof, nav: Nav with { Destination = "CCCC" }));
    }

    [Fact]
    public void MixedRunwaysAmbiguousSelectionAndPartialCoverageCannotPass()
    {
        var opposite = Approach with { Runway = "27" };
        var conflict = Evaluate(Proof with { Rows = [Row, Other with { Procedure = opposite }] },
            [Arrival, new(opposite, opposite, 0)]);
        Assert.Equal(ProcedureConstraintStatus.Conflict, conflict.Status);
        AssertDeferred(conflict);
        AssertDeferred(Evaluate(Proof, [Arrival, Arrival]));
        AssertDeferred(Evaluate(Proof, [Arrival, Final]));
        AssertDeferred(Evaluate(Proof, []));
        AssertDeferred(SyntheticProcedureConstraints.Evaluate(Flight, Now, "2601", "2601", ProcedureKind.Sid,
            "MIN:5000FT", null));
    }
}
