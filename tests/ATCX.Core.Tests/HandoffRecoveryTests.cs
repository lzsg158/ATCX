using ATCX.Core.Continuity;
using ATCX.Core.Control;
using ATCX.Core.Domain;
using ATCX.Core.Engine;
using Xunit;

namespace ATCX.Core.Tests;

public sealed class HandoffRecoveryTests
{
    private static readonly FlightIdentity Flight = new("ZBAD", "ZSJN", "CCA1234", "A320");
    private static readonly DateTimeOffset Start = DateTimeOffset.UnixEpoch;
    private const Language En = Language.InternationalEnglish, Zh = Language.ChineseMandarin;
    private const ControllerPosition Ground = ControllerPosition.Ground, Tower = ControllerPosition.Tower;

    private static FlightAutomation Pushing()
    {
        var host = new FlightAutomation(new(Flight));
        Assert.Equal(FlightPhase.Pushback, host.Receive("正在推出", Zh, Start).Phase);
        Assert.Equal(Ground, host.Handoffs.Target);
        return host;
    }

    private static void VerifyFreshOffer(FlightAutomation host, long previous, DateTimeOffset now)
    {
        var id = host.Handoffs.Id;
        Assert.True(id > previous);
        Assert.Equal(FlightPhase.Pushback, host.Session.Phase);
        Assert.Equal(ControllerPosition.Clearance, host.Handoffs.Owner);
        Assert.Equal(Ground, host.Handoffs.Target);
        Assert.False(host.Accept(previous, Ground, now));
        Assert.False(host.Complete(id, Ground, now));
        Assert.True(host.Accept(id, Ground, now));
        Assert.True(host.Complete(id, Ground, now));
        Assert.Equal(Ground, host.Handoffs.Owner);
        host.Tick(now.AddMinutes(2), En);
        Assert.False(host.Handoffs.IsPending);
        Assert.Equal(id, host.Handoffs.Id);
    }

    [Fact]
    public void ExpiredAcceptanceRequiresFreshReceiverActionsWithoutAnotherPhaseChange()
    {
        var host = Pushing();
        var id = host.Handoffs.Id;
        Assert.True(host.Accept(id, Ground, Start));
        var expiry = Start.AddMinutes(1);
        Assert.Contains("Handoff expired", host.Tick(expiry, En)!.Message);
        Assert.False(host.Handoffs.IsPending);
        Assert.Null(host.Tick(expiry.AddSeconds(9), En));
        var now = expiry.AddSeconds(10);
        Assert.Contains("re-offered", host.Tick(now, En)!.Message);
        VerifyFreshOffer(host, id, now);
    }

