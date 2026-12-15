using ATCX.Core.Acc;
using ATCX.Core.Continuity;
using ATCX.Core.Control;
using ATCX.Core.Domain;
using ATCX.Core.Engine;
using Xunit;
using Input = ATCX.Core.Continuity.SimulationInput;

namespace ATCX.Core.Tests;

// All instructions, pilot echoes, receiver responses, sensor frames and reviewed
// references here are separate, explicit offline fixtures. No live data is claimed.
public sealed class SimulationControllerDriverTests
{
    private const Language En = Language.InternationalEnglish;
    private static readonly FlightIdentity Flight = new("ZBAD", "ZSJN", "CCA1234", "A320");
    private static readonly OperationalContext Origin = new("ZBAD", "17L", true, false, true, true, true,
        AuthorityMode.AuthorizedSimulation);
    private static readonly OperationalContext Destination = Origin with { AirportIcao = "ZSJN", ActiveRunway = "19" };
    private static readonly NavigationEvidence Reviewed = new("ZBAD", "ZSJN", "2612", "2612");
    private static readonly ClearanceInstruction Route = new(ClearanceKind.Route, "SIM-R");
    private static readonly ClearanceInstruction Approach = new(ClearanceKind.Approach, "SIM-A");

    // These fixture-only references are not simulator airport geometry or real taxi routes.
    private static readonly ClearanceInstruction Push = new(ClearanceKind.Pushback, "SIM-ZBAD-P");
    private static readonly ClearanceInstruction TaxiOut = new(ClearanceKind.Taxi, "SIM-ZBAD-OUT");
    private static readonly ClearanceInstruction TaxiIn = new(ClearanceKind.Taxi, "SIM-ZSJN-IN");

    private sealed class Fixture : ISimulationController
    {
        public Func<SimulationFrame, Input?>? Next;
        public SimulationFrame? Last;
        public bool FailReview;
        public bool GroundReviewed;
        public NavigationEvidence Verified = Reviewed;
        public Input? Poll(SimulationFrame frame)
        {
            Last = frame;
            var next = Next;
            Next = null;
            return next?.Invoke(frame);
        }

        public bool VerifyReference(FlightIdentity flight, NavigationEvidence navigation, ClearanceInstruction instruction)
        {
            if (FailReview) throw new InvalidOperationException();
            if (flight != Flight || navigation != Verified) return false;
            if (instruction == Route || instruction == Approach) return true;
            if (!GroundReviewed || Last?.Owner != ControllerPosition.Ground) return false;
            return Last.State.Phase switch
            {
                FlightPhase.AtStand => instruction == Push,
                FlightPhase.Pushback => instruction == Push || (Last.State.PushbackComplete && instruction == TaxiOut),
                FlightPhase.TaxiOut => instruction == TaxiOut,
                FlightPhase.TaxiIn => instruction == TaxiIn,
                _ => false
            };
        }
    }

    [Theory]
    [InlineData("2612", "2612", NavigationMode.MatchingLabels)]
    [InlineData("2001", "2001", NavigationMode.MatchingLabels)] // no exact reviewed reference
    [InlineData("2001", "2612", NavigationMode.Mismatch)]
    [InlineData("2612", "2001", NavigationMode.Mismatch)]
    [InlineData(null, "2001", NavigationMode.Partial)]
    [InlineData(null, null, NavigationMode.Unavailable)]
    public void StandToStandThroughHostClockWithExplicitReviewAndReissue(string? plan, string? aircraft,
        NavigationMode expected)
    {
        Replay(Reviewed with { PlanCycle = plan, AircraftCycle = aircraft }, expected, false);
    }

    internal static NavigationEvidence Import(string? cycle, string? onboard, long revision, DateTimeOffset now)
    {
        var plan = FlightPlanCompatibility.Parse(cycle == "broken" ? "{" : cycle is null ? "" :
            System.Text.Json.JsonSerializer.Serialize(new
            {
                origin = new { icao = "ZBAD" }, destination = new { icao = "ZSJN" },
                general = new { airac = cycle }, navlog = new[] { new { ident = "TEST", lat = 1, lon = 2 } }
            }));
        NavigationSnapshot? snapshot = null;
        if (onboard == "broken")
            Assert.Throws<System.Text.Json.JsonException>(() => NavigationSnapshot.Parse("{"));
        else if (onboard != null)
            snapshot = new(Flight, now, onboard, [new("TEST",1,2)], null, null);
        var result = NavigationCompatibility.Assess(Flight, plan, snapshot, null, false, now,
            TrackingMode.Simulator, "2612", revision, revision);
        Assert.NotEmpty(result.NextAction);
        return result.Review.Evidence;
    }

