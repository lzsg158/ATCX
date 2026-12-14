using ATCX.Core.Continuity;
using ATCX.Core.Control;
using ATCX.Core.Domain;
using ATCX.Core.Engine;
using Xunit;

namespace ATCX.Core.Tests;

public sealed class ContinuousFlightTests
{
    private static readonly FlightIdentity Flight = new("ZBAD", "ZSJN", "CCA1234", "A320");
    private static readonly DateTimeOffset Start = DateTimeOffset.UnixEpoch;
    private const Language En = Language.InternationalEnglish;
    private const Language Zh = Language.ChineseMandarin;
    private static readonly OperationalContext Origin = new("ZBAD", "17L", true, false, true, true, true,
        AuthorityMode.AuthorizedSimulation);

    // All movement, reviewed references, clearances, runway/traffic evidence and times
    // are offline simulator fixtures. No live aircraft, API or airport geometry is used.
    [Theory]
    [InlineData("2001", "2001", NavigationMode.MatchingLabels)]
    [InlineData("2001", "2610", NavigationMode.Mismatch)]
    [InlineData("2610", "2001", NavigationMode.Mismatch)]
    [InlineData(null, null, NavigationMode.Unavailable)]
    [InlineData(null, "2001", NavigationMode.Partial)]
    public void Cca1234AutomatedMilestonesAndTelemetryFromStandToStand(string? cycle, string? onboard,
        NavigationMode expected)
    {
        var json = cycle is null ? "{broken" :
            System.Text.Json.JsonSerializer.Serialize(new
            {
                origin = new { icao_code = "ZBAD" }, destination = new { icao_code = "ZSJN" },
                general = new { airac = cycle }
            });
        var session = new FlightContinuityEngine(Flight)
        {
            Levels = new(18000, 6000),
            Navigation = NavigationEvidence.FromPlanJson(json) with { AircraftCycle = onboard }
        };
        var destination = Origin with { AirportIcao = "ZSJN", ActiveRunway = "19" };
        var host = new FlightAutomation(session, x => x.Route is "T1" or "P1" or "A1" or "AP1");
        var now = Start;
        var phases = new HashSet<FlightPhase>();
        var owners = new HashSet<ControllerPosition> { host.Handoffs.Owner };
        long seq = 0, instructionId = 0;

        FlightContact? Frame(bool ground, int altitude, int rate, int speed, FlightMilestoneKind? kind = null,
            OperationalContext? strip = null)
        {
            now = now.AddSeconds(1);
            var frame = new FlightSample(now, ground, altitude, rate, speed);
            session.Inputs.Publish(FlightSource.Simulator, frame, now);
            var call = kind is { } milestone
                ? host.Observe(new(Flight, ++seq, session.Inputs.Observe(now), milestone,
                    strip?.AirportIcao, strip?.ActiveRunway), now, Zh)
                : host.Tick(now, En);
            if (call is not null)
            {
                Assert.Equal(expected, call.Navigation);
                Assert.False(call.IsOperationalClearance);
                phases.Add(call.Phase);
            }
            return call;
        }

        void Transfer(ControllerPosition next)
        {
            if (!host.Handoffs.IsPending) Assert.True(host.Offer(next, now));
            Assert.Equal(next, host.Handoffs.Target);
            long id = host.Handoffs.Id;
            Assert.False(host.Complete(id, next, now));
            Assert.True(host.Accept(id, next, now));
            Assert.True(host.Complete(id, next, now));
            Assert.Equal(next, host.Handoffs.Owner);
            owners.Add(next);
        }

        void Exercise(ClearanceInstruction instruction, OperationalContext context)
        {
            var id = ++instructionId;
            var c = host.Clearances;
            if (instruction.Kind is ClearanceKind.Takeoff or ClearanceKind.Land)
            {
                Assert.False(c.TryIssueRunway(id, instruction.Kind, instruction.Runway!, host.Runway, now));
                Assert.True(host.Runway.Publish(new(context, now, now, false), now));
                Assert.True(c.TryIssueRunway(id, instruction.Kind, instruction.Runway!, host.Runway, now));
            }
            else if (instruction.Kind is ClearanceKind.Route or ClearanceKind.Approach &&
                     expected != NavigationMode.MatchingLabels)
            {
                // Observe the aircraft without creating a route or approach permission.
                Assert.False(c.TryIssue(id, instruction, context, now));
                Assert.False(c.BlocksHandoff);
                return;
            }
            else Assert.True(c.TryIssue(id, instruction, context, now));
            Assert.True(c.TryReadback(id, Flight.Callsign, instruction, context, now));
            if (instruction.Kind is ClearanceKind.Takeoff or ClearanceKind.Land)
            {
                var confirmation = host.Tick(now, En)!;
                Assert.Contains("Correct readback", confirmation.Message);
                Assert.DoesNotContain("Runway status unverified", confirmation.Message);
                Assert.False(confirmation.IsOperationalClearance);
                Assert.False(c.TryComplete(id, context, now));
                Assert.Equal(ClearanceStatus.Active, c.Current!.Status);
                Assert.Equal(RunwayStatus.Reserved, host.Runway.Inspect(context.AirportIcao!, instruction.Runway!, now));
            }
            else if (instruction.AltitudeFeet.HasValue)
            {
                Assert.False(c.TryComplete(id, context, now));
                Assert.Equal(id, c.GetVerifiedAltitude(now)!.Id);
            }
            else Assert.True(c.TryComplete(id, context, now));
            Assert.False(c.Current!.IsOperationalClearance);
        }

        Assert.Equal(FlightPhase.AtStand, Frame(true, 0, 0, 0)!.Phase);
        Exercise(new(ClearanceKind.Route, "T1"), Origin);
        Transfer(ControllerPosition.Ground);
        Exercise(new(ClearanceKind.Pushback, "P1"), Origin);
        Frame(true, 0, 0, 3, FlightMilestoneKind.PushbackStarted);
        Frame(true, 0, 0, 0, FlightMilestoneKind.PushbackStopped);
        Exercise(new(ClearanceKind.Taxi, "A1"), Origin);
        Frame(true, 0, 0, 8, FlightMilestoneKind.TaxiOutStarted);
        Assert.False(host.Offer(ControllerPosition.Tower, now));
        Frame(true, 0, 0, 0, FlightMilestoneKind.HoldingPoint);
        Assert.True(host.Handoffs.IsPending);
        Transfer(ControllerPosition.Tower);
        Exercise(new(ClearanceKind.Takeoff, Runway: "17L"), Origin);
        Frame(true, 0, 0, 110, FlightMilestoneKind.TakeoffRoll, Origin);
        Assert.Equal(ClearanceStatus.Executing, host.Clearances.Current!.Status);
        Assert.Equal(RunwayStatus.Occupied, host.Runway.Inspect("ZBAD", "17L", now));
        for (int i = 0; i < 3; i++) Frame(false, 500 + i * 20, 1200, 170);
        Assert.Equal(FlightPhase.Climb, session.Phase);
        Assert.Equal(ClearanceStatus.Completed, host.Clearances.Current.Status);
        Assert.Equal(RunwayStatus.Unknown, host.Runway.Inspect("ZBAD", "17L", now));
        Transfer(ControllerPosition.Departure);
        Exercise(new(ClearanceKind.Climb, AltitudeFeet: 18000), Origin);

        now = now.AddSeconds(6); // no telemetry or backup
        Assert.Equal(TrackingMode.PilotReports, host.Tick(now, En)!.Tracking);
        Assert.Equal(ClearanceStatus.Interrupted, host.Clearances.Current.Status);
        now = now.AddMinutes(1);
        Assert.Contains("Confirm progress", host.Tick(now, En)!.Message);
        Assert.Equal(FlightPhase.Climb, session.Phase);
        Frame(false, 8000, 1200, 240);
        Assert.Null(host.Clearances.GetVerifiedAltitude(now));
        Exercise(new(ClearanceKind.Climb, AltitudeFeet: 18000), Origin);
        Frame(false, 18000, 0, 270);
        Assert.True(host.Clearances.TryComplete(instructionId, Origin, now));
        for (int i = 1; i < 16; i++) Frame(false, 18000, 0, 270);
        Assert.Equal(FlightPhase.Cruise, session.Phase);
        Transfer(ControllerPosition.Center);
        Exercise(new(ClearanceKind.Descend, AltitudeFeet: 6000), destination);
        for (int i = 0; i < 3; i++) Frame(false, 17900 - i * 20, -1100, 260);
        Assert.Equal(FlightPhase.Descent, session.Phase);
        Assert.Equal(instructionId, host.Clearances.GetVerifiedAltitude(now)!.Id);
        Assert.False(host.Offer(ControllerPosition.Approach, now));
        Frame(false, 6000, 0, 200);
        Assert.True(host.Clearances.TryComplete(instructionId, destination, now));
        Transfer(ControllerPosition.Approach);
        Exercise(new(ClearanceKind.Approach, "AP1"), destination);
        Frame(false, 5000, -600, 180, FlightMilestoneKind.ApproachEstablished);
        Frame(false, 1500, -600, 155, FlightMilestoneKind.FinalEstablished);
        Transfer(ControllerPosition.Tower);

        Frame(false, 900, 900, 160, FlightMilestoneKind.GoAround);
        Assert.True(session.InGoAround);
        Assert.Equal(now, session.LastGoAroundAt);
        Transfer(ControllerPosition.Departure);
        Frame(false, 4000, -500, 175, FlightMilestoneKind.ApproachEstablished);
        Transfer(ControllerPosition.Approach);
        Frame(false, 1400, -500, 140, FlightMilestoneKind.FinalEstablished);
        Transfer(ControllerPosition.Tower);
        Exercise(new(ClearanceKind.Land, Runway: "19"), destination);
        Frame(true, 0, 0, 115, FlightMilestoneKind.Touchdown, destination);
        host.Tick(now, En);
        Frame(true, 0, 0, 105);
        Frame(true, 0, 0, 95);
        Assert.Equal(FlightPhase.Landing, session.Phase);
        Assert.Equal(ClearanceStatus.Executing, host.Clearances.Current.Status);
        Assert.Equal(RunwayStatus.Occupied, host.Runway.Inspect("ZSJN", "19", now));
        Frame(true, 0, 0, 12, FlightMilestoneKind.RunwayVacated, destination);
        Assert.Equal(ClearanceStatus.Completed, host.Clearances.Current.Status);
        Assert.Equal(RunwayStatus.Unknown, host.Runway.Inspect("ZSJN", "19", now));
        Transfer(ControllerPosition.Ground);
        Exercise(new(ClearanceKind.Taxi, "A1"), destination);
        Frame(true, 0, 0, 0, FlightMilestoneKind.ParkedAtStand);
        Assert.Equal(FlightPhase.Parked, session.Phase);
        Assert.Equal(Enum.GetValues<FlightPhase>().Length, phases.Count);
        Assert.Equal(6, owners.Count);
        Assert.Null(host.Tick(now.AddHours(1), Zh));
    }

