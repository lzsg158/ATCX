using ATCX.Core.Acc;
using ATCX.Core.Continuity;
using ATCX.Core.Domain;
using Xunit;
using static ATCX.Core.Domain.ControllerPosition;

namespace ATCX.Core.Tests;

public sealed class SeatHandoffTests
{
    private static readonly FlightIdentity Flight = new("ZBAD", "ZSJN", "CCA1234", "A320");
    private static readonly DateTimeOffset Start = DateTimeOffset.UnixEpoch;
    private static bool Offer(SeatHandoff seats, ControllerPosition to, FlightPhase phase) =>
        seats.Offer(seats.Owner, to, phase, Start, false, true);

    [Fact]
    public void AllSixPositionsTransferOnlyAfterAcceptanceAndConfirmation()
    {
        var seats = new SeatHandoff(Flight);
        Assert.Equal(Clearance, seats.Owner);
        foreach (var (to, phase) in new[]
        {
            (Ground, FlightPhase.Pushback), (Tower, FlightPhase.TaxiOut),
            (Ground, FlightPhase.TaxiOut), // rejected takeoff
            (Tower, FlightPhase.Takeoff), (Departure, FlightPhase.Climb),
            (Center, FlightPhase.Cruise), (Approach, FlightPhase.Approach),
            (Tower, FlightPhase.Final), (Departure, FlightPhase.Climb), // go-around
            (Approach, FlightPhase.Approach), (Tower, FlightPhase.Final), (Ground, FlightPhase.TaxiIn)
        })
        {
            var from = seats.Owner;
            Assert.True(Offer(seats, to, phase));
            Assert.False(Offer(seats, to, phase));
            Assert.Equal(AccHandoffStatus.Pending, seats.Pending!.Status);
            Assert.Equal(to, seats.Target);
            var id = seats.Id;
            Assert.False(seats.Complete(id, to, Start, false, true));
            Assert.False(seats.Accept(id, from, Start, false, true));
            Assert.True(seats.Accept(id, to, Start, false, true));
            Assert.Equal(AccHandoffStatus.Accepted, seats.Pending!.Status);
            Assert.False(seats.Accept(id, to, Start, false, true));
            Assert.Equal(from, seats.Owner);
            Assert.True(seats.Complete(id, to, Start, false, true));
            Assert.Equal(to, seats.Owner);
            Assert.False(seats.IsPending);
            Assert.False(seats.Complete(id, to, Start, false, true));
        }
    }

    [Fact]
    public void InboundCrossingRequiresExplicitTransferBothWaysAndNoOutstandingClearance()
    {
        var session = new FlightContinuityEngine(Flight);
        foreach (var phase in Enum.GetValues<FlightPhase>().Where(p => p <= FlightPhase.TaxiIn))
            session.Report(phase, Start, Language.InternationalEnglish);
        Assert.Equal(FlightPhase.TaxiIn, session.Phase);
        var seats = SeatHandoff.Restore(session, Start);
        Assert.Equal(Ground, seats.Owner);
        Assert.False(seats.Offer(Ground, Tower, session.Phase, Start, true, true));
        Assert.True(Offer(seats, Tower, session.Phase));
        Assert.True(seats.Accept(seats.Id, Tower, Start, false, true));
        Assert.Equal(Ground, seats.Owner);
        Assert.True(seats.Complete(seats.Id, Tower, Start, false, true));
        Assert.False(seats.Offer(Tower, Ground, session.Phase, Start, true, true));
        Assert.Equal(Tower, seats.Owner);
        Assert.True(Offer(seats, Ground, session.Phase));
        Assert.True(seats.Accept(seats.Id, Ground, Start, false, true));
        Assert.True(seats.Complete(seats.Id, Ground, Start, false, true));
        Assert.Equal(Ground, seats.Owner);
        Assert.False(Offer(seats, Tower, FlightPhase.Parked));
    }

    [Fact]
    public void RejectRetryAndCancellationIsolateLateEvents()
    {
        var seats = new SeatHandoff(Flight);
        Assert.False(Offer(seats, Tower, FlightPhase.Takeoff));
        Assert.False(Offer(seats, Ground, FlightPhase.Cruise));
        Assert.False(seats.Offer(Ground, Tower, FlightPhase.TaxiOut, Start, false, true));
        Assert.True(Offer(seats, Ground, FlightPhase.Pushback));
        var first = seats.Id;
        Assert.True(seats.Reject(first, Ground, Start));
        Assert.True(Offer(seats, Ground, FlightPhase.Pushback));
        Assert.NotEqual(first, seats.Id);
        Assert.False(seats.Accept(first, Ground, Start, false, true));
        Assert.False(seats.Cancel(first, Start));
        Assert.False(seats.Accept(seats.Id, Ground, Start.AddSeconds(-1), false, true));
        Assert.True(seats.Cancel(Start));
        Assert.Equal(Clearance, seats.Owner);
        Assert.False(seats.IsPending);
    }

    [Theory]
    [InlineData(true, true)]
    [InlineData(false, false)]
    public void ClearanceAndLinkChangesVoidAnAcceptedTransfer(bool blocked, bool connected)
    {
        var seats = new SeatHandoff(Flight);
        Assert.False(seats.Offer(Clearance, Ground, FlightPhase.AtStand, Start, blocked, connected));
        Assert.True(Offer(seats, Ground, FlightPhase.Pushback));
        var id = seats.Id;
        Assert.True(seats.Accept(id, Ground, Start, false, true));
        Assert.False(seats.Complete(id, Ground, Start, blocked, connected));
        Assert.NotEmpty(seats.Reason);
        Assert.False(seats.IsPending);
        Assert.False(seats.Complete(id, Ground, Start, false, true));
        Assert.Equal(Clearance, seats.Owner);
        Assert.True(Offer(seats, Ground, FlightPhase.Pushback));
    }

    [Fact]
    public void ExpirationRetainsCurrentAuthorityAndAllowsFreshOffer()
    {
        var seats = new SeatHandoff(Flight);
        Assert.True(Offer(seats, Ground, FlightPhase.Pushback));
        var now = Start.AddMinutes(1);
        Assert.False(seats.Check(now, false, true));
        Assert.Contains("expired", seats.Reason);
        Assert.False(seats.IsPending);
        Assert.Equal(Clearance, seats.Owner);
        Assert.True(seats.Offer(Clearance, Ground, FlightPhase.Pushback, now, false, true));
    }

    [Fact]
    public void ConfirmedResumeUsesExistingHoldingPointOverrideWithoutConsumingHeartbeat()
    {
        var flight = new FlightContinuityEngine(Flight);
        var dialogue = new FlightDialogue(flight);
        foreach (var text in new[] { "pushing back", "taxiing out", "at holding point" })
            dialogue.Receive(text, Language.InternationalEnglish, Start);
        var resumed = new FlightContinuityEngine(Flight);
        Assert.True(resumed.TryResume(flight.Capture(Start), Start, confirmed: true));
        var seats = SeatHandoff.Restore(resumed, Start);
        Assert.Equal(Tower, seats.Owner);
        Assert.False(seats.IsPending);
        Assert.Equal(Tower, resumed.Tick(Start, Language.InternationalEnglish)!.Seat);
    }
}