    [Theory]
    [InlineData("2612","2612",NavigationMode.MatchingLabels)]
    [InlineData("2001","2001",NavigationMode.MatchingLabels)]
    [InlineData("2612","2001",NavigationMode.Mismatch)]
    [InlineData("2001","2612",NavigationMode.Mismatch)]
    [InlineData(null,null,NavigationMode.Unavailable)]
    [InlineData("broken","2612",NavigationMode.Partial)]
    [InlineData("2612","broken",NavigationMode.Partial)]
    public void Cca1234NavigationRecoveryReplay(string? plan, string? aircraft, NavigationMode expected) =>
        Replay(Import(plan, aircraft, 1, DateTimeOffset.UnixEpoch), expected, true);

    [Theory]
    [InlineData("2001","2001",NavigationMode.MatchingLabels)]
    [InlineData("2612","2001",NavigationMode.Mismatch)]
    [InlineData("2001","2612",NavigationMode.Mismatch)]
    [InlineData(null,null,NavigationMode.Unavailable)]
    [InlineData("broken","2612",NavigationMode.Partial)]
    [InlineData("2612","broken",NavigationMode.Partial)]
    public void Cca1234PersistentNavigationFromStandThroughGoAroundToParking(
        string? plan, string? aircraft, NavigationMode expected) =>
        Replay(Import(plan, aircraft, 1, DateTimeOffset.UnixEpoch), expected, true, fixedNavigation: true);

    [Fact]
    public void Cca1234SixSeatGateToGateWithGroundClearances() =>
        Replay(Reviewed, NavigationMode.MatchingLabels, disruptions: false, strictGround: true);

    [Fact]
    public void Cca1234SixSeatGateToGateWithGroundClearancesAndRecovery() =>
        Replay(Import("2612", "2612", 1, DateTimeOffset.UnixEpoch), NavigationMode.MatchingLabels,
            disruptions: true, strictGround: true);