    [Fact]
    public void IdleTicksAndRepeatedReportsCannotStarveTheWatchdogOrRewindTheClock()
    {
        var host = new FlightAutomation(new(Flight));
        Assert.Contains("Navigation missing", host.Tick(Start, En)!.Message);
        for (var i = 1; i < 60; i++)
            Assert.Equal(FlightPhase.AtStand, host.Receive("roger", En, Start.AddSeconds(i)).Phase);
        Assert.Contains("Confirm progress", host.Tick(Start.AddMinutes(1), En)!.Message);
        Assert.Null(host.Tick(Start.AddMinutes(1), En));
        Assert.Null(host.Tick(Start.AddSeconds(100), En));
        Assert.Equal(FlightPhase.AtStand, host.Receive("pushing back", En, Start.AddSeconds(95)).Phase);
        Assert.Contains("当前进展", host.Tick(Start.AddMinutes(2), Zh)!.Message);
        Assert.Equal(FlightPhase.Pushback, host.Receive("正在推出", Zh, Start.AddMinutes(2)).Phase);
        Assert.Null(host.Clearances.Current);
    }

    [Fact]
    public void SimulatorReconnectBetweenTicksDoesNotPoolEvidenceOrReviveOldFrames()
    {
        var session = new FlightContinuityEngine(Flight);
        foreach (var phase in new[] { FlightPhase.Pushback, FlightPhase.TaxiOut, FlightPhase.Takeoff })
            session.Report(phase, Start, En);
        for (var i = 1; i <= 5; i++)
        {
            var at = Start.AddSeconds(i);
            var sample = new FlightSample(at, false, 500 + i * 10, 1000, 180);
            if (i == 3)
            {
                session.Inputs.Publish(FlightSource.Simulator, null, at);
                session.Inputs.Publish(FlightSource.Simulator, sample with { At = at.AddSeconds(-1) }, at);
                Assert.Null(session.Inputs.Observe(at).Sample);
            }
            session.Inputs.Publish(FlightSource.Simulator, sample, at);
            session.Inputs.Publish(FlightSource.Simulator, sample, at);
            session.Tick(at, En);
            Assert.Equal(i < 5 ? FlightPhase.Takeoff : FlightPhase.Climb, session.Phase);
        }
    }

