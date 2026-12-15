using ATCX.Core.Acc;
using ATCX.Core.Continuity;
using ATCX.Core.Domain;
using ATCX.Core.Vertical;
using Xunit;

namespace ATCX.Core.Tests;

// Deliberately fictitious geometry crossing the date line; not an actual airport or route.
public sealed class RouteMeasurementIsolationTests
{
    private static readonly DateTimeOffset Now = DateTimeOffset.UnixEpoch.AddDays(1);
    private readonly FlightContinuityEngine session = new(new("ZBAD", "ZSJN", "CCA1234", "A320"));
    private readonly FlightSample sample = new(Now, false, 31000, 0, 400) { Simulator = new(3, "A320", "Test") };
    private readonly NavigationSnapshot snapshot;
    private readonly ReviewedRouteDistance route;

    public RouteMeasurementIsolationTests()
    {
        for (var p = FlightPhase.Pushback; p <= FlightPhase.Cruise; p++)
            session.Report(p, Now.AddSeconds(-1), Language.ChineseMandarin);
        session.Inputs.Publish(FlightSource.Simulator, sample, Now);
        var plan = FlightPlanCompatibility.Parse("""
            {"origin":{"icao":"ZBAD"},"destination":{"icao":"ZSJN"},"params":{"airac":"2001"},
             "atc":{"callsign":"CCA1234"},"aircraft":{"icao_code":"A320"},
             "navlog":[{"ident":"ZBAD","lat":0,"lon":179},{"ident":"TEST","lat":0,"lon":-179},
                       {"ident":"ZSJN","lat":0,"lon":-178}]}
            """);
        snapshot = new(session.Flight, Now, "2001", plan.FixEvidence!.ToArray(), null, null);
        var review = NavigationCompatibility.Assess(session.Flight, plan, snapshot, null, false, Now,
            TrackingMode.Simulator, planRevision: 1, snapshotRevision: 1,
            simulatorRevision: session.Inputs.Observe(Now).SourceRevision);
        session.Navigation = review.Review.Evidence;
        var meta = new RouteProvenance("ZSJN", "2001", 1, "SYNTHETIC", "1", Now.AddDays(-1), Now.AddDays(1));
        route = Assert.IsType<ReviewedRouteDistance>(ReviewedRouteDistance.Confirm(session, plan, snapshot, meta, Now, true));
    }

    private NativeRoutePosition Fix(double longitude, int next = 1) =>
        new(sample, new(Now, snapshot.AircraftFixes![next], 3), new GeoPoint(0, longitude));

    [Fact]
    public void StraightLegUsesTheShortArcAndNeverVerifiesAnyVerticalEvidence()
    {
        var automation = new FlightAutomation(session, resumedAt: Now);
        var position = Fix(180);
        snapshot.AircraftFixes![2] = new("ZSJN", 0, 0);
        var value = Assert.IsType<RouteDistanceAdvisory>(route.Measure(position, Now, g => g == 3));
        Assert.InRange(value.RemainingNm, 119, 121);
        Assert.False(value.IsClearance);
        Assert.Null(route.Measure(Fix(0), Now, _ => true));
        var advisory = automation.EvaluateVertical(Now, new SimulatorVerticalSource(_ => true, _ => null));
        Assert.False(advisory.TrustedInputs);
        Assert.Null(advisory.Tod);
        Assert.Null(automation.Clearances.Current);
    }

    [Theory]
    [InlineData("nav-copy")]
    [InlineData("adapter-aba")]
    [InlineData("same-sample-reconnect")]
    [InlineData("disputed")]
    public void InvalidationCannotBeMaskedByEqualTelemetryAndGeneration(string cause)
    {
        var position = Fix(180);
        Assert.NotNull(route.Measure(position, Now, _ => true));
        if (cause == "nav-copy") session.Navigation = session.Navigation with { };
        Assert.Null(route.Measure(position, Now, _ =>
        {
            if (cause == "adapter-aba")
            {
                session.Inputs.Publish(FlightSource.AircraftAdapter, sample, Now);
                session.Inputs.Publish(FlightSource.AircraftAdapter, null, Now);
            }
            if (cause == "same-sample-reconnect")
            {
                session.Inputs.Publish(FlightSource.Simulator, null, Now);
                session.Inputs.Publish(FlightSource.Simulator, sample, Now);
            }
            if (cause == "disputed") session.Inputs.Publish(FlightSource.Simulator, sample with { OnGround = true }, Now);
            return true;
        }));
    }

    [Fact]
    public void SameTimestampCannotAdvanceToAnotherLegAtTheSharedVertex()
    {
        var incoming = Fix(-179);
        Assert.NotNull(route.Measure(incoming, Now, _ => true));
        Assert.Null(route.Measure(Fix(-179, 2), Now, _ => true));
        Assert.NotNull(route.Measure(incoming, Now, _ => true));
    }
}