    private static void Replay(NavigationEvidence initial, NavigationMode expected, bool disruptions,
        bool fixedNavigation = false, bool strictGround = false)
    {
        long revision = 1;
        // Short synthetic profile so real one-second samples fit the baseline controller window.
        var explicitLevels = disruptions || strictGround;
        var cruise = explicitLevels ? 2500 : 18000;
        var lower = explicitLevels ? 1300 : 6000;
        var session = new FlightContinuityEngine(Flight) { Navigation = initial, Levels = new(cruise, lower) };
        int withheld = 0;
        var contacts = new HashSet<FlightPhase>();
        var fixture = new Fixture { GroundReviewed = strictGround };
        SimulatorSource? simulator = strictGround ? new(1, Flight.Aircraft, "Offline CCA1234") : null;
        var driver = new SimulationControllerDriver(session, fixture);
        var now = DateTimeOffset.UnixEpoch;
        var onGround = true;
        int altitude = 0, rate = 0, speed = 0;
        long seq = 0;
        var phases = new HashSet<FlightPhase>();
        var owners = new HashSet<ControllerPosition>();
        var control = driver.Automation.Clearances;
        var seats = driver.Automation.Handoffs;
        FlightContact? Step(Func<SimulationFrame, Input?>? input = null)
        {
            fixture.Next = input;
            now = now.AddSeconds(1);
            session.Inputs.Publish(FlightSource.Simulator, new(now, onGround, altitude, rate, speed)
                { Simulator = simulator }, now);
            var result = driver.Tick(now, En);
            if (result is not null)
            {
                Assert.False(result.IsOperationalClearance);
                Assert.NotEmpty(result.Message);
                contacts.Add(result.Phase);
            }
            if (fixedNavigation)
            {
                Assert.Same(initial, fixture.Last!.Navigation);
                Assert.Same(initial, session.Navigation);
                Assert.Equal(expected, session.Navigation.Compare(Flight));
                Assert.False(control.Current?.Instruction.Kind is ClearanceKind.Route or ClearanceKind.Approach);
                if (result is not null)
                {
                    Assert.Equal(expected, result.Navigation);
                    if (expected != NavigationMode.MatchingLabels)
                        Assert.Contains("No procedure assigned", result.Message);
                }
            }
            phases.Add(session.Phase);
            owners.Add(seats.Owner);
            return result;
        }

        void Move(FlightMilestoneKind kind, int knots, OperationalContext? strip = null, string? airport = null)
        {
            speed = knots;
            Step(f => new Input.Movement(f, new(Flight, ++seq, f.Observation, kind,
                airport ?? strip?.AirportIcao, strip?.ActiveRunway)));
        }

        void CheckOpen(long id, ClearanceInstruction instruction, ClearanceStatus status)
        {
            var issued = control.Current!;
            Assert.Equal(id, issued.Id);
            Assert.Equal(seats.Owner, issued.Owner);
            Assert.Equal(seats.Id, issued.OwnerRevision);
            Assert.Equal(session.Phase, issued.Phase);
            Assert.Equal(instruction, issued.Instruction);
            Assert.Equal(status, issued.Status);
            Assert.True(control.BlocksHandoff);
        }

        ClearanceRecord OpenGround(long id, ClearanceInstruction instruction, OperationalContext context)
        {
            Assert.Equal(ControllerPosition.Ground, seats.Owner);
            Assert.True(id > control.Current!.Id);
            Step(f => new Input.Issue(f, id, instruction, context));
            CheckOpen(id, instruction, ClearanceStatus.AwaitingReadback);
            if (disruptions)
            {
                Step(f => new Input.Readback(f, id, Flight.Callsign, instruction with { Route = "SIM-WRONG" }, context));
                CheckOpen(id, instruction, ClearanceStatus.AwaitingReadback);
            }
            Step(f => new Input.Readback(f, id, Flight.Callsign, instruction, context));
            CheckOpen(id, instruction, ClearanceStatus.Active);
            return control.Current;
        }

        void FinishGround(ClearanceRecord active, OperationalContext context, FlightPhase phase)
        {
            Assert.Equal(phase, session.Phase);
            Assert.Equal(active with { Phase = phase }, control.Current);
            Assert.Equal(0, fixture.Last!.Observation.Sample!.GroundSpeedKnots);
            Step(f => new Input.Finish(f, active.Id, context));
            Assert.Equal(active.Id, control.Current!.Id);
            Assert.Equal(ClearanceStatus.Completed, control.Current.Status);
            Assert.False(control.BlocksHandoff);
        }

        void Receiver(ControllerPosition to)
        {
            if (!seats.IsPending) Step(f => new Input.Offer(f, to));
            Assert.Equal(to, seats.Target);
            var owner = seats.Owner;
            Step(); // no reply is not acceptance
            Assert.Equal(AccHandoffStatus.Pending, seats.Pending!.Status);
            Step(f => new Input.Respond(f, f.HandoffId, to, AccHandoffStatus.Accepted));
            Assert.Equal(owner, seats.Owner);
            Assert.Equal(AccHandoffStatus.Accepted, seats.Pending!.Status);
            Step(f => new Input.Respond(f, f.HandoffId, to, AccHandoffStatus.Completed));
            Assert.Equal(to, seats.Owner);
        }

        void ReviewedRequest(long id, ClearanceInstruction value, OperationalContext context)
        {
            if (!fixedNavigation) session.Navigation = initial;
            var before = session.Phase;
            var result = Step(f => new Input.Issue(f, id, value, context))!;
            Assert.Equal(expected, result.Navigation);
            if (initial != Reviewed)
            {
                Assert.Contains("request a new review", result.Message);
                Assert.DoesNotContain(value.Route!, result.Message);
                Assert.NotEqual(id, control.Current?.Id);
                Assert.False(control.BlocksHandoff);
                // Leave the request unresolved for a full minute with continuous telemetry.
                var reminded = false;
                for (int i = 0; i < 60; i++)
                {
                    if (Step() is { } waiting && waiting.Message.Contains("Confirm progress", StringComparison.Ordinal))
                    {
                        Assert.Contains("request a new review", waiting.Message);
                        reminded = true;
                    }
                    Assert.NotEqual(id, control.Current?.Id);
                    Assert.Equal(before, session.Phase);
                }
                Assert.True(reminded);
                Assert.Equal(value.Kind, fixture.Last!.AwaitingReview);
                Assert.Contains("位置和意向", driver.Receive("收到", Language.ChineseMandarin, now).Message);
                if (fixedNavigation)
                {
                    // Keep the same unresolved evidence. Track reported movement with
                    // independent runway observations, without approving a procedure.
                    Assert.Equal(before, session.Phase);
                    Assert.NotEqual(id, control.Current?.Id);
                    Assert.Contains("request a new review", driver.Receive("roger", En, now).Message);
                    withheld++;
                    return;
                }
                session.Navigation = disruptions ? Import("2612","2612", ++revision, now) : Reviewed;
                // Explicit synthetic review by the controller, independent of the matching labels.
                fixture.Verified = session.Navigation;
                Step();
                Assert.NotEqual(id, control.Current?.Id);
                Assert.Equal(before, session.Phase);
                Step(f => new Input.Issue(f, ++id, value, context));
            }
            if (disruptions)
            {
                // Even if the external verifier approves a new revision at the same cycle,
                // the pending readback cannot cross the plan replacement.
                var previous = fixture.Last!;
                session.Navigation = fixture.Verified = Import("2612","2612", ++revision, now);
                Step();
                Assert.Equal(ClearanceStatus.Interrupted, control.Current!.Status);
                Assert.Contains("Input declined", Step(_ =>
                    new Input.Readback(previous, id, Flight.Callsign, value, context))!.Message);
                Assert.Equal(ClearanceStatus.Interrupted, control.Current.Status);
                Step(f => new Input.Issue(f, ++id, value, context));
            }
            CheckOpen(id, value, ClearanceStatus.AwaitingReadback);
            Step(f => new Input.Readback(f, id, Flight.Callsign, value, context));
            CheckOpen(id, value, ClearanceStatus.Active);
            Step(f => new Input.Finish(f, id, context));
            Assert.Equal(ClearanceStatus.Completed, control.Current!.Status);
            Assert.Null(fixture.Last!.AwaitingReview);
        }

        void ExplicitLevel(long id, ClearanceKind kind, int feet)
        {
            if (!fixedNavigation) session.Navigation = initial;
            var instruction = new ClearanceInstruction(kind, AltitudeFeet: feet);
            if (disruptions)
            {
                var old = fixture.Last!;
                now = now.AddSeconds(7);
                session.Inputs.Publish(FlightSource.Simulator, null, now);
                var loss = driver.Tick(now, En)!;
                Assert.Equal(TrackingMode.PilotReports, loss.Tracking);
                Assert.Contains("Telemetry unavailable", loss.Message);
                Assert.Equal(expected, loss.Navigation);
                Assert.False(control.Current?.Status is ClearanceStatus.Active or ClearanceStatus.AwaitingReadback);
                session.Inputs.Publish(FlightSource.Simulator, new(now.AddSeconds(-1), false, altitude, rate, speed), now);
                Assert.Equal(TrackingMode.PilotReports, session.Inputs.Observe(now).Mode);
                Assert.NotEmpty(driver.Receive("收到", Language.ChineseMandarin, now).Message);
                if (simulator != null) simulator = simulator with { Generation = simulator.Generation + 1 };
                Assert.Contains("Input declined", Step(_ => new Input.Issue(old, id, instruction, Origin))!.Message);
                Assert.NotEqual(id, control.Current?.Id);
                // The current vertical owner must explicitly sign the new instruction.
                Assert.Contains("Input declined", Step(f => new Input.Issue(f, id, instruction, Origin))!.Message);
            }
            var issued = Step(f => new Input.Issue(f, id, instruction, Origin, f.VerticalOwner));
            Assert.Contains(feet.ToString(), issued!.Message);
            CheckOpen(id, instruction, ClearanceStatus.AwaitingReadback);
            var accepted = Step(f => new Input.Readback(f, id, Flight.Callsign, instruction, Origin));
            Assert.Contains("Correct readback", accepted!.Message);
            CheckOpen(id, instruction, ClearanceStatus.Active);
            if (disruptions)
            {
                Step(f => new Input.Finish(f, id, Origin, f.VerticalOwner));
                Assert.Equal(ClearanceStatus.Active, control.Current!.Status);
            }
            var direction = kind == ClearanceKind.Climb ? 1 : -1;
            var startingAltitude = altitude;
            var samples = Math.Abs(feet - altitude) / 20;
            Assert.True(samples > 3);
            for (var i = 1; i <= samples; i++)
            {
                altitude += direction * 20;
                rate = altitude == feet ? 0 : direction * 1200;
                var call = Step();
                Assert.Equal(startingAltitude + direction * i * 20, fixture.Last!.Observation.Sample!.AltitudeFeet);
                if (i == 1) Assert.Equal(ClearanceStatus.Active, control.Current!.Status);
                Assert.Equal(ClearanceStatus.Active, control.Current!.Status);
                Assert.Equal(id, control.Current.Id);
                Assert.NotNull(control.GetVerifiedAltitude(now));
            }
            Assert.Equal(feet, altitude);
            Step(f => new Input.Finish(f, id, Origin, f.VerticalOwner));
            Assert.Equal(ClearanceStatus.Completed, control.Current!.Status);
            Assert.Equal(kind == ClearanceKind.Climb ? FlightPhase.Climb : FlightPhase.Descent, session.Phase);
        }

        ReviewedRequest(1, Route, Origin);
        Receiver(ControllerPosition.Ground);
        // Route reissue can use IDs 1..3. Reserve 4 and 5 for the two Ground legs.
        var originAirport = strictGround ? Flight.Origin : null;
        var push = strictGround ? OpenGround(4, Push, Origin) : null;
        Move(FlightMilestoneKind.PushbackStarted, 3, airport: originAirport);
        if (push is not null) Assert.Equal(push with { Phase = FlightPhase.Pushback }, control.Current);
        Move(FlightMilestoneKind.PushbackStopped, 0, airport: originAirport);
        if (push is not null)
        {
            Assert.True(session.Capture(now).PushbackComplete);
            FinishGround(push, Origin, FlightPhase.Pushback);
        }
        var outbound = strictGround ? OpenGround(5, TaxiOut, Origin) : null;
        Move(FlightMilestoneKind.TaxiOutStarted, 8, airport: originAirport);
        if (outbound is not null) Assert.Equal(outbound with { Phase = FlightPhase.TaxiOut }, control.Current);
        Move(FlightMilestoneKind.HoldingPoint, 0, airport: originAirport);
        if (outbound is not null)
        {
            Assert.True(session.Capture(now).AtHoldingPoint);
            FinishGround(outbound, Origin, FlightPhase.TaxiOut);
        }
        Receiver(ControllerPosition.Tower);
        var takeoffId = strictGround ? 7 : 4;
        if (!strictGround || disruptions)
            Assert.Contains("Runway clearance withheld",
                Step(f => new Input.IssueRunway(f, takeoffId - 1, ClearanceKind.Takeoff, "17L"))!.Message);
        Assert.Equal(RunwayStatus.Unknown, driver.Automation.Runway.Inspect("ZBAD", "17L", now));
        Step(f => new Input.Publish(f, new(Origin, now, now, false)));
        Step(f => new Input.IssueRunway(f, takeoffId, ClearanceKind.Takeoff, "17L"));
        var takeoff = new ClearanceInstruction(ClearanceKind.Takeoff, Runway: "17L");
        CheckOpen(takeoffId, takeoff, ClearanceStatus.AwaitingReadback);
        Step(f => new Input.Readback(f, takeoffId, Flight.Callsign, takeoff, Origin));
        CheckOpen(takeoffId, takeoff, ClearanceStatus.Active);
        Move(FlightMilestoneKind.TakeoffRoll, 110, Origin);
        Assert.Equal(ClearanceStatus.Executing, control.Current!.Status);
        (onGround, altitude, rate, speed) = (false, 500, 1200, 170);
        Step(f => new Input.Publish(f, new(Origin, now, now, false)));
        Step();
        Step();
        Assert.Equal(FlightPhase.Climb, session.Phase);
        Assert.Equal(ClearanceStatus.Completed, control.Current.Status);
        Receiver(ControllerPosition.Departure);
        if (explicitLevels) ExplicitLevel(10, ClearanceKind.Climb, cruise);
        (altitude, rate) = (cruise, 0);
        for (int i = 0; i < 16; i++) Step();
        Assert.Equal(FlightPhase.Cruise, session.Phase);
        Receiver(ControllerPosition.Center);
        if (explicitLevels) ExplicitLevel(11, ClearanceKind.Descend, lower);
        else
        {
            (altitude, rate) = (17000, -1200);
            Step();
            Step();
            Step();
        }
        Assert.Equal(FlightPhase.Descent, session.Phase);
        Receiver(ControllerPosition.Approach);
        ReviewedRequest(20, Approach, Destination);
        (altitude, rate) = (explicitLevels ? 1100 : 4000, -500);
        Move(FlightMilestoneKind.ApproachEstablished, 180);
        altitude = explicitLevels ? 700 : 1400;
        Move(FlightMilestoneKind.FinalEstablished, 150);
        Receiver(ControllerPosition.Tower);
        if (disruptions)
        {
            Step(f => new Input.Publish(f, new(Destination, now, now, false)));
            Step(f => new Input.IssueRunway(f, 30, ClearanceKind.Land, "19"));
            Assert.Equal(ClearanceStatus.AwaitingReadback, control.Current!.Status);
            rate = 800;
            Move(FlightMilestoneKind.GoAround, 160);
            Assert.True(session.InGoAround);
            Assert.Equal(ClearanceStatus.Interrupted, control.Current.Status);
            Assert.NotEmpty(driver.Receive("roger", En, now).Message);
            rate = -400;
            Move(FlightMilestoneKind.ApproachEstablished, 175);
            Assert.False(session.InGoAround);
            Receiver(ControllerPosition.Approach);
            ReviewedRequest(31, Approach, Destination);
            Move(FlightMilestoneKind.FinalEstablished, 150);
            Receiver(ControllerPosition.Tower);
        }
        Step(f => new Input.Publish(f, new(Destination, now, now, false)));
        Step(f => new Input.IssueRunway(f, 40, ClearanceKind.Land, "19"));
        var landing = new ClearanceInstruction(ClearanceKind.Land, Runway: "19");
        CheckOpen(40, landing, ClearanceStatus.AwaitingReadback);
        Step(f => new Input.Readback(f, 40, Flight.Callsign, landing, Destination));
        CheckOpen(40, landing, ClearanceStatus.Active);
        (onGround, altitude, rate, speed) = (true, 0, 0, 90);
        Move(FlightMilestoneKind.Touchdown, 90, Destination);
        Step(f => new Input.Publish(f, new(Destination, now, now, false)));
        Step();
        Assert.Equal(FlightPhase.Landing, session.Phase);
        Assert.Equal(ClearanceStatus.Executing, control.Current.Status);
        Move(FlightMilestoneKind.RunwayVacated, 10, Destination);
        Assert.Equal(ClearanceStatus.Completed, control.Current.Status);
        if (strictGround) speed = 0; // Stop clear of the runway while awaiting Ground.
        Receiver(ControllerPosition.Ground);
        if (strictGround)
        {
            Assert.Equal(FlightPhase.TaxiIn, session.Phase);
            var inbound = OpenGround(41, TaxiIn, Destination);
            speed = 6;
            Step();
            Assert.Equal(inbound, control.Current);
            // A bound stand observation precedes controller closure; parking is a separate event.
            Move(FlightMilestoneKind.StandReached, 0, airport: Flight.Destination);
            FinishGround(inbound, Destination, FlightPhase.TaxiIn);
        }
        Move(FlightMilestoneKind.ParkedAtStand, 0, airport: strictGround ? Flight.Destination : null);
        Assert.Equal(FlightPhase.Parked, session.Phase);
        Assert.Equal(Enum.GetValues<FlightPhase>().Length, phases.Count);
        Assert.Equal(6, owners.Count);
        if (fixedNavigation)
        {
            Assert.Equal(3, withheld); // Route and both approach attempts
            Assert.Same(initial, session.Navigation);
            Assert.Equal(Enum.GetValues<FlightPhase>().Length, contacts.Count);
        }
    }

