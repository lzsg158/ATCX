using ATCX.Core.Acc;
using ATCX.Core.Continuity;
using ATCX.Core.Domain;
using ATCX.Core.Traffic;
using ATCX.Core.Vertical;
using Xunit;

namespace ATCX.Core.Tests;

// Synthetic inputs only. No MSFS, operational navigation or aircraft performance claims.
public sealed class SimulatorVerticalSourceTests
{
    private static readonly DateTimeOffset Now = DateTimeOffset.UnixEpoch.AddDays(1);
    private static readonly FlightIdentity Flight = new("ZBAD", "ZSJN", "CCA1234", "A320");
    private static readonly FlightSample Sample = new(Now, false, 34000, 0, 430)
        { Simulator = new(6, null, "Test aircraft") };

    private sealed class Provider(Func<VerticalSimulationFrame, VerticalSimulationEvidence?> resolve)
        : IVerticalSimulationSource
    {
        public VerticalSimulationEvidence? Observe(VerticalSimulationFrame frame) => resolve(frame);
    }

    private static VerticalSimulationEvidence Evidence(VerticalSimulationFrame frame) =>
        new(frame, Sample.At, NavigationRouteVerified: true, TrafficPictureFresh: true,
            DestinationElevationFeet: 90, DistanceToDestinationNm: 230);

    private readonly FlightAutomation host;
    private readonly NavigationCompatibility review;
    private readonly FlightObservation observed;
    private readonly VerticalSimulationFrame frame;
    private long generation = 6;
    private SeatTraffic? traffic;

    public SimulatorVerticalSourceTests()
    {
        var session = new FlightContinuityEngine(Flight);
        for (var phase = FlightPhase.Pushback; phase <= FlightPhase.Cruise; phase++)
            session.Report(phase, Now.AddSeconds(-1), Language.InternationalEnglish);
        host = new(session, resumedAt: Now.AddSeconds(-1));
        session.Inputs.Publish(FlightSource.Simulator, Sample, Now);
        observed = session.Inputs.Observe(Now);
        var plan = FlightPlanCompatibility.Parse("""
            {"origin":{"icao":"ZBAD"},"destination":{"icao":"ZSJN"},"params":{"airac":"2001"},
             "navlog":[{"ident":"T1","lat":1,"lon":2}]}
            """);
        var snapshot = new NavigationSnapshot(Flight, Now, "2001", [new("T1", 1, 2)], null, null);
        review = NavigationCompatibility.Assess(Flight, plan, snapshot, null, false, Now,
            TrackingMode.Simulator, planRevision: 1, snapshotRevision: 1, simulatorRevision: observed.SourceRevision);
        session.Navigation = review.Review.Evidence;
        frame = new(Flight, session.Phase, session.Navigation, observed, Now);
    }

    private SimulatorVerticalSource Bind(IVerticalSimulationSource? provider = null, double? ias = 241)
    {
        var live = new SimulatorVerticalSource(g => g == generation, _ => traffic, provider);
        live.Publish(observed, Sample, ias);
        live.Review(review);
        return live;
    }

    [Fact]
    public void NativeMeasurementsAndMatchingRouteAloneNeverVerifyAPlan()
    {
        var live = Bind();
        Assert.Equal(241d, live.IndicatedSpeed(observed, Now));
        Assert.Null(live.Observe(frame));
        var report = host.EvaluateVertical(Now, live);
        Assert.False(report.TrustedInputs);
        Assert.Null(report.Tod);
        Assert.True(report.Compliance.Alerts.HasFlag(VerticalComplianceAlert.NavigationUnverified));
        Assert.Null(host.Clearances.Current);
    }

    [Fact]
    public void CurrentIndependentEvidenceJoinsIasNotGroundSpeedAndDoesNotGrantAuthority()
    {
        var live = Bind(new Provider(Evidence));
        var result = Assert.IsType<VerticalSimulationEvidence>(live.Observe(frame));
        Assert.Same(frame, result.Frame);
        Assert.Equal(Sample.At, result.ObservedAt);
        Assert.Equal(241d, result.IndicatedSpeedKnots);
        Assert.False(result.TrafficPictureFresh);
        Assert.False(result.WeatherCurrent);
        Assert.Null(result.Profile);
        Assert.Null(result.Constraints);
        var report = host.EvaluateVertical(Now, live);
        Assert.True(report.TrustedInputs);
        Assert.False(report.IsClearance);
        Assert.Null(report.Tod);
        Assert.Null(host.Clearances.Current);
    }

