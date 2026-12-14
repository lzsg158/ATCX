using ATCX.Core.Continuity;
using ATCX.Core.Control;
using ATCX.Core.Domain;
using ATCX.Core.Vertical;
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
    private static readonly ClearanceInstruction Climb = new(ClearanceKind.Climb, AltitudeFeet: 8000);
    private static readonly OperationalContext Origin = Context with { AirportIcao = "ZBAD" };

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

    private static void Transfer(FlightAutomation a, ControllerPosition to, DateTimeOffset now)
    {
        Assert.Equal(to, a.Handoffs.Target);
        Assert.True(a.Accept(a.Handoffs.Id, to, now));
        Assert.True(a.Complete(a.Handoffs.Id, to, now));
        Assert.Equal(to, a.Handoffs.Owner);
    }

    [Theory]
    [InlineData(ClearanceKind.Climb, 8000)]
    [InlineData(ClearanceKind.Maintain, 7000)]
    public void MissedDepartureRequiresTransferDestinationAndNewReadback(ClearanceKind kind, int feet)
    {
        var a = Missed();
        var c = a.Clearances;
        var now = T.AddSeconds(3);
        var instruction = new ClearanceInstruction(kind, AltitudeFeet: feet);
        Frame(a, now);
        Assert.True(a.Accept(a.Handoffs.Id, Departure, now));
        Assert.Equal(Approach, a.Handoffs.Owner);
        Assert.False(c.TryIssue(2, instruction, Context, now));
        Assert.True(a.Complete(a.Handoffs.Id, Departure, now));
        Assert.False(c.TryIssue(2, instruction, Origin, now));
        Assert.False(c.TryIssue(2, instruction, Context with { TrafficPictureFresh = false }, now));
        Assert.False(c.TryIssue(2, Descent, Context, now));
        Assert.Null(c.GetVerifiedAltitude(now));

        Assert.True(c.TryIssue(2, instruction, Context, now));
        Assert.False(c.TryReadback(2, "CCA1234", instruction, Origin, now));
        Assert.Equal(ClearanceStatus.Interrupted, c.Current!.Status);
        Assert.True(c.TryIssue(3, instruction, Context, now));
        Assert.False(c.TryReadback(1, "CCA1234", Descent, Context, now));
        Assert.False(c.TryReadback(3, "CCA4321", instruction, Context, now));
        Assert.False(c.TryReadback(3, "CCA1234", Descent, Context, now));
        Assert.Null(c.GetVerifiedAltitude(now));
        Assert.True(c.TryReadback(3, "CCA1234", instruction, Context, now));
        var active = c.GetVerifiedAltitude(now)!;
        Assert.Equal(Departure, active.Owner);
        Assert.Equal(a.Handoffs.Id, active.OwnerRevision);
        Assert.Equal(instruction, active.Instruction);
        Assert.True(a.AwaitingVerticalReentry);
        Assert.False(c.TryAmendAltitude(3, 4, Descent, Context, now));
        Assert.Equal(active, c.GetVerifiedAltitude(now));
    }

    [Theory]
    [InlineData(ClearanceKind.Climb, 8000, 8400, VerticalComplianceAlert.AboveClearedAltitude)]
    [InlineData(ClearanceKind.Maintain, 7000, 7301, VerticalComplianceAlert.AboveClearedAltitude)]
    [InlineData(ClearanceKind.Maintain, 7000, 6699, VerticalComplianceAlert.BelowClearedAltitude)]
    public void MissedRestrictionsMonitorNewBoundariesWithoutPlanningTheOldDescent(
        ClearanceKind kind, int feet, int observed, VerticalComplianceAlert deviation)
    {
        var a = Missed();
        var c = a.Clearances;
        var now = T.AddSeconds(3);
        Transfer(a, Departure, now);
        Frame(a, now);
        var instruction = new ClearanceInstruction(kind, AltitudeFeet: feet);
        Assert.True(c.TryIssue(2, instruction, Context, now));
        Assert.True(c.TryReadback(2, "CCA1234", instruction, Context, now));
        now = now.AddSeconds(1);
        a.Session.Inputs.Publish(FlightSource.Simulator, new(now, false, observed, -300, 190), now);
        var report = a.EvaluateVertical(now);
        Assert.True(report.AwaitingReentry);
        Assert.Null(report.Tod);
        Assert.Null(report.Compliance.Plan.EstimatedDescentRateFpm);
        Assert.True(report.Compliance.Alerts.HasFlag(VerticalComplianceAlert.ReentryRequired));
        Assert.Null(report.Compliance.Cruise);
        Assert.True(report.Compliance.Alerts.HasFlag(deviation));
        Assert.True(report.Compliance.Alerts.HasFlag(VerticalComplianceAlert.UnauthorizedDescent));
        Assert.False(report.Compliance.Alerts.HasFlag(VerticalComplianceAlert.NoClearance));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void MissedClimbCannotSurviveLinkOrTelemetryReconnection(bool radioLoss)
    {
        var a = Missed();
        var c = a.Clearances;
        var now = T.AddSeconds(3);
        Transfer(a, Departure, now);
        Frame(a, now);
        Assert.True(c.TryIssue(2, Climb, Context, now));
        Assert.True(c.TryReadback(2, "CCA1234", Climb, Context, now));
        now = now.AddSeconds(1);
        if (radioLoss) a.SetConnected(false, now);
        else a.Session.Inputs.Publish(FlightSource.Simulator, null, now);
        // Even if the gap falls entirely between two authority checks.
        now = now.AddSeconds(1);
        if (radioLoss)
        {
            a.SetConnected(true, now);
            Assert.False(c.TryIssue(3, Climb, Context, now)); // still only a pre-reconnect sample
            now = now.AddSeconds(1);
        }
        Frame(a, now);
        Assert.True(c.Connected);
        Assert.Null(c.GetVerifiedAltitude(now));
        Assert.Equal(ClearanceStatus.Interrupted, c.Current!.Status);
        Assert.False(c.TryReadback(2, "CCA1234", Climb, Context, now));
        Assert.False(c.TryIssue(2, Climb, Context, now));
        Assert.True(c.TryIssue(3, Climb, Context, now));
        Assert.Null(c.GetVerifiedAltitude(now));
        Assert.True(c.TryReadback(3, "CCA1234", Climb, Context, now));
        Assert.Equal(3, c.GetVerifiedAltitude(now)!.Id);
        Assert.True(a.AwaitingVerticalReentry);
    }

    [Fact]
    public void SecondMissedApproachInvalidatesFirstReviewAndRequiresNewEvidence()
    {
        var a = Missed();
        var c = a.Clearances;
        var now = T.AddSeconds(3);
        Transfer(a, Departure, now);
        Frame(a, now);
        Assert.True(c.TryIssue(2, Climb, Context, now));
        Assert.True(c.TryReadback(2, "CCA1234", Climb, Context, now));
        Assert.True(c.TryCancel(2, now));
        a.Receive("on approach", En, now);
        Transfer(a, Approach, now);
        now = now.AddSeconds(1);
        var first = Frame(a, now);
        Assert.False(c.TryIssue(3, Descent, Context, now));
        Assert.True(a.TryReenterVertical(Approach, a.Handoffs.Id, first, now));
        Assert.True(c.TryIssue(3, Descent, Context, now));
        Assert.True(c.TryReadback(3, "CCA1234", Descent, Context, now));

        now = now.AddSeconds(1);
        a.Receive("going around", En, now);
        Assert.Equal(now, a.Session.LastGoAroundAt);
        Assert.Equal(ClearanceStatus.Interrupted, c.Current!.Status);
        Transfer(a, Departure, now);
        Assert.False(c.TryIssue(4, Climb, Context, now)); // sample still within TTL, but before second miss
        now = now.AddSeconds(1);
        Frame(a, now);
        Assert.True(c.TryIssue(4, Climb, Context, now));
        Assert.False(c.TryReadback(2, "CCA1234", Climb, Context, now));
        Assert.Null(c.GetVerifiedAltitude(now));
        Assert.True(c.TryReadback(4, "CCA1234", Climb, Context, now));
        Assert.True(c.TryCancel(4, now));
        a.Receive("on approach", En, now);
        Transfer(a, Approach, now);
        now = now.AddSeconds(1);
        var second = Frame(a, now);
        Assert.False(c.TryIssue(5, Descent, Context, now));
        Assert.False(a.TryReenterVertical(Approach, a.Handoffs.Id, first, now));
        Assert.True(a.TryReenterVertical(Approach, a.Handoffs.Id, second, now));
        Assert.False(c.TryReadback(3, "CCA1234", Descent, Context, now));
        Assert.Null(c.GetVerifiedAltitude(now));
        Assert.True(c.TryIssue(5, Descent, Context, now));
        Assert.True(c.TryReadback(5, "CCA1234", Descent, Context, now));
        Assert.Equal(5, c.GetVerifiedAltitude(now)!.Id);
    }

    [Fact]
    public void ReconnectingThroughTheClearanceSessionAlsoInvalidatesApproachReview()
    {
        var a = Missed();
        a.Receive("on approach", En, T.AddSeconds(3));
        var now = T.AddSeconds(4);
        Assert.True(a.TryReenterVertical(Approach, a.Handoffs.Id, Frame(a, now), now));
        a.Clearances.SetConnected(false, now);
        a.Clearances.SetConnected(true, now.AddSeconds(1));
        now = now.AddSeconds(2);
        var fresh = Frame(a, now);
        Assert.True(a.Clearances.Connected);
        Assert.True(a.AwaitingVerticalReentry);
        Assert.False(a.Clearances.TryIssue(2, Descent, Context, now));
        Assert.True(a.TryReenterVertical(Approach, a.Handoffs.Id, fresh, now));
        Assert.Null(a.Clearances.GetVerifiedAltitude(now));
    }
}