    [Fact]
    public void ContradictorySameTimeFramesRequireNewEvidenceAndBlockMovement()
    {
        var host = new FlightAutomation(new(Flight));
        var inputs = host.Session.Inputs;
        var sample = new FlightSample(Start, true, 0, 0, 3);
        inputs.Publish(FlightSource.Simulator, sample, Start);
        inputs.Publish(FlightSource.Simulator, sample with { OnGround = false }, Start);
        inputs.Publish(FlightSource.Simulator, sample, Start);
        Assert.Equal(TrackingMode.Conflicting, host.Tick(Start, En)!.Tracking);
        Assert.Null(host.Observe(new(Flight, 1, inputs.Observe(Start), FlightMilestoneKind.PushbackStarted), Start, En));
        var next = sample with { At = Start.AddSeconds(1) };
        inputs.Publish(FlightSource.Simulator, next, next.At);
        Assert.Equal(TrackingMode.Simulator, host.Tick(next.At, En)!.Tracking);
        Assert.Equal(FlightPhase.AtStand, host.Session.Phase);
    }

    [Fact]
    public void MilestonesAreScopedToTheCurrentFrameFlightSequenceAndPhase()
    {
        var host = new FlightAutomation(new(Flight));
        var inputs = host.Session.Inputs;
        var first = new FlightSample(Start, true, 0, 0, 2);
        inputs.Publish(FlightSource.Simulator, first, Start);
        var e = new FlightMilestone(Flight, 1, inputs.Observe(Start), FlightMilestoneKind.PushbackStarted);
        Assert.Null(host.Observe(e with { Flight = Flight with { Callsign = "CCA999" } }, Start, En));
        Assert.Null(host.Observe(e with { Observation = e.Observation with { Sample = first with { } } }, Start, En));
        Assert.Null(host.Observe(e, Start.AddSeconds(6), En));
        var t = Start.AddSeconds(7);
        var next = first with { At = t };
        inputs.Publish(FlightSource.Simulator, next, t);
        var live = e with { Observation = inputs.Observe(t), Sequence = 2 };
        Assert.Equal(FlightPhase.Pushback, host.Observe(live, t, En)!.Phase);
        Assert.Null(host.Observe(live, t, En));
        Assert.Null(host.Observe(e, t, En));
        var later = next with { At = t.AddSeconds(1) };
        inputs.Publish(FlightSource.Simulator, later, later.At);
        var taxi = live with { Kind = FlightMilestoneKind.TaxiOutStarted, Sequence = 3, Observation = inputs.Observe(later.At) };
        Assert.Contains("Verify phase", host.Observe(taxi, later.At, En)!.Message);
        Assert.Equal(FlightPhase.Pushback, host.Session.Phase);
        Assert.Null(host.Clearances.Current);
    }

