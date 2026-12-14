using ATCX.Core.Continuity;
using ATCX.Core.Control;
using ATCX.Core.Domain;
using Xunit;

namespace ATCX.Core.Tests;

public sealed class VerticalAuditHostTests
{
    [Fact]
    public void ClosingAndExportingAtSameTimeRestoresAuditOnly()
    {
        var t = DateTimeOffset.UnixEpoch;
        FlightIdentity id = new("ZBAD", "ZSJN", "CCA1234", "A320");
        FlightContinuityEngine CreateEngine()
        {
            FlightContinuityEngine engine = new(id);
            for (int i=1;i<=(int)FlightPhase.Cruise;i++) engine.Report((FlightPhase)i,t,Language.InternationalEnglish);
            engine.Inputs.Publish(FlightSource.Simulator,new(t,false,12000,0,250),t);
            return engine;
        }
        var host = new SimulationControllerDriver(CreateEngine(),resumedAt:t);
        var session = host.Automation.Clearances;
        OperationalContext ctx = new("ZSJN","01",true,false,false,true,true,AuthorityMode.AuthorizedSimulation);
        var d = new ClearanceInstruction(ClearanceKind.Descend, AltitudeFeet: 7000);
        Assert.True(session.TryIssue(5,d,ctx,t));
        Assert.True(session.TryReadback(5,"CCA1234",d,ctx,t));
        host.Close(t);
        var bytes = session.ExportAltitudeAudit(t);
        var replacement = new SimulationControllerDriver(CreateEngine(),resumedAt:t).Automation.Clearances;
        Assert.True(replacement.TryRestoreAltitudeAudit(bytes,t,true));
        Assert.Equal(5,replacement.LastAltitudeId);
        Assert.Contains(replacement.AltitudeAudit,x=>x.Action==AltitudeAction.Interrupt);
        Assert.Null(replacement.Current);
        Assert.Null(replacement.GetVerifiedAltitude(t));
    }
}
