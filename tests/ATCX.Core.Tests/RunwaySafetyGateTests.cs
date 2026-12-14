using ATCX.Core.Continuity;
using ATCX.Core.Control;
using ATCX.Core.Domain;
using ATCX.Core.Engine;
using Xunit;

namespace ATCX.Core.Tests;

public sealed class RunwaySafetyGateTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 14, 11, 0, 0, TimeSpan.Zero);
    private const Language En = Language.InternationalEnglish;

    private static RunwayEvidence Snapshot(int second = 0, string airport = "ZBAD", string runway = "17L") =>
        new(new(airport, runway, true, false, true, true, true, AuthorityMode.AuthorizedSimulation),
            Now.AddSeconds(second), Now.AddSeconds(second), false);

    private static ClearanceSession Session(FlightPhase phase = FlightPhase.TaxiOut, bool atPoint = true,
        double speed = 0, ControllerPosition seat = ControllerPosition.Tower, bool transfer = false, int second = 0)
    {
        var now = Now.AddSeconds(second);
        var flight = new FlightContinuityEngine(new("ZBAD", "ZSJN", "CCA1234", "A320"));
        for (var step = FlightPhase.Pushback; step <= phase; ++step)
            Assert.Equal(step, flight.Report(step, now, En).Phase);
        if (phase == FlightPhase.TaxiOut && atPoint)
            new FlightDialogue(flight).Receive("at holding point", En, now);
        var ground = phase != FlightPhase.Final;
        flight.Inputs.Publish(FlightSource.Simulator, new(now, ground, ground ? 60 : 900, 0, speed), now);
        return new(flight, () => seat, () => transfer, () => 1);
    }

    [Theory]
    [InlineData(FlightPhase.TaxiOut, ClearanceKind.Cross, "ZBAD")]
    [InlineData(FlightPhase.TaxiIn, ClearanceKind.Cross, "ZSJN")]
    [InlineData(FlightPhase.TaxiOut, ClearanceKind.Takeoff, "ZBAD")]
    [InlineData(FlightPhase.Final, ClearanceKind.Land, "ZSJN")]
    public void TowerReadbackReservesButCannotCompleteRunwayMovement(FlightPhase phase, ClearanceKind kind, string airport)
    {
        var gate = new RunwaySafetyGate();
        var session = Session(phase);
        var clear = Snapshot(airport: airport);
        var instruction = new ClearanceInstruction(kind, Runway: "17L");
        Assert.False(session.TryIssue(1, instruction, clear.Context, Now));
        Assert.False(session.TryIssueRunway(1, kind, "17L", gate, Now));
        Assert.True(gate.Publish(clear, Now));
        Assert.True(session.TryIssueRunway(1, kind, "17L", gate, Now));
        Assert.False(session.Current!.IsOperationalClearance);
        Assert.Equal(RunwayStatus.Reserved, gate.Inspect(airport, "17L", Now));
        Assert.False(session.TryReadback(1, "CCA1234", instruction with { Runway = "17R" }, clear.Context, Now));
        Assert.True(session.TryReadback(1, "CCA1234", instruction, clear.Context, Now));
        Assert.False(session.TryComplete(1, clear.Context, Now));
        Assert.Equal(ClearanceStatus.Active, session.Current.Status);
        Assert.Equal(RunwayStatus.Reserved, gate.Inspect(airport, "17L", Now));
        Assert.True(session.TryCancel(1, Now));
        Assert.False(session.TryComplete(1, clear.Context, Now));
        Assert.Equal(RunwayStatus.Unknown, gate.Inspect(airport, "17L", Now));
        Assert.False(gate.Publish(clear, Now)); // cancellation does not mean vacated
        Assert.True(gate.Publish(Snapshot(1, airport), Now.AddSeconds(1)));
    }

    [Fact]
    public void UntrustedMissingStaleOccupiedOrConflictingInputsNeverOpenTheGate()
    {
        var good = Snapshot();
        var c = good.Context;
        RunwayEvidence?[] invalid =
        [
            null, good with { Context = c with { Authority = AuthorityMode.OnlineReadOnly } },
            good with { Context = c with { Authority = AuthorityMode.SimulationOnly } },
            good with { Context = c with { RunwayStatusVerified = false } },
            good with { Context = c with { RunwayOccupied = true } },
            good with { Context = c with { RunwayOccupied = null } },
            good with { Context = c with { TrafficPictureFresh = false } },
            good with { Context = c with { WeatherCurrent = false } },
            good with { ConflictingTraffic = null }, good with { ConflictingTraffic = true },
            good with { ObservedAt = Now.AddSeconds(-6) }, good with { TrafficAt = Now.AddSeconds(-7) },
            good with { ObservedAt = Now.AddTicks(1) }, good with { TrafficAt = Now.AddTicks(1) },
            Snapshot(airport: "ZSJN"), Snapshot(runway: "35R")
        ];
        foreach (var sample in invalid)
        {
            var gate = new RunwaySafetyGate();
            gate.Publish(sample, Now);
            Assert.False(RunwaySafetyGate.IsClear("ZBAD", "17L", sample, Now));
            Assert.False(Session().TryIssueRunway(1, ClearanceKind.Takeoff, "17L", gate, Now));
        }
    }

    [Fact]
    public void TowerMustHaveOwnershipCorrectPhaseAndHoldingPointOrVerifiedCrossingRoute()
    {
        var gate = new RunwaySafetyGate();
        var sample = Snapshot();
        gate.Publish(sample with { Context = sample.Context with { TaxiRouteVerified = false } }, Now);
        Assert.False(Session().TryIssueRunway(1, ClearanceKind.Cross, "17L", gate, Now));
        Assert.False(Session().TryIssueRunway(1, ClearanceKind.Taxi, "17L", gate, Now));
        Assert.False(Session().TryIssueRunway(1, ClearanceKind.Land, "17L", gate, Now));
        Assert.False(Session(atPoint: false).TryIssueRunway(1, ClearanceKind.Takeoff, "17L", gate, Now));
        Assert.False(Session(speed: 15).TryIssueRunway(1, ClearanceKind.Takeoff, "17L", gate, Now));
        Assert.False(Session(seat: ControllerPosition.Ground).TryIssueRunway(1, ClearanceKind.Takeoff, "17L", gate, Now));
        Assert.False(Session(transfer: true).TryIssueRunway(1, ClearanceKind.Takeoff, "17L", gate, Now));
        Assert.True(Session().TryIssueRunway(1, ClearanceKind.Takeoff, "17L", gate, Now));
    }

    [Theory]
    [InlineData("17L", "35R")]
    [InlineData("18C", "36C")]
    [InlineData("19", "01")]
    public void ReciprocalEndCannotAcquireASecondReservation(string runway, string opposite)
    {
        var gate = new RunwaySafetyGate();
        var first = Session();
        var other = Session(); // intentionally identical callsign and per-session id
        Assert.True(RunwaySafetyGate.SameStrip("ZBAD", runway, "ZBAD", opposite));
        Assert.False(RunwaySafetyGate.SameStrip("ZBAD", runway, "ZSJN", opposite));
        gate.Publish(Snapshot(runway: runway), Now);
        Assert.True(first.TryIssueRunway(1, ClearanceKind.Cross, runway, gate, Now));
        var later = Now.AddSeconds(1);
        gate.Publish(Snapshot(1, runway: opposite), later);
        Assert.False(other.TryIssueRunway(1, ClearanceKind.Takeoff, opposite, gate, later));
        first.Refresh(later);
        Assert.Equal(ClearanceStatus.Interrupted, first.Current!.Status);
        Assert.False(other.TryIssueRunway(1, ClearanceKind.Takeoff, opposite, gate, later));
        gate.Publish(Snapshot(2, runway: opposite), Now.AddSeconds(2));
        Assert.True(other.TryIssueRunway(1, ClearanceKind.Takeoff, opposite, gate, Now.AddSeconds(2)));
    }

    [Fact]
    public void RaceForOneStripHasOneWinnerWithoutBlockingParallelStrip()
    {
        var gate = new RunwaySafetyGate();
        gate.Publish(Snapshot(), Now);
        gate.Publish(Snapshot(runway: "17R"), Now);
        var sessions = new[] { Session(), Session() };
        var results = new bool[2];
        Parallel.For(0, 2, i => results[i] = sessions[i].TryIssueRunway(1, ClearanceKind.Cross, "17L", gate, Now));
        Assert.Single(results, x => x);
        Assert.True(Session().TryIssueRunway(1, ClearanceKind.Takeoff, "17R", gate, Now));
    }

    [Fact]
    public void OccupancyBetweenIssueAndReadbackCannotBeHiddenBySubsequentClear()
    {
        var gate = new RunwaySafetyGate();
        var session = Session(FlightPhase.Final);
        var clear = Snapshot(airport: "ZSJN");
        gate.Publish(clear, Now);
        Assert.True(session.TryIssueRunway(1, ClearanceKind.Land, "17L", gate, Now));
        var occupied = Snapshot(1, "ZSJN") with { Context = clear.Context with { RunwayOccupied = true } };
        gate.Publish(occupied, Now.AddSeconds(1));
        Assert.Equal(RunwayStatus.Occupied, gate.Inspect("ZSJN", "17L", Now.AddSeconds(1)));
        gate.Publish(Snapshot(2, "ZSJN"), Now.AddSeconds(2));
        Assert.False(session.TryReadback(1, "CCA1234", session.Current!.Instruction, clear.Context, Now.AddSeconds(2)));
        Assert.Equal(ClearanceStatus.Interrupted, session.Current.Status);
    }

    [Fact]
    public void LossOfTrafficAfterReadbackPreventsExecutionAndForcesNewEvidence()
    {
        var gate = new RunwaySafetyGate();
        var session = Session();
        var clear = Snapshot();
        gate.Publish(clear, Now);
        Assert.True(session.TryIssueRunway(1, ClearanceKind.Takeoff, "17L", gate, Now));
        Assert.True(session.TryReadback(1, "CCA1234", session.Current!.Instruction, clear.Context, Now));
        gate.Withdraw("ZBAD", "17L", Now.AddSeconds(1));
        Assert.False(session.TryComplete(1, clear.Context, Now.AddSeconds(1)));
        session.Refresh(Now.AddSeconds(1));
        Assert.Equal(ClearanceStatus.Interrupted, session.Current.Status);
        Assert.False(gate.Publish(clear, Now.AddSeconds(2)));
        Assert.False(gate.Publish(Snapshot(2) with { TrafficAt = Now }, Now.AddSeconds(2)));
        Assert.True(gate.Publish(Snapshot(2), Now.AddSeconds(2)));
        Assert.True(session.TryIssueRunway(2, ClearanceKind.Takeoff, "17L", gate, Now.AddSeconds(2)));
    }

    [Fact]
    public void DuplicateOlderAndContradictorySamplesCannotRenewOrUnblock()
    {
        var gate = new RunwaySafetyGate();
        var stamp = Now.AddSeconds(1);
        var blocked = Snapshot(1) with { ConflictingTraffic = true };
        Assert.True(gate.Publish(blocked, stamp));
        Assert.False(gate.Publish(Snapshot(), stamp));
        Assert.False(gate.Publish(blocked, stamp));
        Assert.Equal(RunwayStatus.TrafficConflict, gate.Inspect("ZBAD", "17L", stamp));
        Assert.False(gate.Publish(Snapshot(1), stamp)); // same timestamps, opposite claim
        Assert.False(gate.Publish(Snapshot(1), stamp));
        Assert.Equal(RunwayStatus.Unknown, gate.Inspect("ZBAD", "17L", stamp));
        Assert.True(gate.Publish(Snapshot(2), Now.AddSeconds(2)));
        Assert.Equal(RunwayStatus.Stale, gate.Inspect("ZBAD", "17L", Now.AddSeconds(8)));
    }

    [Theory]
    [InlineData(FlightPhase.TaxiOut, ClearanceKind.Cross, "ZBAD")]
    [InlineData(FlightPhase.Final, ClearanceKind.Land, "ZSJN")]
    public void PhaseEnteredInTheFutureCannotSupportAnEarlierReservation(
        FlightPhase phase, ClearanceKind kind, string airport)
    {
        var flight = new FlightContinuityEngine(new("ZBAD", "ZSJN", "CCA1234", "A320"));
        for (var step = FlightPhase.Pushback; step <= phase; ++step)
            flight.Report(step, Now.AddSeconds(1), En);
        flight.Inputs.Publish(FlightSource.Simulator, new(Now, phase == FlightPhase.TaxiOut, 300, 0, 0), Now);
        var session = new ClearanceSession(flight, () => ControllerPosition.Tower, () => false, () => 1);
        var gate = new RunwaySafetyGate();
        gate.Publish(Snapshot(airport: airport), Now);
        Assert.False(session.TryIssueRunway(1, kind, "17L", gate, Now));
        Assert.Equal(RunwayStatus.Clear, gate.Inspect(airport, "17L", Now));
        Assert.True(session.TryIssueRunway(1, kind, "17L", gate, Now.AddSeconds(1)));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void CancellationOrExpiryReleasesOnlyItsOwnHoldAndNeverReplaysOldVacancy(bool expire)
    {
        var gate = new RunwaySafetyGate();
        gate.Publish(Snapshot(), Now);
        var first = Session();
        Assert.True(first.TryIssueRunway(1, ClearanceKind.Cross, "17L", gate, Now));
        var end = expire ? 45 : 1;
        if (expire)
        {
            first.Refresh(Now.AddSeconds(end));
            Assert.Equal(ClearanceStatus.Expired, first.Current!.Status);
        }
        else Assert.True(first.TryCancel(1, Now.AddSeconds(end)));
        var next = Now.AddSeconds(end + 1);
        Assert.False(gate.Publish(Snapshot(end), next));
        Assert.True(gate.Publish(Snapshot(end + 1), next));
        Assert.True(Session(second: end + 1).TryIssueRunway(1, ClearanceKind.Takeoff, "17L", gate, next));
        Assert.False(first.TryCancel(1, next));
        Assert.Equal(RunwayStatus.Reserved, gate.Inspect("ZBAD", "17L", next));
    }

    [Fact]
    public void LosingTaxiRouteVerificationInterruptsOutstandingCrossing()
    {
        var gate = new RunwaySafetyGate();
        var session = Session();
        gate.Publish(Snapshot(), Now);
        Assert.True(session.TryIssueRunway(1, ClearanceKind.Cross, "17L", gate, Now));
        var changed = Snapshot(1) with { Context = Snapshot().Context with { TaxiRouteVerified = false } };
        gate.Publish(changed, Now.AddSeconds(1));
        gate.Publish(Snapshot(2), Now.AddSeconds(2));
        session.Refresh(Now.AddSeconds(2));
        Assert.Equal(ClearanceStatus.Interrupted, session.Current!.Status);
    }

    [Theory]
    [InlineData("00")]
    [InlineData("37")]
    [InlineData("7")]
    [InlineData("17X")]
    [InlineData("０７")]
    [InlineData("17L ")]
    public void InvalidDesignatorIsNotAnIndependentResource(string runway)
    {
        var gate = new RunwaySafetyGate();
        var sample = Snapshot(runway: runway);
        Assert.False(gate.Publish(sample, Now));
        Assert.False(RunwaySafetyGate.IsClear("ZBAD", runway, sample, Now));
    }
}