    [Fact]
    public void TransferTimeoutAndLinkLossKeepOriginalOwnerAndPermitFreshCoordination()
    {
        var host = new FlightAutomation(new(Flight));
        host.Tick(Start, En);
        Assert.True(host.Offer(ControllerPosition.Ground, Start));
        var id = host.Handoffs.Id;
        Assert.True(host.Accept(id, ControllerPosition.Ground, Start));
        var now = Start.AddMinutes(1);
        Assert.Contains("Handoff withdrawn", host.Tick(now, En)!.Message);
        Assert.False(host.Complete(id, ControllerPosition.Ground, now));
        Assert.Equal(ControllerPosition.Clearance, host.Handoffs.Owner);
        Assert.True(host.Offer(ControllerPosition.Ground, now));
        host.SetConnected(false, now);
        Assert.Contains("Radio lost", host.Tick(now, En)!.Message);
        Assert.False(host.Handoffs.IsPending);
        Assert.False(host.Offer(ControllerPosition.Ground, now));
        now = now.AddSeconds(1);
        host.SetConnected(true, now);
        Assert.Contains("通信恢复", host.Tick(now, Zh)!.Message);
        Assert.True(host.Offer(ControllerPosition.Ground, now));
        Assert.True(host.Accept(host.Handoffs.Id, ControllerPosition.Ground, now));
        Assert.True(host.Complete(host.Handoffs.Id, ControllerPosition.Ground, now));
        Assert.Equal(ControllerPosition.Ground, host.Handoffs.Owner);
        Assert.Null(host.Clearances.Current);
    }

