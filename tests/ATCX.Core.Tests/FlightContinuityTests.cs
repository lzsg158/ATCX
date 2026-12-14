using ATCX.Core.Continuity;
using ATCX.Core.Domain;
using Xunit;

namespace ATCX.Core.Tests;

public class FlightContinuityTests
{
    private static readonly DateTimeOffset Now = DateTimeOffset.UnixEpoch;
    private static readonly FlightIdentity Flight = new("ZBAD", "ZSJN", "CCA1234", "A320");
    private const Language En = Language.InternationalEnglish;
    private static FlightSample Sample(int seconds) => new(Now.AddSeconds(seconds), false, 8000, 700, 190);

    [Theory]
    [InlineData("2001","2001",NavigationMode.MatchingLabels)]
    [InlineData("2610","2610",NavigationMode.MatchingLabels)]
    [InlineData("2613","2613",NavigationMode.MatchingLabels)]
    [InlineData("2614","2614",NavigationMode.Partial)]
    [InlineData("2001","2610",NavigationMode.Mismatch)]
    [InlineData("2610","2001",NavigationMode.Mismatch)]
    [InlineData("9999","9999",NavigationMode.Partial)]
    [InlineData(null,"2610",NavigationMode.Partial)]
    [InlineData(null,null,NavigationMode.Unavailable)]
    public void CycleLabelsNeverProveCurrency(string? plan, string? model, NavigationMode mode)
    {
        var nav = new NavigationEvidence("ZBAD", "ZSJN", plan, model);
        Assert.Equal(mode, nav.Compare(Flight));
        Assert.Equal(NavigationMode.Mismatch, (nav with { MissingFix = true }).Compare(Flight));
        Assert.Equal(NavigationMode.Mismatch, (nav with { Destination = "XXXX" }).Compare(Flight));
    }

    [Fact]
    public void OptionalPlanReaderHandlesMalformedAndPartialInput()
    {
        Assert.Equal(new NavigationEvidence(), NavigationEvidence.FromPlanJson("{"));
        Assert.Equal(new NavigationEvidence(), NavigationEvidence.FromPlanJson("[]"));
        var plan = NavigationEvidence.FromPlanJson("""
            {"origin":{"icao_code":"zbad"},"destination":{"icao_code":"ZSJN"},"general":{"airac":2001}}
            """);
        Assert.Equal(NavigationMode.MatchingLabels, (plan with { AircraftCycle = "2001" }).Compare(Flight));
    }

    [Fact]
    public void RejectsFutureOldOutOfOrderAndInvalidSamplesThenRestores()
    {
        var inputs = new FlightInputs();
        foreach (var sample in new[] { Sample(-6), Sample(1), Sample(0) with { VerticalSpeedFpm = double.NaN },
            Sample(0) with { AltitudeFeet = double.PositiveInfinity }, Sample(0) with { GroundSpeedKnots = -1 } })
            inputs.Publish(FlightSource.Simulator, sample, Now);
        Assert.Null(inputs.Observe(Now).Sample);
        inputs.Publish(FlightSource.Simulator, Sample(0), Now);
        inputs.Publish(FlightSource.Simulator, Sample(-1), Now);
        Assert.Equal(Sample(0), inputs.Observe(Now).Sample);
        Assert.Null(inputs.Observe(Now.AddSeconds(6)).Sample);
        inputs.Publish(FlightSource.Simulator, Sample(7), Now.AddSeconds(7));
        Assert.Equal(Sample(7), inputs.Observe(Now.AddSeconds(7)).Sample);
    }


    [Fact]
    public async Task ConcurrentTelemetrySourcesCanPublishAndBeObservedSafely()
    {
        var inputs = new FlightInputs();
        var start = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var publishers = Enum.GetValues<FlightSource>().Select(source => Task.Run(async () =>
        {
            await start.Task;
            for (var i = 1; i <= 2000; i++)
            {
                var at = Now.AddMilliseconds(i);
                inputs.Publish(source, Sample((int)(i / 1000)) with { At = at }, at);
                _ = inputs.Observe(at);
            }
        })).ToArray();

        start.SetResult();
        await Task.WhenAll(publishers);

        var observation = inputs.Observe(Now.AddSeconds(3));
        Assert.NotNull(observation.Sample);
        Assert.Contains(observation.Mode, new[] { TrackingMode.Simulator, TrackingMode.AircraftAdapter, TrackingMode.Conflicting });
    }

    [Fact]
    public void ConflictsSuspendAutomationAndFailureIsIsolated()
    {
        var engine = new FlightContinuityEngine(Flight);
        engine.Inputs.Publish(FlightSource.Simulator, Sample(0), Now);
        engine.Inputs.Publish(FlightSource.AircraftAdapter, Sample(0) with { OnGround = true }, Now);
        Assert.Equal(TrackingMode.Conflicting, engine.Tick(Now, En)!.Tracking);
        engine.Inputs.Publish(FlightSource.Simulator, null, Now);
        Assert.Equal(TrackingMode.AircraftAdapter, engine.Tick(Now, En)!.Tracking);
        engine.Inputs.Publish(FlightSource.AircraftAdapter, null, Now);
        Assert.Equal(TrackingMode.PilotReports, engine.Tick(Now, En)!.Tracking);
        Assert.Null(engine.Tick(Now.AddSeconds(59), En));
        Assert.Contains("pilot reports", engine.Tick(Now.AddSeconds(60), En)!.Message);
    }

