using ATCX.Core.Acc;
using ATCX.Core.Continuity;
using ATCX.Core.Domain;
using ATCX.Core.Vertical;
using Xunit;

namespace ATCX.Core.Tests;

// Intentionally fictitious geometry and old cycle, never an operational route.
public sealed class ReviewedRouteDistanceTests
{
    private static readonly DateTimeOffset At = DateTimeOffset.UnixEpoch.AddDays(10);
    private static readonly FlightIdentity Flight = new("ZBAD", "ZSJN", "CCA1234", "A320");
    private readonly FlightContinuityEngine session = new(Flight);
    private readonly RouteFixEvidence[] chain = [new("ZBAD", 0, 0), new("ABC", 0, 1), new("ZSJN", 1, 1)];
    private readonly FlightPlanImportResult plan;
    private readonly NavigationSnapshot snapshot;
    private readonly RouteProvenance data = new("ZSJN", "2001", 123, "Synthetic test", "T1",
        At.AddDays(-1), At.AddDays(1));
    private readonly FlightSample sample = new(At, false, 34000, 0, 430)
        { Simulator = new(5, null, "Test aircraft") };
    private readonly NativeRoutePosition native;

    public ReviewedRouteDistanceTests()
    {
        for (var phase = FlightPhase.Pushback; phase <= FlightPhase.Cruise; ++phase)
            session.Report(phase, At.AddSeconds(-1), Language.InternationalEnglish);
        session.Inputs.Publish(FlightSource.Simulator, sample, At);
        plan = new(true, FlightPlanFormat.JsonV2, new("ZBAD", "ZSJN", "2001"), "CCA1234", "A320",
            true, ["ZBAD", "ABC", "ZSJN"], FixEvidence: chain);
        snapshot = new(Flight, At.AddSeconds(-5), "2001", chain.ToArray(), null, null);
        session.Navigation = NavigationCompatibility.Assess(Flight, plan, snapshot, null, false, At,
            TrackingMode.Simulator, planRevision: 1, snapshotRevision: 3,
            simulatorRevision: session.Inputs.Observe(At).SourceRevision).Review.Evidence;
        native = new(sample, new(At, chain[1], 3), new(0, 0.5));
    }

    private ReviewedRouteDistance Review() => Assert.IsType<ReviewedRouteDistance>(
        ReviewedRouteDistance.Confirm(session, plan, snapshot, data, At, true));

    [Fact]
    public void UsesTheReviewedChainNotTheDirectChordAndCannotGrantAuthority()
    {
        var route = Review();
        var result = Assert.IsType<RouteDistanceAdvisory>(route.Measure(native, At, g => g == 5));
        Assert.InRange(result.RemainingNm, 90, 90.2);
        Assert.True(result.RemainingNm > AccConflictDetector.DistanceNm(native.Position, new(1, 1)) + 20);
        Assert.Equal(123, result.Reference.ElevationFeet);
        Assert.Equal("ABC", result.NextFix);
        Assert.False(result.IsClearance);
        var host = new FlightAutomation(session, resumedAt: At);
        Assert.False(host.EvaluateVertical(At).TrustedInputs);
        Assert.Null(host.Clearances.Current);
        Assert.Null(host.EvaluateVertical(At).Tod);
    }

    [Fact]
    public void NextFixAdvancesOnlyWithNewGpsAndCurrentSample()
    {
        var route = Review();
        Assert.NotNull(route.Measure(native, At, _ => true));
        var next = native with { Gps = new(At, chain[2], 3), Position = new(0.5, 1) };
        Assert.Null(route.Measure(next, At, _ => true));
        var later = At.AddSeconds(1);
        var updated = sample with { At = later };
        session.Inputs.Publish(FlightSource.Simulator, updated, later);
        Assert.Null(route.Measure(native, later, _ => true));
        var result = route.Measure(next with { Sample = updated, Gps = next.Gps with { ReceivedUtc = later } },
            later, _ => true);
        Assert.InRange(result!.RemainingNm, 30, 30.1);
        Assert.Null(route.Measure(native with { Sample = updated }, later, _ => true));
    }

    [Theory]
    [InlineData(0.1, 0.5)]
    [InlineData(0, -0.2)]
    [InlineData(0, 1.5)]
    [InlineData(double.NaN, 0.5)]
    [InlineData(0, 181)]
    public void RejectsOffTrackBeforeAfterAndInvalidCoordinates(double lat, double lon) =>
        Assert.Null(Review().Measure(native with { Position = new(lat, lon) }, At, _ => true));