    [Fact]
    public void BilingualDialogueRequestsAnotherCallOrDeclinesButNeverAcknowledgesAnInstruction()
    {
        var session = new FlightContinuityEngine(Flight) { Navigation = new("ZBAD", "ZSJN", "2001", "2001") };
        var host = new FlightAutomation(session, x => x.Route == "T1");
        var t = Start;
        session.Inputs.Publish(FlightSource.Simulator, new(t, true, 0, 0, 0), t);
        Assert.True(host.Clearances.TryIssue(1, new(ClearanceKind.Route, "T1"), Origin, t));
        Assert.False(host.Offer(ControllerPosition.Ground, t));
        host.Receive("roger", En, t);
        Assert.Equal(ClearanceStatus.AwaitingReadback, host.Clearances.Current!.Status);
        Assert.Contains("T1", host.Receive("CCA1234 say again", En, t.AddSeconds(1)).Message);
        host.Receive("CCA999 unable", En, t.AddSeconds(2));
        Assert.Equal(ClearanceStatus.AwaitingReadback, host.Clearances.Current.Status);
        host.Receive("国航幺两三四，无法执行", Zh, t.AddSeconds(3));
        Assert.Equal(ClearanceStatus.Rejected, host.Clearances.Current.Status);
        Assert.True(session.Unable);
        host.Receive("恢复正常", Zh, t.AddSeconds(4));
        Assert.False(session.Unable);
        Assert.True(host.Offer(ControllerPosition.Ground, t.AddSeconds(4)));
    }

