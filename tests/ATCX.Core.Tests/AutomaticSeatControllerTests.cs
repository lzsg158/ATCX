using ATCX.Core.Acc;
using ATCX.Core.Continuity;
using ATCX.Core.Control;
using ATCX.Core.Domain;
using ATCX.Speech.VoicePro;
using Xunit;
using Input = ATCX.Core.Continuity.SimulationInput;
using Seat = ATCX.Core.Domain.ControllerPosition;
using Status = ATCX.Core.Acc.AccHandoffStatus;

namespace ATCX.Core.Tests;

// Offline CCA1234 fixtures only. Explicitly separate the source commands,
// receiving stations, pilot echoes and physical observations. No real data.
public sealed class AutomaticSeatControllerTests
{
    private static readonly FlightIdentity Flight = new("ZBAD", "ZSJN", "CCA1234", "A320");
    private static readonly OperationalContext Origin = new("ZBAD", "17L", true, false, true, true, true,
        AuthorityMode.AuthorizedSimulation);
    private static readonly OperationalContext Destination = Origin with { AirportIcao = "ZSJN", ActiveRunway = "19" };
    private static readonly ClearanceInstruction Route = new(ClearanceKind.Route, "R1");
    private static readonly SimulatorSource Sim = new(1, "A320", "Offline CCA1234");
    private const Language En = Language.InternationalEnglish;

    private sealed class Receiver(Seat seat) : ISimulationSeatReceiver
    {
        public Seat Seat => seat;
        public Func<SimulationFrame, Input.Respond?>? Next;
        public Input.Respond? Review(SimulationFrame frame)
        {
            var response = Next;
            Next = null;
            return response?.Invoke(frame);
        }
    }

    private sealed class Source : IVoiceReadbackController
    {
        public Func<SimulationFrame, Input?>? Next;
        public bool Verified = true;
        public int Reviews;
        public Input? Poll(SimulationFrame frame)
        {
            var send = Next;
            Next = null;
            return send?.Invoke(frame);
        }

        public bool VerifyReference(FlightIdentity flight, NavigationEvidence navigation,
            ClearanceInstruction instruction) => Verified && flight == Flight &&
            instruction.Route is "R1" or "SIM-PUSH" or "SIM-OUT" or "SIM-IN" or "SIM-APP";

        public OperationalContext? ReviewReadback(FlightIdentity flight, ClearanceRecord issued, DateTimeOffset now)
        {
            Reviews++;
            return flight == Flight && issued.Instruction == Route && Verified ? Origin : null;
        }
    }

    private readonly Source source = new();
    private readonly Dictionary<Seat, Receiver> receivers = Enum.GetValues<Seat>().ToDictionary(x => x, x => new Receiver(x));
    private readonly FlightContinuityEngine session = new(Flight)
    {
        Navigation = new("ZBAD", "ZSJN", "2612", "2612") { Revision = new(1,1,null, NavigationSource.ImportedSnapshot) },
        Levels = new(2500, 1300)
    };
    private readonly VoiceReadbackBridge bridge;
    private SeatHandoff Seats => bridge.Driver.Automation.Handoffs;
    private ClearanceRecord? Current => bridge.Driver.Automation.Clearances.Current;
    private DateTimeOffset now = DateTimeOffset.UnixEpoch;
    private bool ground = true;
    private int altitude, rate, speed;
    private long sequence, id;

    public AutomaticSeatControllerTests()
    {
        bridge = new(session, new VoiceAutomaticSeatController(source, receivers.Values));
    }

    private void Tick(Func<SimulationFrame, Input?>? command = null)
    {
        now = now.AddSeconds(1);
        session.Navigation = session.Navigation with { }; // Fresh projection, identical revisions.
        session.Inputs.Publish(FlightSource.Simulator, new(now, ground, altitude, rate, speed) { Simulator = Sim }, now);
        source.Next = command;
        bridge.Driver.Tick(now, En);
    }

    private void Respond(Seat by, Status response)
    {
        receivers[by].Next = f => new(f, f.HandoffId, by, response);
        Tick();
    }

    private void Transfer(Seat to)
    {
        if (!Seats.IsPending) Tick();
        Assert.Equal(to, Seats.Target);
        var from = Seats.Owner;
        Tick();
        Assert.Equal(Status.Pending, Seats.Pending!.Status);
        Respond(to, Status.Accepted);
        Assert.Equal(from, Seats.Owner);
        Assert.Equal(Status.Accepted, Seats.Pending!.Status);
        Respond(to, Status.Completed);
        Assert.Equal(to, Seats.Owner);
        Assert.False(Seats.IsPending);
    }

