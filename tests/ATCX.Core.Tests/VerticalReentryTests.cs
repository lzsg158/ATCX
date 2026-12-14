using ATCX.Core.Continuity;
using ATCX.Core.Control;
using ATCX.Core.Domain;
using Xunit;
using static ATCX.Core.Domain.ControllerPosition;

namespace ATCX.Core.Tests;

public sealed class VerticalReentryTests
{
    private static readonly DateTimeOffset T = DateTimeOffset.UnixEpoch;
    private const Language En = Language.InternationalEnglish;
    private static readonly OperationalContext Context = new("ZSJN", null, true, false, true, true, true,
        AuthorityMode.AuthorizedSimulation);
    private static readonly ClearanceInstruction Descent = new(ClearanceKind.Descend, AltitudeFeet: 3000);

    private static FlightObservation Frame(FlightAutomation a, DateTimeOffset now)
    {
        a.Session.Inputs.Publish(FlightSource.Simulator, new(now, false, 7000, 0, 200), now);
        return a.Session.Inputs.Observe(now);
    }

    private static FlightAutomation Missed()
    {
        var s = new FlightContinuityEngine(new("ZBAD", "ZSJN", "CCA1234", "A320")) { Levels = new(18000, 6000) };
        for (var i = 1; i <= (int)FlightPhase.Approach; i++) s.Report((FlightPhase)i, T, En);
        var a = new FlightAutomation(s, resumedAt: T);
        Frame(a, T);
        var c = a.Clearances;
        Assert.True(c.TryIssue(1, Descent, Context, T));
        Assert.True(c.TryReadback(1, s.Flight.Callsign, Descent, Context, T));
        Assert.NotNull(c.GetVerifiedAltitude(T));
        var report = a.Receive("going around", En, T.AddSeconds(1));
        Assert.Contains("coordinate again", report.Message);
        Assert.DoesNotContain("18000", report.Message);
        Assert.DoesNotContain("3000", report.Message);
        Assert.True(a.AwaitingVerticalReentry);
        Assert.Equal(ClearanceStatus.Interrupted, c.Current!.Status);
        Assert.Null(c.GetVerifiedAltitude(T.AddSeconds(1)));
        Assert.False(a.TryReenterVertical(Approach, a.Handoffs.Id, Frame(a, T.AddSeconds(2)), T.AddSeconds(2)));
        return a;
    }

    [Fact]
    public void ReportAndPriorObservationCannotReinstateDescentAfterMissedApproach()
    {
        var a = Missed();
        var c = a.Clearances;
        var before = a.Session.Inputs.Observe(T.AddSeconds(2));
        a.Receive("on approach", En, T.AddSeconds(3));
        var now = T.AddSeconds(4);
        var obs = Frame(a, now);
        Assert.False(c.TryIssue(2, Descent, Context, now));
        Assert.False(a.TryReenterVertical(Approach, a.Handoffs.Id, before, now));
        Assert.False(a.TryReenterVertical(Center, a.Handoffs.Id, obs, now));
        Assert.False(a.TryReenterVertical(Approach, a.Handoffs.Id - 1, obs, now));
        Assert.True(a.TryReenterVertical(Approach, a.Handoffs.Id, obs, now));
        Assert.False(a.AwaitingVerticalReentry);
        Assert.Null(c.GetVerifiedAltitude(now));
        Assert.False(c.TryReadback(1, "CCA1234", Descent, Context, now));
        var replacement = Descent with { AltitudeFeet = 4000 };
        Assert.True(c.TryIssue(3, replacement, Context, now));
        Assert.Null(c.GetVerifiedAltitude(now));
        Assert.True(c.TryReadback(3, "CCA1234", replacement, Context, now));
        Assert.Equal(4000, c.GetVerifiedAltitude(now)!.Instruction.AltitudeFeet);
        a.SetConnected(false, now);
        a.SetConnected(true, now);
        Assert.True(a.AwaitingVerticalReentry);
        Assert.Null(c.GetVerifiedAltitude(now));
    }

    [Fact]
    public void ReconnectAndRestartEachRequireFreshReview()
    {
        var a = Missed();
        a.Receive("on approach", En, T.AddSeconds(3));
        var now = T.AddSeconds(4);
        var old = Frame(a, now);
        Assert.True(a.TryReenterVertical(Approach, a.Handoffs.Id, old, now));
        now = now.AddSeconds(1);
        a.Session.Inputs.Publish(FlightSource.Simulator, null, now);
        var fresh = Frame(a, now);
        Assert.False(a.Clearances.TryIssue(2, Descent, Context, now));
        Assert.False(a.TryReenterVertical(Approach, a.Handoffs.Id, old, now));
        Assert.True(a.TryReenterVertical(Approach, a.Handoffs.Id, fresh, now));
        var restored = new FlightContinuityEngine(a.Session.Flight);
        Assert.True(restored.TryResume(a.Session.Capture(now), now, true));
        var b = new FlightAutomation(restored, resumedAt: now);
        now = now.AddSeconds(1);
        var current = Frame(b, now);
        Assert.True(b.AwaitingVerticalReentry);
        Assert.False(b.Clearances.TryIssue(3, Descent, Context, now));
        Assert.True(b.TryReenterVertical(Approach, b.Handoffs.Id, current, now));
        Assert.Null(b.Clearances.GetVerifiedAltitude(now));
    }

    [Fact]
    public void OldTrainingDescentTargetCannotReturnThroughShortFlightPhaseReport()
    {
        var a = Missed();
        var now = T.AddSeconds(3);
        Frame(a, now);
        var call = a.Receive("descending", En, now);
        Assert.DoesNotContain("6000", call.Message);
        Assert.True(a.AwaitingVerticalReentry);
        Assert.False(call.IsOperationalClearance);
    }
}
