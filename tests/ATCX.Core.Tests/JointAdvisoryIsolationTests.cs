using ATCX.Core.Acc;
using ATCX.Core.Airports;
using ATCX.Core.Continuity;
using ATCX.Core.Domain;
using ATCX.Core.Radio;
using ATCX.Core.Vertical;
using ATCX.SimConnect.Windows;
using ATCX.Speech.VoicePro;
using Xunit;

namespace ATCX.Core.Tests;

// All data below are artificial. No DLL, microphone, network or simulator involved.
public sealed class JointAdvisoryIsolationTests
{
    private sealed class NoCom : IAircraftRadioAdapter
    {
        public RadioAdapterKind Kind => RadioAdapterKind.SimConnectGeneric;
        public int Calls;
        public Task<RadioState> ReadStateAsync(CancellationToken token = default)
        { Calls++; throw new InvalidOperationException(); }
        public Task SetStandbyAsync(ComRadio radio, RadioFrequency frequency, CancellationToken token = default)
        { Calls++; throw new InvalidOperationException(); }
        public Task SwapActiveStandbyAsync(ComRadio radio, CancellationToken token = default)
        { Calls++; throw new InvalidOperationException(); }
    }

    [Fact]
    public async Task NoDirectoryLabelOrBareNumberCanReachEitherComAdapterPath()
    {
        var adapter = new NoCom();
        var tuning = new RadioTuningService(adapter);
        var cities = SimulatedCityDirectory.LoadDefault().Cities.SelectMany(c => c.Channels);
        var airports = new SimulatedAirportChannelDirectory().GetAll().SelectMany(a =>
            new[] { a.Delivery, a.Ground, a.Tower, a.Departure, a.Approach });
        foreach (var label in cities.Concat(airports))
        {
            Assert.StartsWith("SIM-", label);
            foreach (var value in new[] { label, label[4..] })
            foreach (var radio in Enum.GetValues<ComRadio>())
            {
                Assert.Equal(RadioOperationStatus.InvalidFrequency,
                    (await tuning.TuneManualAsync(radio, value)).Status);
                Assert.Equal(RadioOperationStatus.InvalidFrequency,
                    (await tuning.ApplyHandoverAsync(radio, value, true, true)).Status);
            }
        }
        Assert.Equal(0, adapter.Calls);
    }

    [Theory]
    [InlineData(Language.ChineseMandarin, "国航幺两三四，申请下降")]
    [InlineData(Language.InternationalEnglish, "CCA1234 request descent")]
    public void ConcurrentLocalReadingsAndRouteReviewAreNotAController(Language language, string pilot)
    {
        var at = DateTimeOffset.UnixEpoch.AddDays(1);
        var session = new FlightContinuityEngine(new("ZBAD", "ZSJN", "CCA1234", "A320"));
        for (var phase = FlightPhase.Pushback; phase <= FlightPhase.Cruise; phase++)
            session.Report(phase, at.AddSeconds(-1), language);
        var bridge = new VoiceReadbackBridge(session, resumedAt: at);
        var own = new FlightSample(at, false, 31000, 0, 440) { Simulator = new(7, "A320", "Synthetic") };
        session.Inputs.Publish(FlightSource.Simulator, own, at);
        var observed = session.Inputs.Observe(at);
        var plan = FlightPlanCompatibility.Parse("""
            {"origin":{"icao":"ZBAD"},"destination":{"icao":"ZSJN"},"params":{"airac":"2001"},
             "atc":{"callsign":"CCA1234"},"aircraft":{"icao_code":"A320"},
             "navlog":[{"ident":"ZBAD","lat":0,"lon":1},{"ident":"ZSJN","lat":0,"lon":3}]}
            """);
        var onboard = new NavigationSnapshot(session.Flight, at, "2001", plan.FixEvidence!.ToArray(), null, null);
        var review = NavigationCompatibility.Assess(session.Flight, plan, onboard, null, false, at,
            TrackingMode.Simulator, planRevision: 1, snapshotRevision: 1, simulatorRevision: observed.SourceRevision);
        session.Navigation = review.Review.Evidence;
        var vertical = new SimulatorVerticalSource(g => g == 7, _ => null);
        vertical.Publish(observed, own, 250);
        vertical.Review(review);
        Assert.Equal(250d, vertical.IndicatedSpeed(observed, at));
        var weather = Assert.IsType<LocalAtmosphere>(SimConnectNativeClient.DecodeAtmosphere(
            7, at, at, [0, 2, 31000, 9, -30, 270, 20]));
        Assert.True(weather.Fresh(7, at));
        var meta = new RouteProvenance("ZSJN", "2001", 1, "SYNTHETIC", "1", at.AddDays(-1), at.AddDays(1));
        var distance = Assert.IsType<ReviewedRouteDistance>(
            ReviewedRouteDistance.Confirm(session, plan, onboard, meta, at, true));
        var advisory = Assert.IsType<RouteDistanceAdvisory>(distance.Measure(
            new(own, new(at, onboard.AircraftFixes![1], onboard.AircraftFixes.Length), new GeoPoint(weather.Latitude, weather.Longitude)),
            at, g => g == 7));
        Assert.False(advisory.IsClearance);
        var driver = bridge.Driver;
        driver.Tick(at, language);
        driver.Receive(pilot, language, at);
        driver.Tick(at, language);
        var report = driver.Automation.EvaluateVertical(at, vertical);
        Assert.False(report.TrustedInputs);
        Assert.False(report.IsClearance);
        Assert.Null(report.Tod);
        Assert.Null(driver.Automation.Clearances.Current);
        Assert.Null(bridge.Capture(driver.Automation.Clearances.Current, 1, at));
        Assert.False(driver.Automation.Handoffs.IsPending);
    }
}