    [Fact]
    public void AdvisoryChannelAndOwnershipAreDistinctAndResumeDoesNotRestorePermissions()
    {
        var host = new FlightAutomation(new(Flight));
        foreach (var report in new[] { "正在推出", "正在滑出" }) host.Receive(report, Zh, Start);
        Assert.Equal(ControllerPosition.Tower, host.Receive("到达等待点", Zh, Start).Seat);
        Assert.Equal(ControllerPosition.Clearance, host.Handoffs.Owner);
        host.Receive("开始起飞滑跑", Zh, Start);
        var climb = host.Receive("已离地", Zh, Start);
        Assert.Equal(FlightPhase.Climb, climb.Phase);
        var next = new FlightContinuityEngine(Flight);
        var t = Start.AddMinutes(1);
        Assert.True(next.TryResume(host.Session.Capture(Start), t, true));
        var resumed = new FlightAutomation(next, resumedAt: t);
        Assert.Equal(ControllerPosition.Departure, resumed.Handoffs.Owner);
        Assert.Null(resumed.Clearances.Current);
        Assert.False(resumed.Handoffs.IsPending);
        Assert.Equal(TrackingMode.PilotReports, resumed.Tick(t, En)!.Tracking);
    }

    [Theory]
    [InlineData(FlightSource.Simulator)]
    [InlineData(FlightSource.AircraftAdapter)]
    public void ReconnectMayRestartTheCounterButCannotReplayAnOldMilestone(FlightSource source)
    {
        var host = new FlightAutomation(new(Flight));
        var inputs = host.Session.Inputs;
        inputs.Publish(source, new(Start, true, 0, 0, 3), Start);
        Assert.Equal(FlightPhase.Pushback, host.Observe(new(Flight, 500,
            inputs.Observe(Start), FlightMilestoneKind.PushbackStarted), Start, En)!.Phase);
        var t = Start.AddSeconds(1);
        var frame = new FlightSample(t, true, 0, 0, 0);
        inputs.Publish(source, frame, t);
        var delayed = new FlightMilestone(Flight, 501, inputs.Observe(t), FlightMilestoneKind.PushbackStopped);
        inputs.Publish(source, null, t);
        inputs.Publish(source, frame, t); // same object, different stream
        Assert.Null(host.Observe(delayed, t, En));
        Assert.False(host.Session.Capture(t).PushbackComplete);
        Assert.NotNull(host.Observe(delayed with { Sequence = 1, Observation = inputs.Observe(t) }, t, En));
        Assert.True(host.Session.Capture(t).PushbackComplete);

        t = t.AddSeconds(1);
        inputs.Publish(source, new(t, true, 0, 0, 5), t);
        var taxi = new FlightMilestone(Flight, 1, inputs.Observe(t), FlightMilestoneKind.TaxiOutStarted);
        Assert.Null(host.Observe(taxi, t, En));
        Assert.Equal(FlightPhase.TaxiOut, host.Observe(taxi with { Sequence = 2 }, t, En)!.Phase);
    }

    [Fact]
    public void BackupPrimaryBackupCannotRebindDelayedEventOrAnotherFlightSession()
    {
        var first = new FlightAutomation(new(Flight));
        var second = new FlightAutomation(new(Flight));
        var sample = new FlightSample(Start, true, 0, 0, 2);
        var inputs = first.Session.Inputs;
        inputs.Publish(FlightSource.AircraftAdapter, sample, Start);
        second.Session.Inputs.Publish(FlightSource.AircraftAdapter, sample, Start);
        var old = new FlightMilestone(Flight, 12, inputs.Observe(Start), FlightMilestoneKind.PushbackStarted);
        Assert.Null(second.Observe(old, Start, En));
        inputs.Publish(FlightSource.Simulator, sample, Start);
        Assert.Null(first.Observe(old, Start, En));
        inputs.Publish(FlightSource.Simulator, null, Start);
        Assert.Equal(TrackingMode.AircraftAdapter, inputs.Observe(Start).Mode);
        Assert.Null(first.Observe(old, Start, En));
        Assert.Equal(FlightPhase.Pushback,
            first.Observe(old with { Observation = inputs.Observe(Start) }, Start, En)!.Phase);
    }
}
