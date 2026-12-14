using ATCX.Core.Continuity;
using ATCX.Core.Domain;
using ATCX.Core.Vertical;
using Xunit;

namespace ATCX.Core.Tests;

public sealed class VerticalSimulationHostTests
{
    private static readonly DateTimeOffset Start = new(2026, 12, 14, 14, 10, 0, TimeSpan.Zero);
    private static readonly FlightIdentity Flight = new("ZBAD", "ZSJN", "CCA1234", "A320");

    private sealed class Source(Func<VerticalSimulationFrame, VerticalSimulationEvidence?> callback)
        : IVerticalSimulationSource
    {
        public VerticalSimulationEvidence? Observe(VerticalSimulationFrame frame) => callback(frame);
    }

    private static FlightAutomation Cruise()
    {
        var engine = new FlightContinuityEngine(Flight)
        {
            Levels = new(36000, 7000),
            Navigation = new NavigationEvidence("ZBAD", "ZSJN", "2012", "2012")
        };
        for (var phase = FlightPhase.Pushback; phase <= FlightPhase.Cruise; ++phase)
            engine.Report(phase, Start, Language.InternationalEnglish);
        return new(engine, resumedAt: Start);
    }

    private static void Sample(FlightAutomation host, DateTimeOffset at) =>
        host.Session.Inputs.Publish(FlightSource.Simulator, new(at, false, 36000, 0, 435), at);

    private static VerticalSimulationEvidence Evidence(VerticalSimulationFrame frame) =>
        new(frame, frame.EvaluatedAt, NavigationRouteVerified: true, TrafficPictureFresh: true,
            WeatherCurrent: true, DestinationElevationFeet: 100, DistanceToDestinationNm: 280,
            IndicatedSpeedKnots: 250);

    [Fact]
    public void CurrentBoundEvidenceCanPlanButCannotIssueATarget()
    {
        var host = Cruise();
        var at = Start.AddSeconds(1);
        Sample(host, at);
        var advisory = host.EvaluateVertical(at, new Source(Evidence));
        Assert.True(advisory.TrustedInputs);
        Assert.False(advisory.IsClearance);
        Assert.Null(host.Clearances.Current);
        Assert.Null(advisory.Tod); // No verified aircraft performance supplied.
        Assert.NotEqual(VerticalAdvisoryStatus.Ready, advisory.Compliance.Plan.Status);
    }

    [Fact]
    public void TodRequiresRouteDatasetToMatchSessionEvenWithVerifiedEvidence()
    {
        var host = Cruise();
        var at = Start.AddSeconds(1);
        Sample(host, at);
        // Deliberately fictitious grid, not A320 performance data.
        var grid = new AircraftVerticalPerformanceProfile("A320", 1000, 2000,
            (from h in new[] { 0, 39000 }
             from w in new[] { 1000, 2000 }
             select new AircraftVerticalPerformancePoint(h, w, 1000, 1500)).ToArray(),
            new PerformanceProvenance("synthetic test", "internal-test", "demo",
                PerformanceUnits.FeetKgKnotsFpm, PerformanceSource.Synthetic));
        var route = new TodRouteContext("A320", "route-demo", "ZSJN", "2012", 1500, 20, 10);
        var good = host.EvaluateVertical(at, new Source(frame => Evidence(frame) with
            { Profile = grid, TodRoute = route }));
        Assert.NotNull(good.Tod?.EstimatedTopOfDescentNm);
        Assert.False(good.Tod.IsClearance);
        var mismatch = host.EvaluateVertical(at, new Source(frame => Evidence(frame) with
            { Profile = grid, TodRoute = route with { NavigationVersion = "2011" } }));
        Assert.Null(mismatch.Tod);
        Assert.Null(host.Clearances.Current);
    }

    [Fact]
    public void BufferedFrameAndProviderFaultCannotReinstatePlanningInputs()
    {
        var host = Cruise();
        var at = Start.AddSeconds(1);
        Sample(host, at);
        VerticalSimulationEvidence? archived = null;
        Assert.True(host.EvaluateVertical(at, new Source(frame => archived = Evidence(frame))).TrustedInputs);
        at = at.AddSeconds(1);
        Sample(host, at);
        Assert.False(host.EvaluateVertical(at, new Source(_ => archived)).TrustedInputs);
        Assert.False(host.EvaluateVertical(at, new Source(_ => throw new InvalidOperationException())).TrustedInputs);
        Assert.Null(host.Clearances.Current);
    }

    [Fact]
    public void ReplacingTelemetryDuringProviderCallbackInvalidatesItsEvidence()
    {
        var host = Cruise();
        var at = Start.AddSeconds(2);
        Sample(host, at.AddSeconds(-1));
        var report = host.EvaluateVertical(at, new Source(frame =>
        {
            Sample(host, at);
            return Evidence(frame);
        }));
        Assert.False(report.TrustedInputs);
        Assert.Null(report.Tod);
        Assert.Null(host.Clearances.Current);
    }
}
