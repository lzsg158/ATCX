using ATCX.Core.Acc;
using ATCX.Core.Continuity;
using ATCX.Core.Control;
using ATCX.Core.Domain;
using ATCX.Speech.VoicePro;
using Xunit;

namespace ATCX.Core.Tests;

// Synthetic receiver decisions and simulator samples only. Exercise the actual
// instructor, voice ticket, driver and Core together, without ASR or hardware.
public sealed class SeatVoiceBoundaryTests
{
    private const Language En = Language.InternationalEnglish;
    private const ControllerPosition Ground = ControllerPosition.Ground;
    private static readonly DateTimeOffset Now = DateTimeOffset.UnixEpoch;
    private static readonly OperationalContext Evidence = new("ZBAD", null, true, null, false, true, true,
        AuthorityMode.AuthorizedSimulation);
    private readonly FlightContinuityEngine session = new(new("ZBAD", "ZSJN", "CCA1234", "A320"));
    private readonly InstructorSimulationController instructor = new();
    private readonly Receiver ground = new();
    private readonly VoiceReadbackBridge bridge;
    private readonly FlightSample sample = new(Now, true, 50, 0, 0)
        { Simulator = new(1, "A320", "Synthetic") };
    private SeatHandoff Seats => bridge.Driver.Automation.Handoffs;
    private ClearanceSession Control => bridge.Driver.Automation.Clearances;

    private sealed class Receiver : ISimulationSeatReceiver
    {
        public ControllerPosition Seat => Ground;
        public Func<SimulationFrame, SimulationInput.Respond?>? ReviewOnce;
        public SimulationInput.Respond? Review(SimulationFrame frame)
        {
            var review = ReviewOnce;
            ReviewOnce = null;
            return review?.Invoke(frame);
        }
    }

    public SeatVoiceBoundaryTests()
    {
        bridge = new(session, new VoiceAutomaticSeatController(instructor, [ground]));
        session.Inputs.Publish(FlightSource.Simulator, sample, Now);
        Tick();
        bridge.Driver.Receive("pushing back", En, Now);
        Assert.Equal(Ground, Seats.Target);
    }

    private void Tick()
    {
        // Desktop reassesses the same plan on every pulse.
        session.Navigation = session.Navigation with { };
        bridge.Driver.Tick(Now, En);
    }

    private void Rebind()
    {
        // Same timestamp, generation, and object. Only the mailbox identifies the break.
        session.Inputs.Publish(FlightSource.Simulator, null, Now);
        session.Inputs.Publish(FlightSource.Simulator, sample, Now);
    }

    private void Respond(AccHandoffStatus response, Action? duringReview = null)
    {
        ground.ReviewOnce = frame =>
        {
            duringReview?.Invoke();
            return new(frame, frame.HandoffId, Ground, response);
        };
        Tick();
        Assert.Null(ground.ReviewOnce);
    }

    [Theory]
    [InlineData("stream")]
    [InlineData("navigation")]
    [InlineData("between-polls")]
    [InlineData("revision")]
    public void CompletionCannotRaceARebindEvenWhenSnapshotValuesAreIdentical(string change)
    {
        Respond(AccHandoffStatus.Accepted);
        Assert.Equal(AccHandoffStatus.Accepted, Seats.Pending?.Status);
        if (change == "between-polls") Rebind();
        if (change == "revision") session.Navigation = session.Navigation with
            { Revision = new(2, 2, Now, NavigationSource.ImportedSnapshot, 1) };
        Respond(AccHandoffStatus.Completed, () =>
        {
            if (change == "stream") Rebind();
            if (change == "navigation") session.Navigation = session.Navigation with { };
        });
        Tick();
        Assert.Equal(ControllerPosition.Clearance, Seats.Owner);
        Assert.Null(Control.Current);
    }

    [Theory]
    [InlineData("live", true)]
    [InlineData("stale-ticket", false)]
    [InlineData("rebind", false)]
    [InlineData("rebind-before-tick", false)]
    [InlineData("controller-closed", false)]
    [InlineData("no-review", false)]
    public void ReceiverCompletionDoesNotConferReadbackAuthority(string change, bool allowed)
    {
        Respond(AccHandoffStatus.Accepted);
        Respond(AccHandoffStatus.Completed);
        Assert.Equal(Ground, Seats.Owner);
        Tick();
        void Decide(InstructorAction action)
        {
            instructor.Dispatch(new(instructor.Latest!, action, Ground, Evidence,
                new(ClearanceKind.HoldPosition)), Tick);
            Tick();
        }
        Decide(InstructorAction.Issue);
        Assert.Equal(ClearanceStatus.AwaitingReadback, Control.Current?.Status);
        var ticket = Assert.IsType<VoiceReadbackTicket>(bridge.Capture(Control.Current, 1, Now, "channel"));
        if (change != "no-review") Decide(InstructorAction.RecheckReadback);
        if (change == "rebind") { Rebind(); Tick(); }
        if (change == "rebind-before-tick") Rebind();
        if (change == "controller-closed") instructor.Close(Tick);
        if (change == "stale-ticket") Assert.NotNull(bridge.Capture(Control.Current, 2, Now, "replacement"));
        var echo = bridge.SubmitText(ticket, 1, "国航幺两三四 原地等待", Language.ChineseMandarin, Now);
        Assert.Equal(allowed, echo.Accepted);
        Assert.Equal(allowed, Control.Current!.Status == ClearanceStatus.Active);
        Assert.False(bridge.SubmitText(ticket, 1, "CCA1234 hold position", En, Now).Accepted);
    }
}
