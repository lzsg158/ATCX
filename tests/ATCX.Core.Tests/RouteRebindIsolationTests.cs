using ATCX.Core.Continuity;
using ATCX.Core.Control;
using ATCX.Core.Domain;
using ATCX.Speech.VoicePro;
using Xunit;

namespace ATCX.Core.Tests;

// Artificial two-party test doubles. No service or user input is authorized by these fixtures.
public sealed class RouteRebindIsolationTests
{
    private static readonly DateTimeOffset Now = DateTimeOffset.UnixEpoch.AddDays(1);
    private readonly FlightContinuityEngine session = new(new("ZBAD", "ZSJN", "CCA1234", "A320"));
    private readonly FlightSample sample = new(Now, true, 110, 0, 0) { Simulator = new(2, null, "Synthetic") };
    private static readonly FlightPlanImportResult Plan = FlightPlanCompatibility.Parse("""
        {"origin":{"icao":"ZBAD"},"destination":{"icao":"ZSJN"},"params":{"airac":"2001"},
         "atc":{"callsign":"CCA1234"},"aircraft":{"icao_code":"A320"},
         "navlog":[{"ident":"ZBAD","lat":1,"lon":2},{"ident":"ZSJN","lat":2,"lon":3}]}
        """);
    private static readonly OperationalContext Context = new("ZBAD", null, true, false, true, true, true,
        AuthorityMode.AuthorizedSimulation);
    private readonly Authority authority = new();
    private readonly Reviewer reviewer;
    private readonly VoiceReviewedRouteController source;
    private readonly SimulationControllerDriver driver;

    private sealed class Authority : ISimulationRouteAuthority
    {
        public long Id { get; set; } = 1;
        public Action? During;
        public RouteOrder Authorize(RouteCheck check)
        {
            During?.Invoke();
            return new(check, Id, "TEST", check.At, Context, Plan.FixEvidence!);
        }
    }

    private sealed class Reviewer(NavigationSnapshot snapshot) : ISimulationRouteReviewer
    {
        public Action? During;
        public RouteProof Review(RouteCheck check)
        {
            During?.Invoke();
            return new(check, "TEST", Plan, snapshot, 11, 22);
        }
    }

    public RouteRebindIsolationTests()
    {
        session.Inputs.Publish(FlightSource.Simulator, sample, Now);
        var snapshot = new NavigationSnapshot(session.Flight, Now, "2001", Plan.FixEvidence!.ToArray(), null, null);
        session.Navigation = NavigationCompatibility.Assess(session.Flight, Plan, snapshot, null, false,
            Now, TrackingMode.Simulator, planRevision: 11, snapshotRevision: 22,
            simulatorRevision: session.Inputs.Observe(Now).SourceRevision).Review.Evidence;
        reviewer = new(snapshot);
        source = new(session, authority, reviewer);
        driver = new(session, source);
    }

    private bool changed;
    private void ChangeBinding()
    {
        var before = session.Inputs.Observe(Now);
        session.Inputs.Publish(FlightSource.AircraftAdapter, sample, Now);
        session.Inputs.Publish(FlightSource.AircraftAdapter, null, Now);
        var after = session.Inputs.Observe(Now);
        changed = ReferenceEquals(before.Sample, after.Sample) && before.SourceRevision == after.SourceRevision;
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ReboundDuringProviderConsumesTheDeniedId(bool duringReview)
    {
        if (duringReview) reviewer.During = ChangeBinding;
        else authority.During = ChangeBinding;
        driver.Tick(Now, Language.ChineseMandarin);
        Assert.Null(driver.Automation.Clearances.Current);
        Assert.True(changed);
        authority.During = reviewer.During = null;
        driver.Tick(Now, Language.ChineseMandarin);
        Assert.Null(driver.Automation.Clearances.Current);
        authority.Id = 2;
        driver.Tick(Now, Language.ChineseMandarin);
        var current = Assert.IsType<ClearanceRecord>(driver.Automation.Clearances.Current);
        Assert.Equal(2, current.Id);
        Assert.Equal(ClearanceStatus.AwaitingReadback, current.Status);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ReboundAtReadbackInvalidatesBothProviderAndCore(bool duringReview)
    {
        driver.Tick(Now, Language.ChineseMandarin);
        var gate = driver.Automation.Clearances;
        var issued = Assert.IsType<ClearanceRecord>(gate.Current);
        if (duringReview) reviewer.During = ChangeBinding;
        else ChangeBinding();
        Assert.Null(source.ReviewReadback(session.Flight, issued, Now));
        Assert.True(changed);
        reviewer.During = null;
        Assert.Null(source.ReviewReadback(session.Flight, issued, Now));
        Assert.False(source.VerifyReference(session.Flight, session.Navigation, issued.Instruction));
        Assert.False(gate.TryReadback(issued.Id, session.Flight.Callsign, issued.Instruction, Context, Now));
        Assert.NotEqual(ClearanceStatus.Active, gate.Current?.Status);
        Assert.False(driver.Automation.Handoffs.IsPending);
    }
}
