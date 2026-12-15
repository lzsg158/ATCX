using ATCX.Core.Acc;
using ATCX.Core.Continuity;
using ATCX.Core.Control;
using ATCX.Core.Domain;
using ATCX.Speech.VoicePro;
using Xunit;
using Seat = ATCX.Core.Domain.ControllerPosition;
using Status = ATCX.Core.Acc.AccHandoffStatus;

namespace ATCX.Core.Tests;

// Synthetic, supervised fixtures. Uses actual instructor, receiving desk,
// voice bridge and driver. No scripted receiver replies or authority provider.
public sealed class SupervisedSeatTests
{
    private const Language En = Language.InternationalEnglish;
    private readonly FlightContinuityEngine session = new(new("ZBAD", "ZSJN", "CCA1234", "A320"));
    private readonly SupervisedSeatDesk desk = new();
    private readonly InstructorSimulationController issuer = new();
    private VoiceReadbackBridge bridge = null!;
    private DateTimeOffset now = DateTimeOffset.UnixEpoch;
    private SeatHandoff Seats => bridge.Driver.Automation.Handoffs;
    private void Tick() => bridge.Driver.Tick(now, En);
    private void Publish(bool ground = true, int feet = 50, int rate = 0)
    {
        session.Inputs.Publish(FlightSource.Simulator, new(now, ground, feet, rate, ground ? 0 : 180)
            { Simulator = new(1, "A320", "Offline simulation") }, now);
    }

    private void StartGround()
    {
        bridge = new(session, new VoiceAutomaticSeatController(issuer, desk.Receivers));
        Publish();
        Tick();
        bridge.Driver.Receive("pushing back", En, now);
        Tick();
        Assert.Equal(Seat.Ground, desk.Displayed?.Target);
    }

    [Fact]
    public void PhysicalDescentAndExplicitClosureProposeApproachWithoutAnInstructorOffer()
    {
        for (int n = 1; n <= (int)FlightPhase.Cruise; n++) session.Report((FlightPhase)n, now, En);
        bridge = new(session, new VoiceAutomaticSeatController(issuer, desk.Receivers), resumedAt: now);
        now = now.AddSeconds(1);
        Publish(false, 2500);
        Tick();
        Assert.Equal(Seat.Center, Seats.Owner);
        var proof = new OperationalContext("ZBAD", null, true, null, false, true, true,
            AuthorityMode.AuthorizedSimulation);
        var core = bridge.Driver.Automation.Clearances;
        void Act(InstructorAction command, OperationalContext context)
        {
            issuer.Dispatch(new(issuer.Latest!, command, Seat.Center, context, new(ClearanceKind.Descend,
                AltitudeFeet: 1300)), Tick);
            Tick();
        }
        Act(InstructorAction.Issue, proof with { WeatherCurrent = false });
        Assert.Null(core.Current);
        Act(InstructorAction.Issue, proof);
        Assert.Equal(ClearanceStatus.AwaitingReadback, core.Current?.Status);
        Act(InstructorAction.RecheckReadback, proof);
        var ticket = bridge.Capture(core.Current, 1, now, "local");
        Assert.True(bridge.SubmitText(ticket, 1, "CCA1234 descend to 1300 feet", En, now).Accepted);
        for (int altitude = 2480; altitude >= 1300; altitude -= 20)
        {
            now = now.AddSeconds(1);
            Publish(false, altitude, altitude == 1300 ? 0 : -1200);
            Tick();
        }
        Assert.Equal(FlightPhase.Descent, session.Phase);
        Assert.Null(desk.Displayed);
        Assert.False(Seats.IsPending);
        Act(InstructorAction.Finish, proof);
        Assert.Equal(ClearanceStatus.Completed, core.Current?.Status);
        Assert.Equal(Seat.Approach, Seats.Target);
        Tick();
        Assert.Equal(Status.Pending, desk.Displayed?.HandoffStatus);
        desk.Dispatch(desk.Displayed!, Seat.Approach, Status.Accepted, Tick);
        Tick();
        Assert.Equal(Seat.Center, Seats.Owner);
        desk.Dispatch(desk.Displayed!, Seat.Approach, Status.Completed, Tick);
        Assert.Equal(Seat.Approach, Seats.Owner);
        Assert.Equal(ClearanceKind.Descend, core.Current?.Instruction.Kind);
        Assert.Equal(ClearanceStatus.Completed, core.Current?.Status);
    }

    [Theory]
    [InlineData("reject")]
    [InlineData("accept")]
    public void ReceivingOperatorOwnsBothDecisions(string action)
    {
        StartGround();
        issuer.Dispatch(new(issuer.Latest!, InstructorAction.Accept, Seat.Ground), Tick);
        Assert.Equal(Status.Pending, Seats.Pending?.Status);
        Tick();
        var first = desk.Displayed!;
        if (action == "reject")
        {
            desk.Dispatch(first, Seat.Ground, Status.Rejected, Tick);
            Assert.False(Seats.IsPending);
            Assert.Equal(Seat.Clearance, Seats.Owner);
            return;
        }
        desk.Dispatch(first, Seat.Ground, Status.Accepted, Tick);
        Tick();
        Assert.Equal(Status.Accepted, Seats.Pending?.Status);
        Assert.Equal(Seat.Clearance, Seats.Owner);
        desk.Dispatch(first, Seat.Ground, Status.Completed, Tick);
        Assert.Equal(Seat.Clearance, Seats.Owner);
        desk.Dispatch(desk.Displayed!, Seat.Ground, Status.Completed, Tick);
        Assert.Equal(Seat.Ground, Seats.Owner);
        Assert.Null(bridge.Driver.Automation.Clearances.Current);
    }

    [Theory]
    [InlineData("spoof")]
    [InlineData("wrong-seat")]
    [InlineData("missing-pulse")]
    [InlineData("skip")]
    [InlineData("expired")]
    [InlineData("navigation")]
    [InlineData("closed")]
    [InlineData("lost-source")]
    public void NoResponseReplayedOrRestamped(string mode)
    {
        StartGround();
        var frame = desk.Displayed!;
        if (mode == "closed") desk.Close();
        if (mode == "lost-source") session.Inputs.Publish(FlightSource.Simulator, null, now);
        if (mode == "navigation") session.Navigation = new("ZBAD", "ZSJN", "2612", "2612");
        if (mode == "expired") { now = now.AddSeconds(6); Publish(); }
        desk.Dispatch(mode == "spoof" ? frame with { } : frame,
            mode == "wrong-seat" ? Seat.Tower : Seat.Ground,
            mode == "skip" ? Status.Completed : Status.Accepted, mode == "missing-pulse" ? () => { } : Tick);
        Tick();
        Assert.Equal(Seat.Clearance, Seats.Owner);
        Assert.Equal(Status.Pending, Seats.Pending?.Status);
    }
}
