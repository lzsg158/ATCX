using ATCX.Core.Continuity;
using ATCX.Core.Control;
using ATCX.Core.Domain;
using ATCX.Core.Vertical;
using Xunit;
using static ATCX.Core.Tests.ComplianceFlight;

namespace ATCX.Core.Tests;

public sealed class VerticalAltitudeLifecycleTests
{
    private const Language En = Language.InternationalEnglish;

    [Theory]
    [InlineData(FlightPhase.Climb, ClearanceKind.Climb, 16000, 1200)]
    [InlineData(FlightPhase.Cruise, ClearanceKind.Maintain, 12000, 0)]
    [InlineData(FlightPhase.Cruise, ClearanceKind.Descend, 8000, -1200)]
    public void SustainedExecutionPreservesTheOriginalReadbackAndMirror(
        FlightPhase phase, ClearanceKind kind, int target, int rate)
    {
        var f = new ComplianceFlight(phase);
        var c = f.Session;
        f.Activate(kind, target);
        var original = c.GetVerifiedAltitude(Start)!;
        var mirror = c.AltitudeAudit[^1].MirrorId;
        Assert.NotNull(mirror);
        for (var second = 4; second <= 200; second += 4)
        {
            var now = Start.AddSeconds(second);
            f.Frame(second, 12000 + rate * second / 60, second == 200 ? 0 : rate);
            f.Flight.Tick(now, En);
            c.Tick(now, En);
            var report = f.At(second);
            Assert.False(report.Alerts.HasFlag(VerticalComplianceAlert.NoClearance));
            Assert.False(report.Alerts.HasFlag(VerticalComplianceAlert.UnauthorizedDescent));
            if (kind == ClearanceKind.Maintain)
                Assert.Equal(CruiseAltitudeStatus.OnTarget, report.Cruise!.Status);
            var active = c.GetVerifiedAltitude(now)!;
            Assert.Equal(original.Id, active.Id);
            Assert.Equal(original.UpdatedAt, active.UpdatedAt);
            Assert.True(c.BlocksHandoff);
        }
        Assert.Equal(kind == ClearanceKind.Descend ? FlightPhase.Descent : phase, f.Flight.Phase);
        Assert.Equal(new[] { AltitudeAction.Issue, AltitudeAction.Readback }, c.AltitudeAudit.Select(e => e.Action));
        var end = Start.AddSeconds(200);
        if (kind == ClearanceKind.Maintain)
        {
            // Being on target is the continuing restriction, not permission to leave it.
            Assert.False(c.TryComplete(1, f.Context, end));
            Assert.Equal(1, c.GetVerifiedAltitude(end)!.Id);
            var replacement = new ClearanceInstruction(ClearanceKind.Descend, AltitudeFeet: 8000);
            Assert.True(c.TryAmendAltitude(1, 2, replacement, f.Context, end));
            Assert.Null(c.GetVerifiedAltitude(end));
            Assert.Equal(mirror, c.AltitudeAudit[^2].MirrorId);
            Assert.True(c.TryReadback(2, f.Flight.Flight.Callsign, replacement, f.Context, end));
            Assert.NotEqual(mirror, c.AltitudeAudit[^1].MirrorId);
            Assert.True(c.TryCancel(2, end));
        }
        else
        {
            Assert.True(c.TryComplete(1, f.Context, end));
            Assert.Equal(mirror, c.AltitudeAudit[^1].MirrorId);
        }
        Assert.False(c.BlocksHandoff);
        Assert.Null(c.GetVerifiedAltitude(end));
    }

    [Theory]
    [InlineData(ClearanceKind.Climb, 16000, 16001, 1200)]
    [InlineData(ClearanceKind.Descend, 8000, 7999, -1200)]
    public void NotYetTherePassingThroughAndOvershootingAreNotCompletion(
        ClearanceKind kind, int target, int beyond, int rate)
    {
        var f = new ComplianceFlight();
        var c = f.Session;
        f.Activate(kind, target);
        Assert.False(c.TryComplete(1, f.Context, Start));
        f.Frame(1, 12000 + rate / 60, rate);
        Assert.False(c.TryComplete(1, f.Context, Start.AddSeconds(1)));
        f.Frame(2, target, rate);
        Assert.False(c.TryComplete(1, f.Context, Start.AddSeconds(2)));
        f.Frame(3, beyond);
        Assert.False(c.TryComplete(1, f.Context, Start.AddSeconds(3)));
        Assert.Equal(1, c.GetVerifiedAltitude(Start.AddSeconds(3))!.Id);
        f.Frame(4, target);
        Assert.True(c.TryComplete(1, f.Context, Start.AddSeconds(4)));
        Assert.Single(c.AltitudeAudit, e => e.Action == AltitudeAction.Complete && e.Failure == ClearanceFailure.None);
    }

    [Theory]
    [InlineData("gap")]
    [InlineData("withdraw-republish")]
    [InlineData("radio")]
    [InlineData("cancel")]
    public void NoLateFrameOrLinkRecoveryRevivesAuthority(string cause)
    {
        var f = new ComplianceFlight();
        var c = f.Session;
        f.Activate(ClearanceKind.Descend, 8000);
        for (var i = 1; i <= 5; i++) Assert.NotNull(c.GetVerifiedAltitude(Start.AddSeconds(i)));
        var now = Start.AddSeconds(6);
        if (cause != "gap")
        {
            f.Frame(5, 11900, -1200);
            Assert.NotNull(c.GetVerifiedAltitude(Start.AddSeconds(5)));
        }
        if (cause == "withdraw-republish") f.Flight.Inputs.Publish(FlightSource.Simulator, null, now);
        if (cause == "radio") c.SetConnected(false, Start.AddSeconds(5));
        if (cause == "cancel") Assert.True(c.TryCancel(1, Start.AddSeconds(5)));
        f.Frame(6, 8000);
        Assert.False(c.TryComplete(1, f.Context, now));
        Assert.Null(c.GetVerifiedAltitude(now));
        Assert.Equal(cause == "cancel" ? ClearanceStatus.Cancelled : ClearanceStatus.Interrupted, c.Current!.Status);
        if (cause == "radio")
        {
            c.SetConnected(true, now);
            Assert.Contains("fresh instructions", c.Tick(now, En));
            Assert.False(c.TryIssue(2, new(ClearanceKind.Descend, AltitudeFeet: 6000), f.Context, now));
        }
        else Assert.Contains(cause == "cancel" ? "cancelled" : "void", c.Tick(now, En));

        f.Frame(7, 7900, -600);
        var unapproved = f.At(7);
        Assert.True(unapproved.Alerts.HasFlag(VerticalComplianceAlert.UnauthorizedDescent));
        Assert.Null(unapproved.Plan.EstimatedDescentRateFpm);
        f.Activate(ClearanceKind.Descend, 6000, 7, 2);
        Assert.Equal(2, c.GetVerifiedAltitude(Start.AddSeconds(7))!.Id);
    }
}