    [Fact]
    public void RejectionIsAnnouncedOnceAndRetriesAreBoundedEvenOnRapidTicks()
    {
        var host = Pushing();
        var now = Start;
        for (int retry = 1; retry <= 2; ++retry)
        {
            long id = host.Handoffs.Id;
            Assert.False(host.Reject(id, Tower, now));
            Assert.True(host.Reject(id, Ground, now));
            Assert.Contains("移交被拒绝", host.Tick(now, Zh)!.Message);
            Assert.Null(host.Tick(now, Zh));
            Assert.Null(host.Tick(now.AddSeconds(9), Zh));
            now = now.AddSeconds(10);
            Assert.Contains($"重新发起移交（{retry}/2）", host.Tick(now, Zh)!.Message);
            Assert.Null(host.Tick(now, Zh));
            Assert.False(host.Reject(id, Ground, now.AddDays(1)));
            Assert.Equal(id + 1, host.Handoffs.Id);
            Assert.Equal(ControllerPosition.Clearance, host.Handoffs.Owner);
        }
        Assert.True(host.Handoffs.Reject(host.Handoffs.Id, Ground, now));
        Assert.Contains("coordinate manually", host.Tick(now, En)!.Message);
        now = now.AddHours(1);
        host.Tick(now, En);
        Assert.False(host.Handoffs.IsPending);
        Assert.True(host.Offer(Ground, now)); // explicit recoordination starts a new budget
        Assert.True(host.Reject(host.Handoffs.Id, Ground, now));
        Assert.Contains("(1/2)", host.Tick(now.AddSeconds(10), En)!.Message);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ReconnectRecoversBothInterruptedAndInitiallyBlockedProposals(bool accepted)
    {
        var host = accepted ? Pushing() : new FlightAutomation(new(Flight));
        var id = host.Handoffs.Id;
        if (accepted) Assert.True(host.Accept(id, Ground, Start));
        host.SetConnected(false, Start);
        if (!accepted) host.Receive("正在推出", Zh, Start);
        for (int i = 1; i <= 6; i++)
        {
            host.Tick(Start.AddSeconds(i * 10), En);
            Assert.False(host.Handoffs.IsPending);
            Assert.Equal(id, host.Handoffs.Id);
        }
        var now = Start.AddSeconds(61);
        host.SetConnected(true, now);
        Assert.Contains("re-offered to Ground (1/2)", host.Tick(now, En)!.Message);
        VerifyFreshOffer(host, id, now);
    }

    [Fact]
    public void HoldingPointProposalSurvivesOutstandingClearanceWithoutRepeatedPilotReports()
    {
        var host = Pushing();
        Assert.True(host.Accept(host.Handoffs.Id, Ground, Start));
        Assert.True(host.Complete(host.Handoffs.Id, Ground, Start));
        host.Receive("正在滑出", Zh, Start);
        Assert.Equal(FlightPhase.TaxiOut, host.Session.Phase);
        var context = new OperationalContext("ZBAD", "17L", true, false, true, true, true,
            AuthorityMode.AuthorizedSimulation);
        void Publish(DateTimeOffset at) =>
            host.Session.Inputs.Publish(FlightSource.Simulator, new(at, true, 0, 0, 0), at);
        Publish(Start);
        var hold = new ClearanceInstruction(ClearanceKind.HoldPosition);
        Assert.True(host.Clearances.TryIssue(1, hold, context, Start));
        Assert.Contains("许可未结", host.Receive("到达等待点", Zh, Start).Message);
        Assert.True(host.Clearances.TryReadback(1, Flight.Callsign, hold, context, Start));
        var now = Start.AddSeconds(20);
        // No additional pilot call, but the source remains continuously observed.
        for (var at = Start.AddSeconds(1); at <= now; at = at.AddSeconds(1)) Publish(at);
        host.Tick(now, Zh);
        Assert.True(host.Clearances.BlocksHandoff);
        Assert.False(host.Handoffs.IsPending);
        Assert.True(host.Clearances.TryComplete(1, context, now));
        Assert.Contains("重新发起移交", host.Tick(now, Zh)!.Message);
        Assert.Equal(FlightPhase.TaxiOut, host.Session.Phase);
        Assert.Equal(Ground, host.Handoffs.Owner);
        Assert.Equal(Tower, host.Handoffs.Target);
        Assert.False(host.Complete(host.Handoffs.Id, Tower, now));
    }

    [Fact]
    public void BlockedNewPhaseSupersedesOldIntentButDuplicatesCannotPostponeRetry()
    {
        var host = Pushing();
        host.SetConnected(false, Start);
        var taxi = Start.AddSeconds(8);
        Assert.Equal(FlightPhase.TaxiOut, host.Receive("正在滑出", Zh, taxi).Phase);
        var duplicate = taxi.AddSeconds(9);
        Assert.False(host.Offer(Ground, duplicate));
        host.SetConnected(true, duplicate);
        host.Tick(duplicate, En);
        Assert.False(host.Handoffs.IsPending); // use the new phase's clock, not pushback's
        Assert.Contains("re-offered to Ground (1/2)", host.Tick(taxi.AddSeconds(10), En)!.Message);
        Assert.Equal(ControllerPosition.Clearance, host.Handoffs.Owner);
        Assert.Equal(Ground, host.Handoffs.Target);
    }

    [Fact]
    public void DeliberateWithdrawalNeverQueuesAnAutomaticRetry()
    {
        var host = Pushing();
        var id = host.Handoffs.Id;
        Assert.True(host.Handoffs.Cancel(Start));
        host.Tick(Start.AddMinutes(2), En);
        Assert.False(host.Handoffs.IsPending);
        Assert.Equal(id, host.Handoffs.Id);
    }
}