    [Fact]
    public void ThreeDistinctSamplesRequiredAndOneDropoutDoesNotResetFlight()
    {
        var engine = new FlightContinuityEngine(Flight);
        foreach (var phase in new[] { FlightPhase.Pushback, FlightPhase.TaxiOut, FlightPhase.Takeoff })
            engine.Report(phase, Now, En);
        for (var t = 1; t <= 3; t++)
        {
            engine.Inputs.Publish(FlightSource.Simulator, Sample(t), Now.AddSeconds(t));
            for (var i = 0; i < 5; i++) engine.Tick(Now.AddSeconds(t), En);
            Assert.Equal(t < 3 ? FlightPhase.Takeoff : FlightPhase.Climb, engine.Phase);
        }
        Assert.Equal(FlightPhase.Climb, engine.Tick(Now.AddSeconds(10), En)!.Phase);
    }

    [Fact]
    public void RejectsSkippedOrContradictoryReportsAndAllowsGoAround()
    {
        var engine = new FlightContinuityEngine(Flight);
        Assert.Equal(FlightPhase.AtStand, engine.Report(FlightPhase.Landing, Now, En).Phase);
        engine.Inputs.Publish(FlightSource.Simulator, Sample(0), Now);
        Assert.Equal(FlightPhase.AtStand, engine.Report(FlightPhase.Pushback, Now, En).Phase);
        foreach (var phase in new[] { FlightPhase.Pushback, FlightPhase.Pushback, FlightPhase.TaxiOut,
            FlightPhase.Takeoff, FlightPhase.TaxiOut, FlightPhase.Takeoff, FlightPhase.Climb,
            FlightPhase.Descent, FlightPhase.Approach, FlightPhase.Climb })
        {
            var call = engine.Report(phase, Now.AddSeconds(8), Language.ChineseMandarin);
            Assert.Equal(phase, call.Phase);
            Assert.Contains("国航幺两三四", call.Message);
            Assert.False(call.IsOperationalClearance);
        }
    }

    [Fact]
    public void SwitchingSourcesCannotPoolPartialClimbEvidence()
    {
        var engine = new FlightContinuityEngine(Flight);
        foreach (var phase in new[] { FlightPhase.Pushback, FlightPhase.TaxiOut, FlightPhase.Takeoff })
            engine.Report(phase, Now, En);
        for (var i = 1; i <= 5; i++)
        {
            var at = Now.AddSeconds(i);
            if (i == 3) engine.Inputs.Publish(FlightSource.Simulator, null, at);
            var source = i < 3 ? FlightSource.Simulator : FlightSource.AircraftAdapter;
            engine.Inputs.Publish(source, Sample(i), at);
            engine.Contact(at, En);
            engine.Tick(at, En);
            Assert.Equal(i == 5 ? FlightPhase.Climb : FlightPhase.Takeoff, engine.Phase);
        }
    }

    [Fact]
    public void SourceFailoverUsesReplacementSourceTimelineWithoutPoolingEvidence()
    {
        var engine = new FlightContinuityEngine(Flight);
        foreach (var phase in new[] { FlightPhase.Pushback, FlightPhase.TaxiOut, FlightPhase.Takeoff })
            engine.Report(phase, Now, En);

        // The simulator's last frame is newer than the first backup frame.
        engine.Inputs.Publish(FlightSource.Simulator, Sample(2), Now.AddSeconds(2));
        Assert.Equal(FlightPhase.Takeoff, engine.Tick(Now.AddSeconds(2), En)!.Phase);
        engine.Inputs.Publish(FlightSource.Simulator, null, Now.AddSeconds(3));

        for (var second = 1; second <= 3; second++)
        {
            var at = Now.AddSeconds(second + 2);
            engine.Inputs.Publish(FlightSource.AircraftAdapter, Sample(second), at);
            engine.Tick(at, En);
            Assert.Equal(second < 3 ? FlightPhase.Takeoff : FlightPhase.Climb, engine.Phase);
        }
    }

    [Fact]
    public void OutOfOrderReportsAndTicksCannotMoveFlightStateOrClockBackwards()
    {
        var engine = new FlightContinuityEngine(Flight);
        var firstAt = Now.AddSeconds(10);
        Assert.Equal(FlightPhase.Pushback, engine.Report(FlightPhase.Pushback, firstAt, En).Phase);

        var staleReport = engine.Report(FlightPhase.TaxiOut, firstAt.AddSeconds(-1), En);
        Assert.Equal(FlightPhase.Pushback, engine.Phase);
        Assert.Equal(FlightPhase.Pushback, staleReport.Phase);
        Assert.Contains("older", staleReport.Message);

        Assert.Null(engine.Tick(firstAt.AddSeconds(-1), En));
        Assert.Equal(FlightPhase.Pushback, engine.Phase);

        Assert.Equal(FlightPhase.TaxiOut,
            engine.Report(FlightPhase.TaxiOut, firstAt.AddSeconds(1), En).Phase);
    }

}