    [Fact]
    public void AnonymousSimulatorSampleCannotCompleteGroundClearanceThroughDriver()
    {
        var now = DateTimeOffset.UnixEpoch;
        var session = new FlightContinuityEngine(Flight) { Navigation = Reviewed };
        var fixture = new Fixture { GroundReviewed = true };
        var driver = new SimulationControllerDriver(session, fixture);
        var control = driver.Automation.Clearances;
        FlightContact? Send(Func<SimulationFrame, Input> next)
        {
            now = now.AddSeconds(1);
            // A fresh stationary sample, but no generation, aircraft or event binding.
            session.Inputs.Publish(FlightSource.Simulator, new(now, true, 0, 0, 0), now);
            fixture.Next = next;
            return driver.Tick(now, En);
        }

        const ControllerPosition ground = ControllerPosition.Ground;
        Send(f => new Input.Offer(f, ground));
        Send(f => new Input.Respond(f, f.HandoffId, ground, AccHandoffStatus.Accepted));
        Send(f => new Input.Respond(f, f.HandoffId, ground, AccHandoffStatus.Completed));
        Assert.Equal(ground, driver.Automation.Handoffs.Owner);
        Send(f => new Input.Issue(f, 1, Push, Origin));
        Assert.Equal(ClearanceStatus.AwaitingReadback, control.Current!.Status);
        Send(f => new Input.Readback(f, 1, Flight.Callsign, Push, Origin));
        var active = control.Current;
        Assert.Equal(ClearanceStatus.Active, active.Status);
        Assert.Contains("Input declined", Send(f => new Input.Finish(f, 1, Origin))!.Message);
        Assert.Equal(active, control.Current);
        Assert.True(control.BlocksHandoff);
        Assert.Equal(FlightPhase.AtStand, session.Phase);
    }

