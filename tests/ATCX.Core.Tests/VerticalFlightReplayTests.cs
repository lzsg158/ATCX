using ATCX.Core.Acc;
using ATCX.Core.Continuity;
using ATCX.Core.Control;
using ATCX.Core.Domain;
using ATCX.Core.Vertical;
using Xunit;
using Input = ATCX.Core.Continuity.SimulationInput;

namespace ATCX.Core.Tests;

// Time-compressed scenario. All performance, restrictions, runway and controller
// data are fictional, not claims about A320, MSFS, real airports or AIRAC currency.
public sealed class VerticalFlightReplayTests
{
    private static readonly FlightIdentity Flight = new("ZBAD", "ZSJN", "CCA1234", "A320");
    private static readonly OperationalContext Origin = new("ZBAD", null, true, false, true, true, true,
        AuthorityMode.AuthorizedSimulation);
    private static readonly OperationalContext Destination = Origin with { AirportIcao = "ZSJN", ActiveRunway = "09" };
    private const Language En = Language.InternationalEnglish;

    private sealed class SyntheticSource(bool reviewed) : ISimulationController, IVerticalSimulationSource
    {
        private static readonly AircraftVerticalPerformanceProfile Profile = new("A320", 60000, 70000,
            [new(0, 60000, 1500, 1200), new(0, 70000, 1500, 1200),
             new(20000, 60000, 1500, 1200), new(20000, 70000, 1500, 1200)],
            new("fictional grid", "test-only", "v1", PerformanceUnits.FeetKgKnotsFpm, PerformanceSource.Synthetic));

        public Func<SimulationFrame, Input?>? Next;
        public double Distance = 180;
        public Input? Poll(SimulationFrame frame)
        {
            var next = Next;
            Next = null;
            return next?.Invoke(frame);
        }

        public bool VerifyReference(FlightIdentity flight, NavigationEvidence nav, ClearanceInstruction instruction)
            => false; // No simulator procedure assignment in this replay.

        public VerticalSimulationEvidence Observe(VerticalSimulationFrame frame)
        {
            var cycle = frame.Navigation.PlanCycle;
            var at = frame.EvaluatedAt;
            (ProcedureConstraintResult? Result, ProcedureCrossingObservation? Observation) crossing =
                frame.Phase is FlightPhase.Descent or FlightPhase.Approach
                    ? SyntheticProcedureConstraints.Evaluate(frame,
                        frame.Phase == FlightPhase.Descent ? ProcedureKind.Star : ProcedureKind.Approach,
                        "MIN:2000FT", "MAX:210KT")
                    : default;
            return new(frame, at, reviewed, true, true, 0, Distance, 190, crossing.Result, Profile,
                reviewed ? new("A320", "synthetic-1", "ZSJN", cycle!, 65000, 0, 0) : null,
                Crossing: crossing.Observation);
        }
    }

