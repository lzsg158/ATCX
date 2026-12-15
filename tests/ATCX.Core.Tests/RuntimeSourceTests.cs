using ATCX.Core.Continuity;
using ATCX.Core.Vertical;
using Xunit;

namespace ATCX.Core.Tests;

public sealed class RuntimeSourceTests
{
    private static readonly DateTimeOffset Now = DateTimeOffset.UnixEpoch.AddDays(100);
    private static readonly FlightSample Sample = new(Now, false, 12000, 100, 220)
        { Simulator = new(8, null, "private aircraft label") };
    private static readonly NativeRoutePosition Position = new(Sample,
        SimulatorNavigation.Decode(Now, 1, 3, 2, 3, "F01")!, new(2, 3));
    private readonly FlightInputs input = new();
    private readonly SimulatorVerticalSource source = new(_ => throw new Exception("No callback"),
        _ => throw new Exception("No traffic read"));

    private sealed class Planner : IVerticalSimulationSource
    {
        public VerticalSimulationEvidence? Observe(VerticalSimulationFrame frame) =>
            throw new Exception("No provider calls from a diagnostic");
    }

    public RuntimeSourceTests()
    {
        input.Publish(FlightSource.Simulator, Sample, Now);
        source.Publish(input.Observe(Now), Sample, 180);
    }

    private RuntimeSourceReport Inspect() =>
        RuntimeSourceReport.Inspect(input, Now, FlightPhase.Climb, 8, Sample, Position, source);

    [Fact]
    public void FreshSamplesAreNotPlanningEvidenceAndExposeNoRawIdentity()
    {
        var view = Inspect();
        Assert.Equal(RuntimeSignal.Current, view.Primary);
        Assert.Equal(RuntimeSignal.Current, view.Gps);
        Assert.Equal(RuntimeSignal.Current, view.Ias);
        Assert.False(view.HasVerticalPlanner);
        Assert.DoesNotContain("private", view.ToString());
        Assert.DoesNotContain("F01", view.ToString());
        var registered = new SimulatorVerticalSource(_ => throw new Exception(), _ => throw new Exception(), new Planner());
        var result = RuntimeSourceReport.Inspect(input, Now, FlightPhase.Climb, 8, Sample, null, registered);
        Assert.True(result.HasVerticalPlanner);
        Assert.Equal(RuntimeSignal.NoFrame, result.Ias);
        Assert.Equal(RuntimeSignal.NoFrame, result.Gps);
    }

    [Theory]
    [InlineData(null, RuntimeSignal.Disconnected)]
    [InlineData(0L, RuntimeSignal.Disconnected)]
    [InlineData(7L, RuntimeSignal.Unbound)]
    [InlineData(9L, RuntimeSignal.Unbound)]
    public void ReconnectOrDisconnectWithdrawsEveryPrimaryDerivedSignal(long? generation, RuntimeSignal state)
    {
        var result = RuntimeSourceReport.Inspect(input, Now, FlightPhase.Cruise, generation, Sample, Position, source);
        Assert.Equal(state, result.Primary);
        Assert.Equal(state, result.Gps);
        Assert.Equal(state, result.Ias);
    }

    [Fact]
    public void FutureAndExpiredViewsDoNotExpireOrRotateTheLiveMailbox()
    {
        foreach (int offset in new[] { -1, 6 })
        {
            var report = RuntimeSourceReport.Inspect(input, Now.AddSeconds(offset), FlightPhase.Cruise, 8, Sample, Position, source);
            Assert.Equal(RuntimeSignal.Stale, report.Primary);
        }
        Assert.Equal(RuntimeSignal.Current, Inspect().Ias);
    }

    [Fact]
    public void SameValuesDoNotBindAnotherObjectOrBackup()
    {
        Assert.Equal(RuntimeSignal.Unbound,
            RuntimeSourceReport.Inspect(input, Now, FlightPhase.Climb, 8, Sample with { }, Position, source).Primary);
        input.Publish(FlightSource.AircraftAdapter, Sample, Now);
        input.Publish(FlightSource.Simulator, null, Now);
        Assert.Equal(RuntimeSignal.Unbound, Inspect().Primary);
        input.Publish(FlightSource.Simulator, Sample, Now);
        Assert.Equal(RuntimeSignal.NoFrame, Inspect().Ias);
    }

    [Fact]
    public void ConflictingTelemetryInvalidatesAllNativeSignals()
    {
        input.Publish(FlightSource.AircraftAdapter, Sample with { OnGround = true }, Now);
        var report = Inspect();
        Assert.Equal(RuntimeSignal.Conflict, report.Primary);
        Assert.Equal(RuntimeSignal.Conflict, report.Gps);
        Assert.Equal(RuntimeSignal.Conflict, report.Ias);
    }

    [Fact]
    public void GpsMustMatchTheNativePacketAndHaveUsableCoordinates()
    {
        var stale = Position.Gps with { ReceivedUtc = Now.AddSeconds(-3) };
        var contradictory = Position.Gps with { Next = new("F01", double.NaN, 22) };
        foreach (var bad in new[] { Position with { Sample = Sample with { } }, Position with { Gps = stale },
            Position with { Gps = contradictory }, Position with { Gps = Position.Gps with { ReceivedUtc = Now.AddTicks(1) } } })
        {
            var report = RuntimeSourceReport.Inspect(input, Now, FlightPhase.Cruise, 8, Sample, bad, source);
            Assert.Equal(RuntimeSignal.Current, report.Primary);
            Assert.NotEqual(RuntimeSignal.Current, report.Gps);
        }
    }

    [Fact]
    public void NoAirborneSpeedRequiredAtTheStand()
    {
        var frame = Sample with { At = Now.AddSeconds(1), OnGround = true, GroundSpeedKnots = 0 };
        input.Publish(FlightSource.Simulator, frame, frame.At);
        var report = RuntimeSourceReport.Inspect(input, frame.At, FlightPhase.AtStand, 8, frame, null, source);
        Assert.Equal(RuntimeSignal.Ground, report.Ias);
    }

    [Theory]
    [InlineData(FlightPhase.AtStand, RuntimeFocus.Clearance)]
    [InlineData(FlightPhase.Pushback, RuntimeFocus.Taxi)]
    [InlineData(FlightPhase.TaxiOut, RuntimeFocus.Taxi)]
    [InlineData(FlightPhase.Takeoff, RuntimeFocus.Runway)]
    [InlineData(FlightPhase.Climb, RuntimeFocus.Vertical)]
    [InlineData(FlightPhase.Cruise, RuntimeFocus.Vertical)]
    [InlineData(FlightPhase.Descent, RuntimeFocus.Vertical)]
    [InlineData(FlightPhase.Approach, RuntimeFocus.Arrival)]
    [InlineData(FlightPhase.Final, RuntimeFocus.Arrival)]
    [InlineData(FlightPhase.Landing, RuntimeFocus.Runway)]
    [InlineData(FlightPhase.TaxiIn, RuntimeFocus.Taxi)]
    [InlineData(FlightPhase.Parked, RuntimeFocus.Parked)]
    [InlineData((FlightPhase)999, RuntimeFocus.Unknown)]
    public void EachPhaseGetsItsOwnSourceFocusWithoutAssumingAFlight(FlightPhase phase, RuntimeFocus expected)
    {
        var view = RuntimeSourceReport.Inspect(new(), Now, phase, null, null, null, null);
        Assert.Equal(expected, view.Focus);
        Assert.Equal(RuntimeSignal.Disconnected, view.Primary);
        Assert.False(view.HasVerticalPlanner);
    }
}
