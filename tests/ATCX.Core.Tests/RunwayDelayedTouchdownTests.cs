using ATCX.Core.Continuity;
using ATCX.Core.Control;
using ATCX.Core.Domain;
using ATCX.Core.Engine;
using Xunit;

namespace ATCX.Core.Tests;

public sealed class RunwayDelayedTouchdownTests
{
    private static readonly DateTimeOffset Start = new(2026, 12, 14, 14, 0, 0, TimeSpan.Zero);
    private static readonly FlightIdentity Flight = new("ZBAD", "ZSJN", "CCA1234", "A320");
    private const Language En = Language.InternationalEnglish;

    [Fact]
    public void DelayedWrongStripCannotReviveAuthorityOrReleaseAnIndependentConservativeHold()
    {
        var gate = new RunwaySafetyGate();
        var engine = new FlightContinuityEngine(Flight);
        for (var i = (int)FlightPhase.Pushback; i <= (int)FlightPhase.Final; i++)
            engine.Report((FlightPhase)i, Start, En);
        engine.Inputs.Publish(FlightSource.Simulator, new(Start, false, 200, -400, 110), Start);
        var flight = new FlightAutomation(engine, runway: gate, resumedAt: Start);
        var assigned = new OperationalContext("ZSJN", "17L", true, false, true, true, true,
            AuthorityMode.AuthorizedSimulation);
        Assert.True(gate.Publish(new(assigned, Start, Start, false), Start));
        Assert.True(gate.Publish(new(assigned with { ActiveRunway = "17R" }, Start, Start, false), Start));
        Assert.True(flight.Clearances.TryIssueRunway(1, ClearanceKind.Land, "17L", gate, Start));
        Assert.True(flight.Clearances.TryReadback(1, Flight.Callsign, flight.Clearances.Current!.Instruction,
            assigned, Start));

        FlightContact? Frame(int offset, FlightMilestoneKind? kind = null, string? runway = null)
        {
            var now = Start.AddSeconds(offset);
            engine.Inputs.Publish(FlightSource.Simulator, new(now, true, 30, -20, 70), now);
            return kind is null ? flight.Tick(now, En) :
                flight.Observe(new(Flight, offset, engine.Inputs.Observe(now), kind.Value, "ZSJN", runway),
                    now, En);
        }

        var anonymous = Frame(1);
        Assert.NotNull(anonymous);
        Assert.Equal(ClearanceStatus.Interrupted, flight.Clearances.Current.Status);
        Assert.Equal(RunwayStatus.Occupied, gate.Inspect("ZSJN", "17L", Start.AddSeconds(1)));

        Assert.NotNull(Frame(2, FlightMilestoneKind.Touchdown, "17R"));
        Assert.Equal(ClearanceStatus.Interrupted, flight.Clearances.Current.Status);
        Assert.Equal(RunwayStatus.Occupied, gate.Inspect("ZSJN", "17R", Start.AddSeconds(2)));

        Frame(3);
        Frame(4);
        Frame(5);
        Assert.Equal(FlightPhase.Landing, engine.Phase);
        Assert.NotNull(Frame(6, FlightMilestoneKind.RunwayVacated, "17R"));
        Assert.Equal(RunwayStatus.Unknown, gate.Inspect("ZSJN", "17R", Start.AddSeconds(6)));
        Assert.Equal(RunwayStatus.Occupied, gate.Inspect("ZSJN", "17L", Start.AddSeconds(6)));
        Assert.NotNull(Frame(7, FlightMilestoneKind.RunwayVacated, "17L"));
        Assert.Equal(RunwayStatus.Unknown, gate.Inspect("ZSJN", "17L", Start.AddSeconds(7)));
        Assert.Equal(ClearanceStatus.Interrupted, flight.Clearances.Current.Status);
    }

    [Fact]
    public void RetiringAfterAnUnprocessedGroundFramePreservesUnverifiedAssignment()
    {
        var gate = new RunwaySafetyGate();
        var engine = new FlightContinuityEngine(Flight);
        for (var i = (int)FlightPhase.Pushback; i <= (int)FlightPhase.Final; i++)
            engine.Report((FlightPhase)i, Start, En);
        engine.Inputs.Publish(FlightSource.Simulator, new(Start, false, 200, -400, 110), Start);
        var flight = new FlightAutomation(engine, runway: gate, resumedAt: Start);
        var assigned = new OperationalContext("ZSJN", "17L", true, false, true, true, true,
            AuthorityMode.AuthorizedSimulation);
        Assert.True(gate.Publish(new(assigned, Start, Start, false), Start));
        Assert.True(flight.Clearances.TryIssueRunway(1, ClearanceKind.Land, "17L", gate, Start));
        Assert.True(flight.Clearances.TryReadback(1, Flight.Callsign, flight.Clearances.Current!.Instruction,
            assigned, Start));

        var at = Start.AddSeconds(1);
        engine.Inputs.Publish(FlightSource.Simulator, new(at, true, 30, -20, 70), at);
        flight.Clearances.RetireRunwaySession(at);

        Assert.Equal(ClearanceStatus.Interrupted, flight.Clearances.Current.Status);
        Assert.True(flight.Clearances.RunwayRecoveryPending);
        Assert.Contains(gate.RecoveryAudit, entry => !entry.Recovered && entry.Runway == "17L");
        at = at.AddSeconds(1);
        Assert.True(gate.Publish(new(assigned, at, at, false), at));
        Assert.Equal(RunwayStatus.Occupied, gate.Inspect("ZSJN", "17L", at));
    }
}