    [Theory]
    [InlineData("2612", "2612", true)]
    [InlineData("2001", "2001", true)] // separately reviewed synthetic legacy reference
    [InlineData("2001", "2001", false)] // matching labels alone are not authority
    [InlineData("2001", "2612", false)]
    [InlineData("2612", "2001", false)]
    [InlineData(null, null, false)]
    public void Cca1234ZbadToZsjnA320ClimbThroughTouchdown(string? plan, string? aircraft, bool reviewed)
    {
        var source = new SyntheticSource(reviewed);
        var now = DateTimeOffset.UnixEpoch;
        var session = new FlightContinuityEngine(Flight)
        {
            Navigation = new(Flight.Origin, Flight.Destination, plan, aircraft),
            Levels = new(18000, 6000)
        };
        for (var i = 1; i <= (int)FlightPhase.Climb; i++) session.Report((FlightPhase)i, now, En);
        var driver = new SimulationControllerDriver(session, source, resumedAt: now);
        var a = driver.Automation;
        var c = a.Clearances;
        var seats = a.Handoffs;
        int altitude = 7000, rate = 1200, speed = 240;
        bool ground = false;
        long sequence = 0;

        VerticalSimulationReport Step(Func<SimulationFrame, Input?>? action = null, bool dropout = false)
        {
            now = now.AddSeconds(1);
            source.Next = action;
            session.Inputs.Publish(FlightSource.Simulator, dropout ? null : new(now, ground, altitude, rate, speed), now);
            var call = driver.Tick(now, En);
            if (call is not null) Assert.False(call.IsOperationalClearance);
            var report = a.EvaluateVertical(now, source);
            Assert.False(report.IsClearance || report.Compliance.Plan.IsClearance || report.Tod?.IsClearance == true);
            return report;
        }

        void HandOff(ControllerPosition to)
        {
            if (!seats.IsPending) Step(f => new Input.Offer(f, to));
            var from = seats.Owner;
            Assert.Equal(to, seats.Target);
            Step(f => new Input.Respond(f, f.HandoffId, to, AccHandoffStatus.Accepted));
            Assert.Equal(from, seats.Owner);
            Step(f => new Input.Respond(f, f.HandoffId, to, AccHandoffStatus.Completed));
            Assert.Equal(to, seats.Owner);
        }

        VerticalSimulationReport Move(FlightMilestoneKind kind) =>
            Step(f => new Input.Movement(f, new(Flight, ++sequence, f.Observation, kind,
                kind == FlightMilestoneKind.Touchdown ? "ZSJN" : null,
                kind == FlightMilestoneKind.Touchdown ? "09" : null)));

        VerticalSimulationReport Acknowledge(long id, ClearanceInstruction instruction, OperationalContext context)
        {
            Assert.Equal(ClearanceStatus.AwaitingReadback, c.Current!.Status);
            Assert.Null(c.GetVerifiedAltitude(now));
            var result = Step(f => new Input.Readback(f, id, "CCA1234", instruction, context));
            Assert.Equal(id, c.GetVerifiedAltitude(now)!.Id);
            return result;
        }

        var climb = new ClearanceInstruction(ClearanceKind.Climb, AltitudeFeet: 18000);
        var maintain = new ClearanceInstruction(ClearanceKind.Maintain, AltitudeFeet: 18000);
        var descend = new ClearanceInstruction(ClearanceKind.Descend, AltitudeFeet: 6000);
        Assert.True(Step().Compliance.Alerts.HasFlag(VerticalComplianceAlert.NoClearance));
        Step(f => new Input.Issue(f, 1, climb, Origin, f.VerticalOwner));
        var upward = Acknowledge(1, climb, Origin);
        Assert.Equal(reviewed, upward.Compliance.Plan.EstimatedMinutesToTargetAltitude.HasValue);

        (altitude, rate) = (18000, 0);
        Step(f => new Input.Finish(f, 1, Origin, f.VerticalOwner));
        Assert.Equal(ClearanceStatus.Completed, c.Current!.Status);
        for (var i = 1; i < 16; i++) Step();
        Assert.Equal(FlightPhase.Cruise, session.Phase);
        HandOff(ControllerPosition.Center);
        Step(f => new Input.Issue(f, 2, maintain, Destination, f.VerticalOwner));
        var cruise = Acknowledge(2, maintain, Destination);
        Assert.Equal(CruiseAltitudeStatus.OnTarget, cruise.Compliance.Cruise!.Status);
        if (reviewed)
        {
            Assert.Equal(60d, cruise.Tod!.EstimatedTopOfDescentNm!.Value, 6);
            Assert.Equal(30d, cruise.Tod.EstimatedMinutesToTod!.Value, 6);
        }
        else Assert.Null(cruise.Tod);

        var lost = Step(dropout: true);
        Assert.True(lost.Compliance.Alerts.HasFlag(VerticalComplianceAlert.TelemetryUnavailable));
        Assert.Null(lost.Tod);
        Assert.Null(c.GetVerifiedAltitude(now));
        Assert.Contains("Telemetry unavailable", driver.Receive("request descent", En, now).Message);
        Assert.True(c.Connected); // a telemetry gap isn't loss of radio
        Step(f => new Input.Link(f, false));
        Step(f => new Input.Link(f, true));
        Assert.True(c.Connected);
        source.Distance = 59;
        var atTod = Step();
        Assert.Equal(reviewed ? 0d : (double?)null, atTod.Tod?.EstimatedMinutesToTod);
        Assert.Null(c.GetVerifiedAltitude(now));
        Assert.Equal(FlightPhase.Cruise, session.Phase);

        Step(f => new Input.Issue(f, 3, descend, Destination, f.VerticalOwner));
        Acknowledge(3, descend, Destination);
        var amended = descend with { AltitudeFeet = 8000 };
        Step(f => new Input.AmendAltitude(f, 3, 4, amended, Destination, f.VerticalOwner!));
        Step(f => new Input.Readback(f, 3, "CCA1234", descend, Destination));
        Acknowledge(4, amended, Destination);
        Step(f => new Input.Cancel(f, 4, f.VerticalOwner));
        Assert.Null(c.GetVerifiedAltitude(now));
        Assert.False(driver.Receive("request descent", En, now).IsOperationalClearance);
        Assert.Null(c.GetVerifiedAltitude(now));

        // Remain level until the new Center instruction is read back in Cruise.
        Step(f => new Input.Issue(f, 5, descend, Destination, f.VerticalOwner));
        var descent = Acknowledge(5, descend, Destination);
        Assert.Equal(FlightPhase.Cruise, session.Phase);
        rate = -1200;
        for (int i = 0; i < 3; i++)
        {
            altitude -= 20;
            descent = Step();
            Assert.False(descent.Compliance.Alerts.HasFlag(VerticalComplianceAlert.UnauthorizedDescent));
            Assert.Equal(5, c.GetVerifiedAltitude(now)!.Id);
        }
        Assert.Equal(FlightPhase.Descent, session.Phase);
        Assert.Equal(!reviewed, descent.Compliance.Alerts.HasFlag(VerticalComplianceAlert.ConstraintsUnavailable));

        // Incomplete traffic: a crossing remains visible but cannot replace the clearance.
        var sample = session.Inputs.Observe(now).Sample!;
        var own = SimConnectAccTrackAdapter.FromOwnAircraft(0, 0, sample.AltitudeFeet, 190, 90,
            sample.At, Flight.Callsign, verticalSpeedFpm: sample.VerticalSpeedFpm)
            with { GroundSpeedKnots = sample.GroundSpeedKnots };
        var other = SimConnectAccTrackAdapter.FromNearbyAircraft(7, "SYN7", 0, .025,
            sample.AltitudeFeet - 3000, sample.GroundSpeedKnots, 90, sample.At, verticalSpeedFpm: 0);
        var radar = new AccRadarAutomationMonitor(new AccSectorDirectory([]));
        var view = radar.Evaluate([own, other], now, null);
        Assert.NotNull(Assert.Single(view.Conflicts).VerticalOverlap);
        Assert.Empty(view.ControlAdvisories!);
        Assert.Equal(AccResolutionStatus.Unavailable, radar.Resolution!.Status);
        Assert.Equal(5, c.GetVerifiedAltitude(now)!.Id);
        Step(f => new Input.Finish(f, 5, Destination, f.VerticalOwner));
        Assert.Equal(5, c.GetVerifiedAltitude(now)!.Id); // still above target
        (altitude, rate, speed) = (6000, 0, 180);
        Step(f => new Input.Finish(f, 5, Destination, f.VerticalOwner));
        Assert.Equal(ClearanceStatus.Completed, c.Current.Status);
        HandOff(ControllerPosition.Approach);

        Move(FlightMilestoneKind.ApproachEstablished);
        Assert.Equal(FlightPhase.Approach, session.Phase);
        var lower = descend with { AltitudeFeet = 2500 };
        Step(f => new Input.Issue(f, 6, lower, Destination, f.VerticalOwner));
        var approach = Acknowledge(6, lower, Destination);
        Assert.Equal(!reviewed, approach.Compliance.Alerts.HasFlag(VerticalComplianceAlert.ConstraintsUnavailable));
        (altitude, rate) = (4500, -500);
        Assert.False(Step().Compliance.Alerts.HasFlag(VerticalComplianceAlert.UnauthorizedDescent));
        rate = 800;
        var missed = Move(FlightMilestoneKind.GoAround);
        Assert.True(missed.AwaitingReentry);
        Assert.Null(missed.Tod);
        Assert.Null(missed.Compliance.Plan.EstimatedDescentRateFpm);
        Assert.Null(c.GetVerifiedAltitude(now));
        HandOff(ControllerPosition.Departure);
        Assert.Equal(FlightPhase.Climb, session.Phase);
        var missedClimb = climb with { AltitudeFeet = 5500 };
        Step(f => new Input.Issue(f, 7, missedClimb, Destination, f.VerticalOwner));
        Assert.True(Acknowledge(7, missedClimb, Destination).AwaitingReentry);
        (altitude, rate) = (5500, 0);
        var level = maintain with { AltitudeFeet = 5500 };
        Step(f => new Input.AmendAltitude(f, 7, 8, level, Destination, f.VerticalOwner!));
        Assert.True(Acknowledge(8, level, Destination).AwaitingReentry);
        Step(f => new Input.Cancel(f, 8, f.VerticalOwner));
        Assert.Null(c.GetVerifiedAltitude(now));
        Move(FlightMilestoneKind.ApproachEstablished);
        HandOff(ControllerPosition.Approach);
        Assert.True(Step().AwaitingReentry);
        var reentry = Step(f => new Input.ReviewVertical(f, f.VerticalOwner!));
        Assert.False(reentry.AwaitingReentry);
        Assert.Null(c.GetVerifiedAltitude(now));
        Step(f => new Input.Issue(f, 9, lower, Destination, f.VerticalOwner));
        Acknowledge(9, lower, Destination);
        (altitude, rate, speed) = (2500, 0, 150);
        Move(FlightMilestoneKind.FinalEstablished);
        Assert.Equal(FlightPhase.Final, session.Phase);
        Assert.Null(c.GetVerifiedAltitude(now));
        HandOff(ControllerPosition.Tower);

        Step(f => new Input.Publish(f, new(Destination, now, now, false)));
        Step(f => new Input.IssueRunway(f, 10, ClearanceKind.Land, "09"));
        Step(f => new Input.Readback(f, 10, "CCA1234", new(ClearanceKind.Land, Runway: "09"), Destination));
        Assert.Equal(ClearanceStatus.Active, c.Current!.Status);
        (ground, altitude, speed) = (true, 0, 90);
        Move(FlightMilestoneKind.Touchdown);
        Step(f => new Input.Publish(f, new(Destination, now, now, false)));
        var landing = Step();
        Assert.Equal(FlightPhase.Landing, session.Phase);
        Assert.Equal(ClearanceStatus.Executing, c.Current.Status);
        Assert.Null(c.GetVerifiedAltitude(now));
        Assert.False(landing.AwaitingReentry);
        Assert.Null(landing.Tod?.EstimatedMinutesToTod);
        Assert.Equal(VerticalAdvisoryStatus.NotApplicable, landing.Compliance.Plan.Status);
    }
}