    [Fact]
    public void NoProviderAndStaleOrFaultedInputsCannotManufactureAuthorization()
    {
        var now = DateTimeOffset.UnixEpoch;
        var session = new FlightContinuityEngine(Flight) { Navigation = Reviewed };
        session.Inputs.Publish(FlightSource.Simulator, new(now, true, 0, 0, 0), now);
        var advisory = new SimulationControllerDriver(new(Flight));
        Assert.Contains("No simulation controller", advisory.Tick(now, En)!.Message);
        Assert.Null(advisory.Automation.Clearances.Current);
        var source = new Fixture { FailReview = true };
        var driver = new SimulationControllerDriver(session, source);
        var control = driver.Automation.Clearances;
        source.Next = f => new Input.Issue(f, 1, Route, Origin);
        Assert.Contains("Verification unavailable", driver.Tick(now, En)!.Message);
        var stale = source.Last!;
        source.FailReview = false;
        source.Next = _ => new Input.Issue(stale, 1, Route, Origin);
        Assert.Contains("Input declined", driver.Tick(now, En)!.Message);
        Assert.Null(control.Current);
        source.Next = f => new Input.Issue(f, 2, Route, Origin);
        driver.Tick(now, En);
        driver.Receive("roger", En, now);
        Assert.Equal(ClearanceStatus.AwaitingReadback, control.Current!.Status);
        source.Next = f => new Input.Readback(f, 2, Flight.Callsign, Route with { Route = "OTHER" }, Origin);
        Assert.Contains("Incorrect readback", driver.Tick(now, En)!.Message);
        source.Next = _ => throw new InvalidOperationException();
        Assert.Contains("Radio lost", driver.Tick(now, En)!.Message);
        Assert.Equal(ClearanceStatus.Interrupted, control.Current.Status);
        source.Next = f => new Input.Link(f, true);
        Assert.Contains("Radio restored", driver.Tick(now.AddSeconds(1), En)!.Message);
        Assert.Equal(ClearanceStatus.Interrupted, control.Current.Status);
        source.Next = f => new Input.Issue(f, 3, Route, Origin);
        driver.Tick(now.AddSeconds(2), En);
        Assert.Equal(ClearanceStatus.AwaitingReadback, control.Current.Status);
    }
}
