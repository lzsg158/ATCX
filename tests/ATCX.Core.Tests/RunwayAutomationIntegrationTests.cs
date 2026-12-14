using ATCX.Core.Continuity;
using ATCX.Core.Control;
using ATCX.Core.Domain;
using ATCX.Core.Engine;
using Xunit;
namespace ATCX.Core.Tests;

public sealed class RunwayAutomationIntegrationTests
{
    private static readonly DateTimeOffset Start = new(2026,12,14,14,0,0,TimeSpan.Zero);
    private static FlightAutomation Resume(RunwaySafetyGate gate, FlightPhase phase, bool holding)
    {
        var identity = new FlightIdentity("ZBAD", "ZSJN", "CCA1234", "A320");
        var original = new FlightContinuityEngine(identity);
        for (var step = FlightPhase.Pushback; step <= phase; ++step)
            original.Report(step, Start, Language.InternationalEnglish);
        if (holding) new FlightDialogue(original).Receive("at holding point",Language.InternationalEnglish,Start);
        var resumed = new FlightContinuityEngine(identity);
        Assert.True(resumed.TryResume(original.Capture(Start), Start, true));
        resumed.Inputs.Publish(FlightSource.Simulator, new(Start, phase != FlightPhase.Final, phase == FlightPhase.Final ? 300 : 50,0,0), Start);
        return new FlightAutomation(resumed, runway: gate, resumedAt: Start);
    }

    [Fact]
    public void InboundCrossingRequiresFreshTowerTransferAndFreshObservationAfterLoss()
    {
        var gate = new RunwaySafetyGate();
        var airport = "ZSJN";
        var context = new OperationalContext(airport, "17L", true, false, true, true, true, AuthorityMode.AuthorizedSimulation);
        gate.Publish(new(context, Start, Start, false), Start);
        var sim = Resume(gate, FlightPhase.TaxiIn, false);
        Assert.Equal(ControllerPosition.Ground, sim.Handoffs.Owner);
        Assert.False(sim.Clearances.TryIssueRunway(1, ClearanceKind.Cross, "17L", gate, Start));
        Assert.True(sim.Offer(ControllerPosition.Tower, Start));
        Assert.True(sim.Accept(sim.Handoffs.Id, ControllerPosition.Tower, Start));
        Assert.False(sim.Clearances.TryIssueRunway(1, ClearanceKind.Cross, "17L", gate, Start));
        Assert.True(sim.Complete(sim.Handoffs.Id, ControllerPosition.Tower, Start));
        Assert.True(sim.Clearances.TryIssueRunway(1, ClearanceKind.Cross, "17L", gate, Start));
        Assert.False(sim.Offer(ControllerPosition.Ground, Start));
        Assert.Equal(RunwayStatus.Reserved, gate.Inspect(airport, "17L", Start));
        Assert.Contains("cross runway", sim.Tick(Start, Language.InternationalEnglish)!.Message);
        Assert.True(sim.Clearances.TryReadback(1, "CCA1234", sim.Clearances.Current!.Instruction,context,Start));
        var later = Start.AddSeconds(1);
        sim.SetConnected(false,later);
        Assert.Equal(ClearanceStatus.Interrupted,sim.Clearances.Current.Status);
        Assert.Equal(RunwayStatus.Unknown, gate.Inspect(airport,"17L",later));
        Assert.Contains("中断", sim.Tick(later, Language.ChineseMandarin)!.Message);
        sim.SetConnected(true,Start.AddSeconds(2));
        Assert.False(sim.Clearances.TryIssueRunway(2,ClearanceKind.Cross,"17L",gate,Start.AddSeconds(2)));
        var next = Start.AddSeconds(3);
        Assert.True(gate.Publish(new(context,next,next,false),next));
        Assert.True(sim.Clearances.TryIssueRunway(2,ClearanceKind.Cross,"17L",gate,next));
        Assert.True(sim.Clearances.TryReadback(2,"CCA1234",sim.Clearances.Current.Instruction,context,next));
        Assert.True(sim.Clearances.TryComplete(2,context,next));
        Assert.True(sim.Offer(ControllerPosition.Ground, next));
        Assert.True(sim.Accept(sim.Handoffs.Id, ControllerPosition.Ground, next));
        Assert.True(sim.Complete(sim.Handoffs.Id, ControllerPosition.Ground, next));
        Assert.Equal(ControllerPosition.Ground, sim.Handoffs.Owner);
    }

    [Fact]
    public void ReconnectBetweenTicksInvalidatesOldTakeoffPermission()
    {
        var gate = new RunwaySafetyGate();
        var context = new OperationalContext("ZBAD","17L",true,false,true,true,true,AuthorityMode.AuthorizedSimulation);
        Assert.True(gate.Publish(new(context,Start,Start,false),Start));
        var sim = Resume(gate,FlightPhase.TaxiOut,true);
        Assert.True(sim.Clearances.TryIssueRunway(1,ClearanceKind.Takeoff,"17L",gate,Start));
        var t = Start.AddSeconds(1);
        sim.Session.Inputs.Publish(FlightSource.Simulator,null,t);
        sim.Session.Inputs.Publish(FlightSource.Simulator,new(t,true,50,0,0),t);
        Assert.False(sim.Clearances.TryReadback(1,"CCA1234",sim.Clearances.Current!.Instruction,context,t));
        Assert.Equal(ClearanceStatus.Interrupted,sim.Clearances.Current.Status);
        Assert.Equal(RunwayStatus.Unknown,gate.Inspect("ZBAD","17L",t));
        Assert.Contains("void",sim.Tick(t,Language.InternationalEnglish)!.Message);
    }
}