    [Fact]
    public void SeatTrafficVetoesClaimsForDegradedOrDifferentOwnshipAndNeverAddsCoverage()
    {
        var live = Bind(new Provider(Evidence));
        var own = SimConnectAccTrackAdapter.FromOwnAircraft(1, 2, 34000, 241, 100, Now,
            Flight.Callsign, 0) with { GroundSpeedKnots = 430 };
        traffic = new(ControllerPosition.Center, 0, 0, false, [own]);
        Assert.True(live.Observe(frame)!.TrafficPictureFresh);
        var missing = Bind(new Provider(f => Evidence(f) with { TrafficPictureFresh = false }));
        Assert.False(missing.Observe(frame)!.TrafficPictureFresh);
        traffic = traffic with { Degraded = true };
        Assert.False(live.Observe(frame)!.TrafficPictureFresh);
        traffic = traffic with { Degraded = false, Tracks = [own with { UpdatedAtUtc = Now.AddSeconds(-1) }] };
        Assert.False(live.Observe(frame)!.TrafficPictureFresh);
    }

    [Theory]
    [InlineData(null)]
    [InlineData(0d)]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    [InlineData(1501d)]
    public void InvalidNativeIasIsNeverFilledFromThePlan(double? value)
    {
        var live = Bind(new Provider(f => Evidence(f) with { IndicatedSpeedKnots = 241 }), value);
        Assert.Null(live.IndicatedSpeed(observed, Now));
        Assert.Null(live.Observe(frame));
    }

    [Fact]
    public void ExpiryDisconnectSameSampleAndSameGenerationCannotReviveAnOldBinding()
    {
        var live = Bind(new Provider(Evidence));
        Assert.Null(live.IndicatedSpeed(observed, Now.AddSeconds(6)));
        generation++;
        Assert.Null(live.Observe(frame));
        generation--;
        var inputs = host.Session.Inputs;
        inputs.Publish(FlightSource.Simulator, null, Now);
        inputs.Publish(FlightSource.Simulator, Sample, Now);
        Assert.Same(Sample, inputs.Observe(Now).Sample);
        Assert.Null(live.IndicatedSpeed(inputs.Observe(Now), Now));
        Assert.False(host.EvaluateVertical(Now, live).TrustedInputs);
    }

    [Fact]
    public void RejectLabelsOnlyReplacedRouteAndStaleOrContradictoryEvidence()
    {
        var live = Bind(new Provider(Evidence));
        live.Review(review with { Status = CompatibilityStatus.LabelsOnly });
        Assert.Null(live.Observe(frame));
        live.Review(review);
        Assert.Null(live.Observe(frame with { Navigation = frame.Navigation with { } }));
        Assert.Null(Bind(new Provider(f => Evidence(f with { }))).Observe(frame));
        Assert.Null(Bind(new Provider(f => Evidence(f) with { ObservedAt = Now.AddSeconds(-1) })).Observe(frame));
        Assert.Null(Bind(new Provider(f => Evidence(f) with { IndicatedSpeedKnots = 430 })).Observe(frame));
        Assert.Null(Bind(new Provider(f => Evidence(f) with { DistanceToDestinationNm = double.NaN })).Observe(frame));
        Assert.Null(Bind(new Provider(f => Evidence(f) with { DestinationElevationFeet = null })).Observe(frame));
    }

    [Fact]
    public void ProviderFaultOrReloadDuringCallbackDowngradesWithoutCaching()
    {
        var live = Bind(new Provider(f => { generation++; return Evidence(f); }));
        Assert.False(host.EvaluateVertical(Now, live).TrustedInputs);
        generation--;
        var broken = Bind(new Provider(_ => throw new InvalidOperationException()));
        Assert.False(host.EvaluateVertical(Now, broken).TrustedInputs);
        Assert.Null(host.Clearances.Current);
    }

    [Fact]
    public void SyntheticProfileIsNotAProductionAircraftModel()
    {
        var profile = new AircraftVerticalPerformanceProfile("A320", 1000, 2000, [],
            new("test", "test", "demo", PerformanceUnits.FeetKgKnotsFpm, PerformanceSource.Synthetic));
        var live = Bind(new Provider(f => Evidence(f) with
        {
            Profile = profile, TodRoute = new("A320", "route", "ZSJN", "2001", 1500, 10, 10)
        }));
        Assert.Null(live.Observe(frame));
        Assert.Null(host.EvaluateVertical(Now, live).Tod);
    }
}
