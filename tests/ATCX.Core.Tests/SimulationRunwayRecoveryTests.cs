using ATCX.Core.Continuity;
using ATCX.Core.Control;
using ATCX.Core.Domain;
using ATCX.Core.Engine;
using Xunit;

namespace ATCX.Core.Tests;

public sealed class SimulationRunwayRecoveryTests
{
    private const Language En = Language.InternationalEnglish;
    private static DateTimeOffset At(int second) => DateTimeOffset.UnixEpoch.AddSeconds(second);
    private readonly FlightIdentity flight = new("ZBAD", "ZSJN", "CCA1234", "A320");
    private readonly RunwaySafetyGate gate = new();

    private sealed class Controller : ISimulationController
    {
        public Func<SimulationFrame, SimulationInput?>? Next;
        public SimulationInput? Poll(SimulationFrame frame) => Next?.Invoke(frame);
        public bool VerifyReference(FlightIdentity flight, NavigationEvidence navigation,
            ClearanceInstruction instruction) => false;
    }

    private sealed class Witness : ISimulationRunwayProvider
    {
        private readonly RunwayActor actor = new(Guid.NewGuid(), Guid.NewGuid());
        public bool Offline;
        public DateTimeOffset? Observed;
        public int Identifications;
        public RunwayActor? Identify(FlightIdentity flight)
        {
            Identifications++;
            if (Offline) throw new InvalidOperationException();
            return actor;
        }
        public RunwayExitEvidence? ObserveExit(RunwayRecoveryRequest request) =>
            Observed is { } at ? new(request, Guid.NewGuid(), at) : null;
    }

    // A real frame-bound crossing without permission still creates a physical hold.
    private FlightCheckpoint StopDuringCrossing(Witness? witness)
    {
        var engine = new FlightContinuityEngine(flight);
        engine.Report(FlightPhase.Pushback, At(0), En);
        engine.Report(FlightPhase.TaxiOut, At(0), En);
        var source = new Controller();
        var driver = new SimulationControllerDriver(engine, source, gate);
        if (witness != null) Assert.True(driver.BindRunwayRecovery(witness, At(0)));
        engine.Inputs.Publish(FlightSource.Simulator, new(At(1), true, 0, 0, 10), At(1));
        source.Next = f => new SimulationInput.Movement(f, new(flight, 1, f.Observation,
            FlightMilestoneKind.CrossingStarted, "ZBAD", "17L"));
        driver.Tick(At(1), En);
        Assert.False(driver.Automation.Clearances.RunwayRecoveryPending);
        driver.Close(At(2));
        driver.Close(At(2));
        Assert.True(driver.Automation.Clearances.RunwayRecoveryPending);
        Assert.Null(driver.Tick(At(3), En));
        Assert.Equal(RunwayStatus.Occupied, gate.Inspect("ZBAD", "17L", At(3)));
        return engine.Capture(At(2));
    }

    [Fact]
    public void ResumeReidentifiesAndPollsIndependentWitnessNotControllerVacancy()
    {
        var witness = new Witness();
        var checkpoint = StopDuringCrossing(witness);
        var resumed = new FlightContinuityEngine(flight);
        Assert.True(resumed.TryResume(checkpoint, At(3), confirmed: true));
        var controller = new Controller();
        var driver = new SimulationControllerDriver(resumed, controller, gate, resumedAt: At(3));
        Assert.True(driver.BindRunwayRecovery(witness, At(3)));
        Assert.Equal(2, witness.Identifications);
        var clear = new OperationalContext("ZBAD", "17L", true, false, true, true, true,
            AuthorityMode.AuthorizedSimulation);
        controller.Next = f => new SimulationInput.Publish(f, new(clear, At(4), At(4), false));
        Assert.Contains("remains locked", driver.Tick(At(4), En)!.Message);
        Assert.Equal(RunwayStatus.Occupied, gate.Inspect("ZBAD", "35R", At(4)));
        controller.Next = null;
        witness.Observed = At(5);
        Assert.Contains("fresh runway assessment", driver.Tick(At(5), En)!.Message);
        Assert.False(driver.Automation.Clearances.RunwayRecoveryPending);
        Assert.Equal(RunwayStatus.Unknown, gate.Inspect("ZBAD", "17L", At(5)));
        Assert.Null(driver.Automation.Clearances.Current);
    }

    [Fact]
    public void NewWindowWithoutCheckpointReportsUnboundHoldEvenWhenIdentificationFails()
    {
        StopDuringCrossing(null);
        var other = new SimulationControllerDriver(new(flight with { Callsign = "CCA5678" }), runway: gate);
        Assert.False(other.BindRunwayRecovery(new Witness { Offline = true }, At(3)));
        var message = other.Tick(At(4), Language.ChineseMandarin)!.Message;
        Assert.Contains("未接入模拟管制器", message);
        Assert.Contains("遗留跑道占用", message);
        Assert.Contains("remains locked", other.Tick(At(5), En)!.Message);
        Assert.Equal(RunwayStatus.Occupied, gate.Inspect("ZBAD", "17L", At(5)));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void FinalCloseRetiresAnUnusedLeaseEvenIfLinkChangeIsOutOfOrderOrParked(bool parked)
    {
        var engine = new FlightContinuityEngine(flight);
        engine.Report(FlightPhase.Pushback, At(0), En);
        engine.Report(FlightPhase.TaxiOut, At(0), En);
        new FlightDialogue(engine).Receive("at holding point", En, At(0));
        engine.Inputs.Publish(FlightSource.Simulator, new(At(1), true, 0, 0, 0), At(1));
        var driver = new SimulationControllerDriver(engine, runway: gate, resumedAt: At(1));
        var control = driver.Automation.Clearances;
        var clear = new OperationalContext("ZBAD", "17L", true, false, true, true, true,
            AuthorityMode.AuthorizedSimulation);
        Assert.True(gate.Publish(new(clear, At(1), At(1), false), At(1)));
        Assert.True(control.TryIssueRunway(1, ClearanceKind.Cross, "17L", gate, At(1)));
        Assert.Equal(RunwayStatus.Reserved, gate.Inspect("ZBAD", "17L", At(1)));
        if (parked)
        {
            // A terminal report reached the engine before the next driver heartbeat.
            engine.Inputs.Publish(FlightSource.Simulator, null, At(2));
            for (var phase = FlightPhase.Takeoff; phase <= FlightPhase.Parked; phase++)
                engine.Report(phase, At(2), En);
            Assert.Equal(FlightPhase.Parked, engine.Phase);
        }
        driver.Close(parked ? At(3) : At(0));
        Assert.False(control.Connected);
        Assert.Equal(ClearanceStatus.Interrupted, control.Current!.Status);
        Assert.False(control.RunwayRecoveryPending);
        Assert.Equal(RunwayStatus.Unknown, gate.Inspect("ZBAD", "17L", At(3)));
        Assert.True(gate.Publish(new(clear, At(4), At(4), false), At(4)));
        Assert.Equal(RunwayStatus.Clear, gate.Inspect("ZBAD", "17L", At(4)));
    }
}