    private void Issue(ClearanceInstruction instruction, OperationalContext context)
    {
        id++;
        if (instruction.Runway is { } strip)
        {
            Tick(f => new Input.Publish(f, new(context, now, now, false)));
            Tick(f => new Input.IssueRunway(f, id, instruction.Kind, strip));
        }
        else Tick(f => new Input.Issue(f, id, instruction, context, instruction.AltitudeFeet is null ? null : f.VerticalOwner));
        Assert.Equal(ClearanceStatus.AwaitingReadback, Current?.Status);
        Tick(f => new Input.Readback(f, id, Flight.Callsign, instruction, context));
        Assert.Equal(ClearanceStatus.Active, Current?.Status);
    }

    private void Finish(OperationalContext context)
    {
        Tick(f => new Input.Finish(f, id, context, Current!.Instruction.AltitudeFeet is null ? null : f.VerticalOwner));
        Assert.Equal(ClearanceStatus.Completed, Current?.Status);
    }

    private void Move(FlightMilestoneKind kind, int knots, OperationalContext? where = null, bool strip = false)
    {
        speed = knots;
        Tick(f => new Input.Movement(f, new(Flight, ++sequence, f.Observation, kind,
            where?.AirportIcao, strip ? where?.ActiveRunway : null)));
    }

    private void Level(ClearanceKind kind, int feet)
    {
        Issue(new(kind, AltitudeFeet: feet), Origin);
        int delta = kind == ClearanceKind.Climb ? 20 : -20;
        while (altitude != feet)
        {
            altitude += delta;
            rate = altitude == feet ? 0 : delta * 60;
            Tick();
        }
        Finish(Origin);
    }

    [Fact]
    public void GateToGateAllSevenHandoffsWithoutScriptedOffers()
    {
        Issue(Route, Origin);
        Finish(Origin);
        Transfer(Seat.Ground);
        Issue(new(ClearanceKind.Pushback, "SIM-PUSH"), Origin);
        Move(FlightMilestoneKind.PushbackStarted, 3, Origin);
        Move(FlightMilestoneKind.PushbackStopped, 0, Origin);
        Finish(Origin);
        Issue(new(ClearanceKind.Taxi, "SIM-OUT"), Origin);
        Move(FlightMilestoneKind.TaxiOutStarted, 8, Origin);
        Move(FlightMilestoneKind.HoldingPoint, 0, Origin);
        Finish(Origin);
        Transfer(Seat.Tower);
        Issue(new(ClearanceKind.Takeoff, Runway: "17L"), Origin);
        Move(FlightMilestoneKind.TakeoffRoll, 110, Origin, true);
        (ground, altitude, rate, speed) = (false, 500, 1200, 170);
        Tick(f => new Input.Publish(f, new(Origin, now, now, false)));
        Tick();
        Tick();
        Assert.Equal(ClearanceStatus.Completed, Current?.Status);
        Transfer(Seat.Departure);
        Level(ClearanceKind.Climb, 2500);
        for (int n = 0; n < 16; n++) Tick();
        Assert.Equal(FlightPhase.Cruise, session.Phase);
        Transfer(Seat.Center);
        Level(ClearanceKind.Descend, 1300);
        Transfer(Seat.Approach);
        Issue(new(ClearanceKind.Approach, "SIM-APP"), Destination);
        Finish(Destination);
        (altitude, rate) = (1100, -500);
        Move(FlightMilestoneKind.ApproachEstablished, 180);
        altitude = 700;
        Move(FlightMilestoneKind.FinalEstablished, 150);
        Transfer(Seat.Tower);
        Issue(new(ClearanceKind.Land, Runway: "19"), Destination);
        (ground, altitude, rate) = (true, 0, 0);
        Move(FlightMilestoneKind.Touchdown, 90, Destination, true);
        Tick(f => new Input.Publish(f, new(Destination, now, now, false)));
        Tick();
        Move(FlightMilestoneKind.RunwayVacated, 10, Destination, true);
        Assert.Equal(ClearanceStatus.Completed, Current?.Status);
        speed = 0;
        Transfer(Seat.Ground);
        Issue(new(ClearanceKind.Taxi, "SIM-IN"), Destination);
        speed = 6;
        Tick();
        Move(FlightMilestoneKind.StandReached, 0, Destination);
        Finish(Destination);
        Move(FlightMilestoneKind.ParkedAtStand, 0, Destination);
        Assert.Equal(FlightPhase.Parked, session.Phase);
        Assert.Equal(7, Seats.Id);
        Assert.Equal(9, Current!.Id);
    }

    [Fact]
    public void ReadbackAndCompletionRemainMandatoryAfterVoiceTicket()
    {
        Tick(f => new Input.Issue(f, ++id, Route, Origin));
        var ticket = bridge.Capture(Current, 1, now, "audio");
        var result = ReadbackScenario.Echo() with { Timestamp = now, Confidence = null };
        Assert.False(bridge.Submit(ticket, 1, result, En, now).Accepted);
        Assert.Equal(0, source.Reviews);
        Tick();
        Assert.False(Seats.IsPending);
        ticket = bridge.Capture(Current, 1, now, "audio");
        Assert.True(bridge.SubmitText(ticket, 1, "CCA1234 route R1", En, now).Accepted);
        Assert.Equal(1, source.Reviews);
        Tick();
        Assert.False(Seats.IsPending);
        Finish(Origin);
        Transfer(Seat.Ground);
        Assert.Equal(ClearanceStatus.Completed, Current?.Status);
    }

