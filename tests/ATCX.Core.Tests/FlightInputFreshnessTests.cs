using ATCX.Core.Continuity;
using Xunit;

namespace ATCX.Core.Tests;

public sealed class FlightInputFreshnessTests
{
    private static readonly DateTimeOffset Now = DateTimeOffset.UnixEpoch;

    [Fact]
    public void RejectsFutureAndExpiredTelemetryWithoutReplacingUsableSample()
    {
        var inputs = new FlightInputs();
        var usable = new FlightSample(Now, false, 12000, 500, 250);
        inputs.Publish(FlightSource.Simulator, usable, Now);

        inputs.Publish(FlightSource.Simulator,
            new FlightSample(Now.AddSeconds(1), false, 13000, 500, 250), Now);
        inputs.Publish(FlightSource.Simulator,
            new FlightSample(Now.AddSeconds(-6), false, 10000, 500, 250), Now);

        var observation = inputs.Observe(Now);
        Assert.Equal(TrackingMode.Simulator, observation.Mode);
        Assert.Same(usable, observation.Sample);
    }

    [Fact]
    public void ExpiredTelemetryFallsBackToPilotReports()
    {
        var inputs = new FlightInputs();
        inputs.Publish(FlightSource.Simulator,
            new FlightSample(Now, false, 12000, 500, 250), Now);

        var observation = inputs.Observe(Now.AddSeconds(6));

        Assert.Equal(TrackingMode.PilotReports, observation.Mode);
        Assert.Null(observation.Sample);
    }

    [Fact]
    public void ExplicitSourceRemovalImmediatelyFallsBackToPilotReports()
    {
        var inputs = new FlightInputs();
        inputs.Publish(FlightSource.Simulator,
            new FlightSample(Now, true, 0, 0, 0), Now);

        inputs.Publish(FlightSource.Simulator, null, Now.AddSeconds(1));

        var observation = inputs.Observe(Now.AddSeconds(1));
        Assert.Equal(TrackingMode.PilotReports, observation.Mode);
        Assert.Null(observation.Sample);
    }

    [Theory]
    [InlineData(double.NaN, 0, 0)]
    [InlineData(12000, double.PositiveInfinity, 0)]
    [InlineData(12000, 0, double.NaN)]
    [InlineData(12000, 0, -1)]
    [InlineData(12000, 0, 1501)]
    public void RejectsNonFiniteOrOutOfRangeTelemetry(double altitude, double verticalSpeed, double groundSpeed)
    {
        var inputs = new FlightInputs();
        inputs.Publish(FlightSource.Simulator,
            new FlightSample(Now, false, altitude, verticalSpeed, groundSpeed), Now);

        var observation = inputs.Observe(Now);
        Assert.Equal(TrackingMode.PilotReports, observation.Mode);
        Assert.Null(observation.Sample);
    }

    [Fact]
    public void StaleSampleCannotBeReusedAfterClockAdvances()
    {
        var inputs = new FlightInputs();
        inputs.Publish(FlightSource.Simulator,
            new FlightSample(Now, false, 12000, 500, 250), Now);

        Assert.Equal(TrackingMode.Simulator, inputs.Observe(Now.AddSeconds(5)).Mode);
        Assert.Equal(TrackingMode.PilotReports, inputs.Observe(Now.AddSeconds(5.001)).Mode);
    }
}
