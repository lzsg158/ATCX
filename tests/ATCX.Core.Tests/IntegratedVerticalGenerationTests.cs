using ATCX.Core.Continuity;
using ATCX.Core.Control;
using ATCX.Core.Domain;
using ATCX.Core.Vertical;
using Xunit;

namespace ATCX.Core.Tests;

// Cross-module acceptance: the navigation compatibility mailbox owns the
// simulator generation; the existing vertical clearance session owns authority.
// All observations below are synthetic, not real MSFS evidence.
public sealed class IntegratedVerticalGenerationTests
{
    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void SimulatorReloadOrIdentityAbaCannotReviveAnAltitudeClearance(
        bool alreadyReadBack, bool identityAba)
    {
        var f = new ComplianceFlight();
        var session = f.Session;
        var inputs = f.Flight.Inputs;
        var start = ComplianceFlight.Start;
        var a = new SimulatorSource(1, "FENIX", "Fenix A320");
        var instruction = new ClearanceInstruction(ClearanceKind.Maintain, AltitudeFeet: 12000);

        FlightSample Publish(int second, SimulatorSource source)
        {
            var now = start.AddSeconds(second);
            var sample = new FlightSample(now, false, 12000, 0, 320) { Simulator = source };
            inputs.Publish(FlightSource.Simulator, sample, now);
            return sample;
        }

        var initial = Publish(1, a);
        var originalRevision = inputs.Observe(initial.At).SourceRevision;
        Assert.True(session.TryIssue(1, instruction, f.Context, initial.At));
        if (alreadyReadBack)
        {
            Assert.True(session.TryReadback(1, f.Flight.Flight.Callsign, instruction, f.Context, initial.At));
            Assert.Equal(1, session.GetVerifiedAltitude(initial.At)!.Id);
        }
        else Assert.Equal(ClearanceStatus.AwaitingReadback, session.Current!.Status);

        // Both changes happen without a controller poll in between. The AIRAC
        // labels and observed altitude stay unchanged, so neither can mask them.
        FlightSample replacement;
        if (identityAba)
        {
            Publish(2, a with { Title = "Other A320" });
            replacement = Publish(3, a);
        }
        else replacement = Publish(3, a with { Generation = 2 });

        Assert.NotEqual(originalRevision, inputs.Observe(replacement.At).SourceRevision);
        Assert.Same(replacement, inputs.Observe(replacement.At).Sample);
        Assert.False(session.TryReadback(1, f.Flight.Flight.Callsign, instruction, f.Context, replacement.At));
        Assert.Null(session.GetVerifiedAltitude(replacement.At));
        Assert.Equal(ClearanceStatus.Interrupted, session.Current!.Status);
        Assert.Contains(session.AltitudeAudit, e =>
            e.Id == 1 && e.Action == AltitudeAction.Interrupt);
        Assert.True(f.At(3).Alerts.HasFlag(VerticalComplianceAlert.NoClearance));

        var fresh = Publish(4, replacement.Simulator!);
        Assert.True(session.TryIssue(2, instruction, f.Context, fresh.At));
        Assert.Null(session.GetVerifiedAltitude(fresh.At));
        Assert.False(session.TryReadback(1, f.Flight.Flight.Callsign, instruction, f.Context, fresh.At));
        Assert.True(session.TryReadback(2, f.Flight.Flight.Callsign, instruction, f.Context, fresh.At));
        Assert.Equal(2, session.GetVerifiedAltitude(fresh.At)!.Id);
        Assert.Equal(CruiseAltitudeStatus.OnTarget, f.At(4).Cruise!.Status);
    }
}