    [Fact]
    public void GpsCannotBeAbsentWrongOrStale()
    {
        var route = Review();
        Assert.Null(route.Measure(null, At, _ => true));
        foreach (var bad in new[] { native.Gps with { WaypointCount = 4 }, native.Gps with { Next = chain[0] },
            native.Gps with { Next = new("ABC", 0, 2) }, native.Gps with { Next = new("ABC", null, 1) },
            native.Gps with { ReceivedUtc = At.AddSeconds(-3) }, native.Gps with { ReceivedUtc = At.AddSeconds(1) } })
            Assert.Null(route.Measure(native with { Gps = bad }, At, _ => true));
        Assert.Null(route.Measure(native, At.AddSeconds(6), _ => true));
        Assert.Null(route.Measure(native, At, _ => false));
        Assert.Null(route.Measure(native with { Sample = sample with { } }, At, _ => true));
    }

    [Fact]
    public void RejectsUnconfirmedExpiredMissingAndMisidentifiedSources()
    {
        Assert.Null(ReviewedRouteDistance.Confirm(session, plan, snapshot, data, At, false));
        foreach (var bad in new[] { data with { Destination = "ZBAD" }, data with { Cycle = "2012" },
            data with { ElevationFeet = double.NaN }, data with { Revision = "" }, data with { Source = " " },
            data with { Source = new string('a', 141) }, data with { Revision = new string('b', 65) },
            data with { EffectiveUtc = At.AddMinutes(1) }, data with { ExpiresUtc = At } })
            Assert.Null(ReviewedRouteDistance.Confirm(session, plan, snapshot, bad, At, true));
        Assert.Null(ReviewedRouteDistance.Confirm(session, plan with { Callsign = "CCA1235" }, snapshot, data, At, true));
        Assert.Null(ReviewedRouteDistance.Confirm(session, plan, snapshot with { Cycle = "2012" }, data, At, true));
        Assert.Null(ReviewedRouteDistance.Confirm(session, plan, snapshot with { CapturedUtc = At.AddMinutes(-16) }, data, At, true));
    }

    [Fact]
    public void DuplicateIdentAndTruncatedEndpointAreNeverJoined()
    {
        foreach (var mid in new[] { new RouteFixEvidence("ZBAD", 0, 1), new RouteFixEvidence("ABC", 0, 1) })
        {
            var route = new[] { chain[0], mid, mid.Ident == "ABC" ? new("OTHER", 1, 1) : chain[^1] };
            var changed = plan with { FixEvidence = route, FixIdents = route.Select(f => f.Ident).ToArray() };
            Assert.Null(ReviewedRouteDistance.Confirm(session, changed,
                snapshot with { AircraftFixes = route }, data, At, true));
        }
    }

    [Fact]
    public void ReplacingEquivalentNavigationRequiresNewReview()
    {
        var route = Review();
        session.Navigation = session.Navigation with { };
        Assert.Null(route.Measure(native, At, _ => true));
    }

    [Fact]
    public void GenerationCheckCannotSpliceAReconnectedSameSample()
    {
        var route = Review();
        Assert.Null(route.Measure(native, At, _ =>
        {
            session.Inputs.Publish(FlightSource.Simulator, null, At);
            session.Inputs.Publish(FlightSource.Simulator, sample, At);
            return true;
        }));
    }

    [Fact]
    public void NavigationAndPhaseChangesDuringGenerationCheckRejectTheCalculation()
    {
        var route = Review();
        Assert.Null(route.Measure(native, At, _ =>
        {
            session.Navigation = session.Navigation with { };
            return true;
        }));
        var review = Review();
        Assert.Null(review.Measure(native, At, _ =>
        {
            session.Report(FlightPhase.Descent, At, Language.InternationalEnglish);
            return true;
        }));
    }

    [Fact]
    public void ReferenceExpiryWithdrawsEvenWithFreshGps()
    {
        var route = ReviewedRouteDistance.Confirm(session, plan, snapshot, data with { ExpiresUtc = At.AddSeconds(1) }, At, true);
        Assert.NotNull(route!.Measure(native, At, _ => true));
        Assert.Null(route.Measure(native, At.AddSeconds(1), _ => true));
    }
}