    [Theory]
    [InlineData("unverified")]
    [InlineData("revoked")]
    [InlineData("rebind")]
    [InlineData("revision")]
    [InlineData("priority")]
    public void NoReplayedOffersAfterMissingOrSupersededEvidence(string fault)
    {
        if (fault == "unverified")
        {
            source.Verified = false;
            Tick(f => new Input.Issue(f, 1, Route, Origin));
            Assert.Null(Current);
        }
        else
        {
            Issue(Route, Origin);
            if (fault == "revoked")
            {
                source.Verified = false;
                Tick(f => new Input.Finish(f, id, Origin));
                Assert.Equal(ClearanceStatus.Interrupted, Current?.Status);
            }
            else Finish(Origin);
            if (fault == "rebind") session.Inputs.Publish(FlightSource.Simulator, null, now);
            if (fault == "revision") session.Navigation = session.Navigation with
                { Revision = session.Navigation.Revision! with { Plan = 2 } };
            if (fault == "priority") Tick(f => new Input.Link(f, false));
        }
        Tick();
        Tick();
        Assert.False(Seats.IsPending);
        Assert.Equal(Seat.Clearance, Seats.Owner);
    }

    [Theory]
    [InlineData("source")]
    [InlineData("stale")]
    [InlineData("wrong-seat")]
    [InlineData("wrong-id")]
    [InlineData("skip")]
    [InlineData("rebind")]
    [InlineData("fault")]
    public void CannotForgeADecision(string fault)
    {
        Issue(Route, Origin);
        Finish(Origin);
        Tick();
        Assert.Equal(Seat.Ground, Seats.Target);
        var receiver = receivers[Seat.Ground];
        if (fault == "rebind") session.Inputs.Publish(FlightSource.Simulator, null, now);
        receiver.Next = f => fault switch
        {
            "fault" => throw new InvalidOperationException(),
            "stale" => new(f with { }, f.HandoffId, Seat.Ground, Status.Accepted),
            "wrong-seat" => new(f, f.HandoffId, Seat.Tower, Status.Accepted),
            "wrong-id" => new(f, f.HandoffId + 1, Seat.Ground, Status.Accepted),
            "skip" => new(f, f.HandoffId, Seat.Ground, Status.Completed),
            "rebind" => new(f, f.HandoffId, Seat.Ground, Status.Accepted),
            _ => null
        };
        if (fault == "source") Tick(f => new Input.Respond(f, f.HandoffId, Seat.Ground, Status.Accepted));
        else Tick();
        Assert.Equal(Seat.Clearance, Seats.Owner);
        Assert.Equal(fault != "fault", bridge.Driver.Automation.Clearances.Connected);
        if (fault != "fault") Assert.Equal(Status.Pending, Seats.Pending?.Status);
    }

    [Theory]
    [InlineData("busy", true)]
    [InlineData("expired", false)]
    [InlineData("replaced", false)]
    [InlineData("withdrawn", false)]
    public void BriefSourceTrafficCanDeferButNotRenewAProposal(string mode, bool expected)
    {
        Issue(Route, Origin);
        Finish(Origin);
        for (int n = 0; n < (mode == "expired" ? 5 : 2); n++)
        {
            Tick(f => new Input.Publish(f, new(Origin, now, now, false)));
            Assert.False(Seats.IsPending);
        }
        if (mode == "replaced") session.Inputs.Publish(FlightSource.Simulator, null, now);
        if (mode == "withdrawn") Tick(f => new Input.Withdraw(f, "ZBAD", "17L"));
        Tick();
        Assert.Equal(expected, Seats.IsPending);
        Assert.Equal(Seat.Clearance, Seats.Owner);
        Assert.Equal(ClearanceStatus.Completed, Current?.Status);
    }

    [Fact]
    public void RejectionBudgetCannotBeResetByCompletedRoute()
    {
        Issue(Route, Origin);
        Finish(Origin);
        Tick();
        for (int attempt = 1; attempt <= 3; attempt++)
        {
            Assert.Equal(attempt, Seats.Id);
            Respond(Seat.Ground, Status.Rejected);
            for (int i = 0; i < 10; i++) Tick();
        }
        for (int i = 0; i < 70; i++) Tick();
        Assert.False(Seats.IsPending);
        Assert.Equal(3, Seats.Id);
        Assert.Equal(Seat.Clearance, Seats.Owner);
    }
}
