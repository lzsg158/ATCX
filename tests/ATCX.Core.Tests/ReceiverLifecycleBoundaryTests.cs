using ATCX.Core.Acc;
using ATCX.Core.Continuity;
using ATCX.Core.Domain;
using ATCX.Speech.VoicePro;
using Xunit;

namespace ATCX.Core.Tests;

// Two independent simulator mailboxes can reuse all flight, sample, and offer values.
public sealed class ReceiverLifecycleBoundaryTests
{
    private static readonly FlightIdentity Identity = new("ZBAD", "ZSJN", "CCA1234", "A320");
    private static readonly DateTimeOffset At = DateTimeOffset.UnixEpoch;
    private static readonly FlightSample Sample = new(At, true, 20, 0, 0)
        { Simulator = new(1, "A320", "Synthetic") };
    private const ControllerPosition Ground = ControllerPosition.Ground;
    private const Language En = Language.InternationalEnglish;

    private sealed class Window
    {
        public readonly SupervisedSeatDesk Desk = new();
        public readonly FlightContinuityEngine Session = new(Identity);
        public readonly SimulationControllerDriver Driver;
        public SeatHandoff Seats => Driver.Automation.Handoffs;
        public SimulationFrame Snapshot => Assert.IsType<SimulationFrame>(Desk.Displayed);

        public Window()
        {
            Driver = new(Session, new VoiceAutomaticSeatController(
                new InstructorSimulationController(), Desk.Receivers));
            Session.Inputs.Publish(FlightSource.Simulator, Sample, At);
            Tick();
            Driver.Receive("pushing back", En, At);
            Tick();
            Assert.Equal(Ground, Snapshot.Target);
        }

        public void Tick() => Driver.Tick(At, En);

        public void Accept()
        {
            Desk.Dispatch(Snapshot, Ground, AccHandoffStatus.Accepted, Tick);
            Tick();
            Assert.Equal(AccHandoffStatus.Accepted, Snapshot.HandoffStatus);
        }
    }

    [Fact]
    public void IdenticalFlightsCannotExchangeReviewFramesOrReviveAClosedDesk()
    {
        var first = new Window();
        var second = new Window();
        first.Accept();
        second.Accept();
        var archived = first.Snapshot;
        Assert.Equal(archived.HandoffId, second.Snapshot.HandoffId);
        Assert.Same(archived.State.Flight, second.Snapshot.State.Flight);
        Assert.Same(archived.Observation.Sample, second.Snapshot.Observation.Sample);
        second.Desk.Dispatch(archived, Ground, AccHandoffStatus.Completed, second.Tick);
        first.Desk.Close();
        first.Desk.Dispatch(archived, Ground, AccHandoffStatus.Completed, first.Tick);
        first.Tick();
        Assert.Null(first.Desk.Displayed);
        Assert.Equal(ControllerPosition.Clearance, first.Seats.Owner);
        Assert.Equal(ControllerPosition.Clearance, second.Seats.Owner);
        second.Desk.Dispatch(second.Snapshot, Ground, AccHandoffStatus.Completed, second.Tick);
        Assert.Equal(Ground, second.Seats.Owner);
    }

    [Theory]
    [InlineData("closed")]
    [InlineData("aba")]
    [InlineData("actor")]
    [InlineData("conflict")]
    [InlineData("missing-generation")]
    public void AReviewIsNotAQueuedCommandWhenItsSourceOrActorChanges(string change)
    {
        var flight = new Window();
        flight.Accept();
        var shown = flight.Snapshot;
        var by = change == "actor" ? ControllerPosition.Tower : Ground;
        flight.Desk.Dispatch(shown, by, AccHandoffStatus.Completed, () =>
        {
            var inputs = flight.Session.Inputs;
            if (change == "closed") flight.Desk.Close();
            if (change == "aba")
            {
                inputs.Publish(FlightSource.Simulator, null, At);
                inputs.Publish(FlightSource.Simulator, Sample, At);
            }
            if (change == "conflict")
                inputs.Publish(FlightSource.AircraftAdapter, Sample with { OnGround = false }, At);
            if (change == "missing-generation")
            {
                inputs.Publish(FlightSource.Simulator, null, At);
                inputs.Publish(FlightSource.Simulator, Sample with { Simulator = null }, At);
            }
            flight.Tick();
        });
        flight.Session.Inputs.Publish(FlightSource.AircraftAdapter, null, At);
        flight.Tick();
        Assert.Equal(ControllerPosition.Clearance, flight.Seats.Owner);
        Assert.Null(flight.Driver.Automation.Clearances.Current);
    }
}
