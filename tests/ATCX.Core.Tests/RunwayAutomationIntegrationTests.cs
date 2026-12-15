using ATCX.Core.Continuity;
using ATCX.Core.Control;
using ATCX.Core.Domain;
using ATCX.Core.Engine;
using Xunit;
namespace ATCX.Core.Tests;

public sealed class RunwayAutomationIntegrationTests
{
    private static readonly DateTimeOffset Start = new(2026,12,14,14,0,0,TimeSpan.Zero);
    private const Language En = Language.InternationalEnglish;
    private static readonly OperationalContext Origin =
        new("ZBAD", "17L", true, false, true, true, true, AuthorityMode.AuthorizedSimulation);

    private static FlightAutomation Resume(RunwaySafetyGate gate, FlightPhase phase, bool holding,
        string callsign = "CCA1234")
    {
        var identity = new FlightIdentity("ZBAD", "ZSJN", callsign, "A320");
        var original = new FlightContinuityEngine(identity);
        for (var step = FlightPhase.Pushback; step <= phase; ++step)
            original.Report(step, Start, Language.InternationalEnglish);
        if (holding) new FlightDialogue(original).Receive("at holding point",Language.InternationalEnglish,Start);
        var resumed = new FlightContinuityEngine(identity);
        Assert.True(resumed.TryResume(original.Capture(Start), Start, true));
        resumed.Inputs.Publish(FlightSource.Simulator, new(Start, phase != FlightPhase.Final, phase == FlightPhase.Final ? 300 : 50,0,0), Start);
        return new FlightAutomation(resumed, runway: gate, resumedAt: Start);
    }

    // A milestone must refer to the actual mailbox observation, never a fabricated clearance.
    private static FlightContact? Frame(FlightAutomation sim, int second, int speed,
        FlightMilestoneKind? milestone = null, string airport = "ZBAD", string? runway = "17L",
        bool airborne = false, Language language = En)
    {
        var now = Start.AddSeconds(second);
        sim.Session.Inputs.Publish(FlightSource.Simulator,
            new(now, !airborne, airborne ? 100 + second * 20 : 50, airborne ? 1200 : 0, speed), now);
        return milestone is { } kind
            ? sim.Observe(new(sim.Session.Flight, second, sim.Session.Inputs.Observe(now), kind, airport, runway),
                now, language)
            : sim.Tick(now, language);
    }

    private static void Authorize(FlightAutomation sim, ClearanceKind kind, OperationalContext context)
    {
        Assert.True(sim.Runway.Publish(new(context, Start, Start, false), Start));
        Assert.True(sim.Clearances.TryIssueRunway(1, kind, "17L", sim.Runway, Start));
        Assert.Equal(ClearanceStatus.AwaitingReadback, sim.Clearances.Current!.Status);
        Assert.True(sim.Clearances.TryReadback(1, "CCA1234", sim.Clearances.Current.Instruction, context, Start));
        Assert.Equal(ClearanceStatus.Active, sim.Clearances.Current.Status);
        Assert.False(sim.Clearances.TryComplete(1, context, Start));
        Assert.Equal(RunwayStatus.Reserved, sim.Runway.Inspect(context.AirportIcao!, "17L", Start));
    }

    [Fact]
    public void InboundCrossingRequiresFreshTowerTransferAndFreshObservationAfterLoss()
    {
        var gate = new RunwaySafetyGate();
        var airport = "ZSJN";
        var context = new OperationalContext(airport, "17L", true, false, true, true, true, AuthorityMode.AuthorizedSimulation);
        gate.Publish(new(context, Start, Start, false), Start);
        var sim = Resume(gate, FlightPhase.TaxiIn, false);
        Assert.Equal(ControllerPosition.Ground, sim.Handoffs.Owner);
        Assert.False(sim.Clearances.TryIssueRunway(1, ClearanceKind.Cross, "17L", gate, Start));
        Assert.True(sim.Offer(ControllerPosition.Tower, Start));
        Assert.True(sim.Accept(sim.Handoffs.Id, ControllerPosition.Tower, Start));
        Assert.False(sim.Clearances.TryIssueRunway(1, ClearanceKind.Cross, "17L", gate, Start));
        Assert.True(sim.Complete(sim.Handoffs.Id, ControllerPosition.Tower, Start));
        Assert.True(sim.Clearances.TryIssueRunway(1, ClearanceKind.Cross, "17L", gate, Start));
        Assert.False(sim.Offer(ControllerPosition.Ground, Start));
        Assert.Equal(RunwayStatus.Reserved, gate.Inspect(airport, "17L", Start));
        Assert.Contains("cross runway", sim.Tick(Start, Language.InternationalEnglish)!.Message);
        Assert.True(sim.Clearances.TryReadback(1, "CCA1234", sim.Clearances.Current!.Instruction,context,Start));
        var later = Start.AddSeconds(1);
        sim.SetConnected(false,later);
        Assert.Equal(ClearanceStatus.Interrupted,sim.Clearances.Current.Status);
        Assert.Equal(RunwayStatus.Unknown, gate.Inspect(airport,"17L",later));
        Assert.Contains("中断", sim.Tick(later, Language.ChineseMandarin)!.Message);
        sim.SetConnected(true,Start.AddSeconds(2));
        Assert.False(sim.Clearances.TryIssueRunway(2,ClearanceKind.Cross,"17L",gate,Start.AddSeconds(2)));
        var next = Start.AddSeconds(3);
        Assert.True(gate.Publish(new(context,next,next,false),next));
        Assert.True(sim.Clearances.TryIssueRunway(2,ClearanceKind.Cross,"17L",gate,next));
        Assert.True(sim.Clearances.TryReadback(2,"CCA1234",sim.Clearances.Current.Instruction,context,next));
        Assert.False(sim.Clearances.TryComplete(2, context, next));
        Frame(sim, 4, 10, FlightMilestoneKind.CrossingStarted, airport);
        Assert.Equal(ClearanceStatus.Executing, sim.Clearances.Current.Status);
        Assert.False(sim.Offer(ControllerPosition.Ground, Start.AddSeconds(4)));
        Frame(sim, 5, 12, FlightMilestoneKind.CrossingCompleted, airport);
        Assert.Equal(ClearanceStatus.Completed, sim.Clearances.Current.Status);
        next = Start.AddSeconds(5);
        Assert.Equal(RunwayStatus.Unknown, gate.Inspect(airport, "17L", next));
        if (!sim.Handoffs.IsPending) Assert.True(sim.Offer(ControllerPosition.Ground, next));
        Assert.True(sim.Accept(sim.Handoffs.Id, ControllerPosition.Ground, next));
        Assert.True(sim.Complete(sim.Handoffs.Id, ControllerPosition.Ground, next));
        Assert.Equal(ControllerPosition.Ground, sim.Handoffs.Owner);
    }

    [Fact]
    public void ReconnectBetweenTicksInvalidatesOldTakeoffPermission()
    {
        var gate = new RunwaySafetyGate();
        var context = new OperationalContext("ZBAD","17L",true,false,true,true,true,AuthorityMode.AuthorizedSimulation);
        Assert.True(gate.Publish(new(context,Start,Start,false),Start));
        var sim = Resume(gate,FlightPhase.TaxiOut,true);
        Assert.True(sim.Clearances.TryIssueRunway(1,ClearanceKind.Takeoff,"17L",gate,Start));
        var t = Start.AddSeconds(1);
        sim.Session.Inputs.Publish(FlightSource.Simulator,null,t);
        sim.Session.Inputs.Publish(FlightSource.Simulator,new(t,true,50,0,0),t);
        Assert.False(sim.Clearances.TryReadback(1,"CCA1234",sim.Clearances.Current!.Instruction,context,t));
        Assert.Equal(ClearanceStatus.Interrupted,sim.Clearances.Current.Status);
        Assert.Equal(RunwayStatus.Unknown,gate.Inspect("ZBAD","17L",t));
        Assert.Contains("void",sim.Tick(t,Language.InternationalEnglish)!.Message);
    }

    [Theory]
    [InlineData(ClearanceKind.Cross, 12)]
    [InlineData(ClearanceKind.Takeoff, 32)]
    [InlineData(ClearanceKind.Land, 28)]
    public void OnlyPhysicalCompletionThenNewVacancyAllowsASecondFlight(ClearanceKind kind, int finish)
    {
        var gate = new RunwaySafetyGate();
        var landing = kind == ClearanceKind.Land;
        var airport = landing ? "ZSJN" : "ZBAD";
        var context = Origin with { AirportIcao = airport };
        var phase = landing ? FlightPhase.Final : FlightPhase.TaxiOut;
        var first = Resume(gate, phase, !landing);
        var second = Resume(gate, phase, !landing, "CCA5678");
        var otherKind = landing ? ClearanceKind.Land : ClearanceKind.Takeoff;
        bool CanReserve(DateTimeOffset now)
        {
            if (now > Start)
                second.Session.Inputs.Publish(FlightSource.Simulator,
                    new(now, !landing, landing ? 300 : 50, 0, landing ? 140 : 0), now);
            return second.Clearances.TryIssueRunway(1, otherKind, "17L", gate, now);
        }

        Authorize(first, kind, context);
        Assert.False(CanReserve(Start));
        for (int i = 1; i <= finish; i++)
        {
            var now = Start.AddSeconds(i);
            // Own occupancy is expected. A later clear picture cannot override the hold.
            var picture = i > 1 && i < finish / 2 ? context with { RunwayOccupied = true } : context;
            Assert.True(gate.Publish(new(picture, now, now, false), now));
            switch (kind)
            {
                case ClearanceKind.Cross:
                    Frame(first, i, 10, i == 1 ? FlightMilestoneKind.CrossingStarted :
                        i == finish ? FlightMilestoneKind.CrossingCompleted : null);
                    break;
                case ClearanceKind.Takeoff:
                    Frame(first, i, Math.Min(155, 5 * i), i == 1 ? FlightMilestoneKind.TakeoffRoll : null,
                        airborne: i >= finish - 2);
                    break;
                case ClearanceKind.Land:
                    Frame(first, i, 135 - 4 * i, i == 1 ? FlightMilestoneKind.Touchdown :
                        i == finish ? FlightMilestoneKind.RunwayVacated : null, airport);
                    if (i == 1) first.Tick(now, En);
                    break;
            }
            if (i == finish) break;
            Assert.False(CanReserve(now));
            Assert.True(first.Clearances.BlocksHandoff);
            if (landing && i < 3) Assert.Equal(FlightPhase.Final, first.Session.Phase);
            Assert.Equal(ClearanceStatus.Executing, first.Clearances.Current!.Status);
            Assert.Equal(RunwayStatus.Occupied, gate.Inspect(airport, "17L", now));
            Assert.False(first.Clearances.TryComplete(1, context, now));
        }

        var end = Start.AddSeconds(finish);
        Assert.Equal(ClearanceStatus.Completed, first.Clearances.Current!.Status);
        Assert.Equal(end, first.Clearances.Current.UpdatedAt);
        Assert.Equal(RunwayStatus.Unknown, gate.Inspect(airport, "17L", end));
        Assert.False(CanReserve(end));
        Assert.False(gate.Publish(new(context, end, end, false), end));
        var clear = end.AddSeconds(1);
        Assert.True(gate.Publish(new(context, clear, clear, false), clear));
        Assert.True(CanReserve(clear));
    }

    [Theory]
    [InlineData("cancel", ClearanceStatus.Cancelled)]
    [InlineData("radio", ClearanceStatus.Interrupted)]
    [InlineData("telemetry", ClearanceStatus.Interrupted)]
    [InlineData("withdraw", ClearanceStatus.Interrupted)]
    [InlineData("runway", ClearanceStatus.Interrupted)]
    [InlineData("timeout", ClearanceStatus.Expired)]
    public void BrokenCrossingClearanceCannotVacateThePhysicalStrip(string cause, ClearanceStatus expected)
    {
        var gate = new RunwaySafetyGate();
        var first = Resume(gate, FlightPhase.TaxiOut, true);
        var second = Resume(gate, FlightPhase.TaxiOut, true, "CCA5678");
        Authorize(first, ClearanceKind.Cross, Origin);
        Frame(first, 1, 12, FlightMilestoneKind.CrossingStarted);
        Assert.Equal(ClearanceStatus.Executing, first.Clearances.Current!.Status);
        var delay = cause switch { "timeout" => 120, "telemetry" => 7, "runway" => 6, _ => 2 };
        var lost = Start.AddSeconds(delay);
        switch (cause)
        {
            case "cancel": Assert.True(first.Clearances.TryCancel(1, lost)); break;
            case "radio":
                first.SetConnected(false, lost);
                first.SetConnected(true, lost.AddMilliseconds(500));
                Assert.True(first.Clearances.Connected);
                break;
            case "runway":
                // Fresh own-aircraft telemetry cannot renew a stale runway/traffic picture.
                Frame(first, delay, 11);
                break;
            case "telemetry":
                var refresh = Start.AddSeconds(4);
                Assert.True(gate.Publish(new(Origin, refresh, refresh, false), refresh));
                first.Tick(lost, En);
                break;
            case "withdraw":
                gate.Withdraw("ZBAD", "17L", lost);
                first.Tick(lost, En);
                break;
            case "timeout":
                for (int i = 4; i <= delay; i += 4)
                {
                    var at = Start.AddSeconds(i);
                    Assert.True(gate.Publish(new(Origin, at, at, false), at));
                    Frame(first, i, 0); // stopped on strip, no exit milestone
                }
                break;
        }
        Assert.Equal(expected, first.Clearances.Current.Status);
        Assert.True(first.Clearances.BlocksHandoff);
        var now = lost.AddSeconds(1);
        Assert.True(gate.Publish(new(Origin, now, now, false), now));
        second.Session.Inputs.Publish(FlightSource.Simulator, new(now, true, 50, 0, 0), now);
        Assert.False(second.Clearances.TryIssueRunway(1, ClearanceKind.Takeoff, "17L", gate, now));
        Assert.Equal(RunwayStatus.Occupied, gate.Inspect("ZBAD", "17L", now));
        Frame(first, delay + 2, 9, FlightMilestoneKind.CrossingCompleted);
        Assert.Equal(expected, first.Clearances.Current.Status); // do not resurrect the permission
        var clear = lost.AddSeconds(3);
        Assert.True(gate.Publish(new(Origin, clear, clear, false), clear));
        Assert.True(second.Clearances.TryIssueRunway(1, ClearanceKind.Takeoff, "17L", gate, clear));
    }

    [Fact]
    public void RejectedTakeoffRemainsOccupiedUntilExplicitVacancy()
    {
        var gate = new RunwaySafetyGate();
        var sim = Resume(gate, FlightPhase.TaxiOut, true);
        Authorize(sim, ClearanceKind.Takeoff, Origin);
        Frame(sim, 1, 40, FlightMilestoneKind.TakeoffRoll);
        Frame(sim, 2, 35, FlightMilestoneKind.RejectedTakeoff);
        Assert.Equal(FlightPhase.TaxiOut, sim.Session.Phase);
        Assert.Equal(ClearanceStatus.Interrupted, sim.Clearances.Current!.Status);
        var now = Start.AddSeconds(3);
        Assert.True(gate.Publish(new(Origin, now, now, false), now));
        Assert.Equal(RunwayStatus.Occupied, gate.Inspect("ZBAD", "17L", now));
        Frame(sim, 4, 10, FlightMilestoneKind.RunwayVacated);
        Assert.Equal(ClearanceStatus.Interrupted, sim.Clearances.Current.Status);
        Assert.Equal(RunwayStatus.Unknown, gate.Inspect("ZBAD", "17L", Start.AddSeconds(4)));
    }

    [Theory]
    [InlineData(Language.InternationalEnglish, "Unauthorized")]
    [InlineData(Language.ChineseMandarin, "未授权")]
    public void UnauthorizedRollIsRecordedWithWarningNotPermission(Language language, string warning)
    {
        var sim = Resume(new RunwaySafetyGate(), FlightPhase.TaxiOut, true);
        var call = Frame(sim, 1, 70, FlightMilestoneKind.TakeoffRoll, language: language);
        Assert.Equal(FlightPhase.Takeoff, sim.Session.Phase);
        Assert.Contains(warning, call!.Message);
        Assert.False(call.IsOperationalClearance);
        Assert.Null(sim.Clearances.Current);
    }

    [Theory]
    [InlineData("17R")]
    [InlineData(null)]
    public void MissingOrWrongRunwayCannotConsumeTakeoffReadback(string? runway)
    {
        var sim = Resume(new RunwaySafetyGate(), FlightPhase.TaxiOut, true);
        Authorize(sim, ClearanceKind.Takeoff, Origin);
        var call = Frame(sim, 1, 70, FlightMilestoneKind.TakeoffRoll, runway: runway);
        Assert.Equal(FlightPhase.Takeoff, sim.Session.Phase);
        Assert.Contains("Unauthorized", call!.Message);
        Assert.Equal(ClearanceStatus.Interrupted, sim.Clearances.Current!.Status);
        for (int i = 2; i <= 4; i++) Frame(sim, i, 160, airborne: true);
        Assert.Equal(FlightPhase.Climb, sim.Session.Phase);
        Assert.Equal(ClearanceStatus.Interrupted, sim.Clearances.Current.Status);
    }

    [Fact]
    public void CrossingCompletionRequiresANewMailboxObservationOnTheSameStrip()
    {
        var sim = Resume(new RunwaySafetyGate(), FlightPhase.TaxiOut, true);
        Authorize(sim, ClearanceKind.Cross, Origin);
        Frame(sim, 1, 8, FlightMilestoneKind.CrossingStarted);
        var at = Start.AddSeconds(1);
        var replay = new FlightMilestone(sim.Session.Flight, 2, sim.Session.Inputs.Observe(at),
            FlightMilestoneKind.CrossingCompleted, "ZBAD", "17L");
        Assert.Null(sim.Observe(replay, at, En));
        Assert.Equal(ClearanceStatus.Executing, sim.Clearances.Current!.Status);
        Frame(sim, 3, 9, FlightMilestoneKind.CrossingCompleted, runway: "17R");
        Assert.NotEqual(ClearanceStatus.Completed, sim.Clearances.Current.Status);
        Assert.Equal(RunwayStatus.Occupied, sim.Runway.Inspect("ZBAD", "17L", Start.AddSeconds(3)));
    }

    [Fact]
    public void GroundFramesDoNotProveTheAssignedRunwayOrExecuteLanding()
    {
        var gate = new RunwaySafetyGate();
        var sim = Resume(gate, FlightPhase.Final, false);
        var other = Resume(gate, FlightPhase.Final, false, "CCA5678");
        var destination = Origin with { AirportIcao = "ZSJN" };
        Authorize(sim, ClearanceKind.Land, destination);

        var warning = Frame(sim, 1, 130);
        Assert.Equal(ClearanceStatus.Interrupted, sim.Clearances.Current!.Status);
        Assert.Contains("unverified", warning!.Message);
        Assert.False(warning.IsOperationalClearance);
        Assert.Equal(FlightPhase.Final, sim.Session.Phase);
        Assert.Equal(RunwayStatus.Occupied, gate.Inspect("ZSJN", "17L", Start.AddSeconds(1)));

        Frame(sim, 2, 125);
        Frame(sim, 3, 120);
        Assert.Equal(FlightPhase.Landing, sim.Session.Phase);
        var now = Start.AddSeconds(3);
        Assert.True(gate.Publish(new(destination, now, now, false), now));
        Assert.False(other.Clearances.TryIssueRunway(1, ClearanceKind.Land, "17L", gate, now));
        Assert.False(sim.Clearances.TryComplete(1, destination, now));
        Assert.Equal(ClearanceStatus.Interrupted, sim.Clearances.Current.Status);

        Frame(sim, 4, 10, FlightMilestoneKind.RunwayVacated, "ZSJN");
        Assert.Equal(ClearanceStatus.Interrupted, sim.Clearances.Current.Status);
        Assert.Equal(RunwayStatus.Unknown, gate.Inspect("ZSJN", "17L", Start.AddSeconds(4)));
    }

    [Theory]
    [InlineData("ZSJN", null, "17L")] // missing strip: protect the assignment only
    [InlineData("ZSJN", "17R", "17R")]
    [InlineData("ZSJN", "35R", "35R")] // same physical strip, wrong direction
    [InlineData("ZBAD", "17L", "17L")] // correct label at the wrong airport
    public void OnlyAnExactTouchdownCanUseTheLandingReadback(string airport, string? actual, string protectedRunway)
    {
        var gate = new RunwaySafetyGate();
        var sim = Resume(gate, FlightPhase.Final, false);
        Authorize(sim, ClearanceKind.Land, Origin with { AirportIcao = "ZSJN" });

        var warning = Frame(sim, 1, 130, FlightMilestoneKind.Touchdown, airport, actual);
        Assert.Contains("unverified", warning!.Message);
        Assert.False(warning.IsOperationalClearance);
        Assert.Equal(ClearanceStatus.Interrupted, sim.Clearances.Current!.Status);
        Assert.Equal(RunwayStatus.Occupied, gate.Inspect(airport, protectedRunway, Start.AddSeconds(1)));
        sim.Tick(Start.AddSeconds(1), En);
        Frame(sim, 2, 120);
        Frame(sim, 3, 110);
        Assert.Equal(FlightPhase.Landing, sim.Session.Phase);

        Frame(sim, 4, 10, FlightMilestoneKind.RunwayVacated, airport, protectedRunway);
        Assert.Equal(ClearanceStatus.Interrupted, sim.Clearances.Current.Status);
        Assert.Equal(RunwayStatus.Unknown, gate.Inspect(airport, protectedRunway, Start.AddSeconds(4)));
    }

    [Fact]
    public void TouchdownMustMatchTheLiveFlightAndMailboxAndCannotBeReplayed()
    {
        var sim = Resume(new RunwaySafetyGate(), FlightPhase.Final, false);
        Authorize(sim, ClearanceKind.Land, Origin with { AirportIcao = "ZSJN" });
        var inputs = sim.Session.Inputs;
        var now = Start.AddSeconds(1);
        var sample = new FlightSample(now, true, 50, 0, 130);
        inputs.Publish(FlightSource.Simulator, sample, now);
        var otherInputs = new FlightInputs();
        otherInputs.Publish(FlightSource.Simulator, sample, now); // same object, foreign binding
        var touchdown = new FlightMilestone(sim.Session.Flight, 3, inputs.Observe(now),
            FlightMilestoneKind.Touchdown, "ZSJN", "17L");
        Assert.Null(sim.Observe(touchdown with { Observation = otherInputs.Observe(now) }, now, En));
        Assert.Null(sim.Observe(touchdown with { Flight = sim.Session.Flight with { Callsign = "CCA5678" } }, now, En));
        Assert.Equal(ClearanceStatus.Active, sim.Clearances.Current!.Status);

        var call = sim.Observe(touchdown, now, En);
        Assert.NotNull(call);
        Assert.DoesNotContain("unverified runway movement", call.Message);
        Assert.Equal(ClearanceStatus.Executing, sim.Clearances.Current.Status);
        Assert.Null(sim.Observe(touchdown with { Sequence = 4, Runway = "17R" }, now, En));
        sim.Tick(now, En);
        now = Start.AddSeconds(2);
        inputs.Publish(FlightSource.Simulator, sample with { At = now }, now);
        var replay = touchdown with { Observation = inputs.Observe(now), Runway = "17R" };
        Assert.Null(sim.Observe(replay, now, En));
        Assert.Null(sim.Observe(replay with { Sequence = 2 }, now, En));
        Assert.Equal(RunwayStatus.Unknown, sim.Runway.Inspect("ZSJN", "17R", now));
        sim.Tick(now, En);
        Assert.Equal(FlightPhase.Final, sim.Session.Phase);
        Frame(sim, 3, 110);
        Assert.Equal(FlightPhase.Landing, sim.Session.Phase);
        Assert.Equal(ClearanceStatus.Executing, sim.Clearances.Current.Status);
        Frame(sim, 4, 10, FlightMilestoneKind.RunwayVacated, "ZSJN");
        Assert.Equal(ClearanceStatus.Completed, sim.Clearances.Current.Status);
        Assert.Equal(RunwayStatus.Unknown, sim.Runway.Inspect("ZSJN", "17L", Start.AddSeconds(4)));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void GroundSampleBeforeHeartbeatProtectsTheAssignmentDespiteLinkLossOrLateReadback(bool linkLost)
    {
        var sim = Resume(new RunwaySafetyGate(), FlightPhase.Final, false);
        var destination = Origin with { AirportIcao = "ZSJN" };
        Assert.True(sim.Runway.Publish(new(destination, Start, Start, false), Start));
        Assert.True(sim.Clearances.TryIssueRunway(1, ClearanceKind.Land, "17L", sim.Runway, Start));
        var landing = sim.Clearances.Current!.Instruction;
        if (linkLost)
            Assert.True(sim.Clearances.TryReadback(1, "CCA1234", landing, destination, Start));

        var now = Start.AddSeconds(1);
        sim.Session.Inputs.Publish(FlightSource.Simulator, new(now, true, 50, 0, 130), now);
        if (linkLost)
            sim.SetConnected(false, now);
        else
        {
            Assert.Equal(ClearanceStatus.AwaitingReadback, sim.Clearances.Current.Status);
            Assert.False(sim.Clearances.TryReadback(1, "CCA1234", landing, destination, now));
        }
        Assert.Equal(RunwayStatus.Occupied, sim.Runway.Inspect("ZSJN", "17L", now));
        Assert.Equal(ClearanceStatus.Interrupted, sim.Clearances.Current.Status);
        Assert.Contains("unverified", sim.Tick(now, En)!.Message);
        Frame(sim, 2, 125);
        Frame(sim, 3, 120);
        Assert.Equal(FlightPhase.Landing, sim.Session.Phase);
        Assert.Equal(RunwayStatus.Occupied, sim.Runway.Inspect("ZSJN", "17L", Start.AddSeconds(3)));
        Frame(sim, 4, 10, FlightMilestoneKind.RunwayVacated, "ZSJN");
        Assert.Equal(ClearanceStatus.Interrupted, sim.Clearances.Current.Status);
        Assert.Equal(RunwayStatus.Unknown, sim.Runway.Inspect("ZSJN", "17L", Start.AddSeconds(4)));
    }

    [Fact]
    public void DisconnectOnFirstTouchdownFrameCannotReleaseTheStrip()
    {
        var gate = new RunwaySafetyGate();
        var sim = Resume(gate, FlightPhase.Final, false);
        var other = Resume(gate, FlightPhase.Final, false, "CCA5678");
        var context = Origin with { AirportIcao = "ZSJN" };
        Authorize(sim, ClearanceKind.Land, context);
        Frame(sim, 1, 130, FlightMilestoneKind.Touchdown, "ZSJN");
        sim.Tick(Start.AddSeconds(1), En);
        Assert.Equal(ClearanceStatus.Executing, sim.Clearances.Current!.Status);
        Assert.Equal(FlightPhase.Final, sim.Session.Phase);
        sim.SetConnected(false, Start.AddSeconds(1));
        var second = Start.AddSeconds(2);
        Assert.True(gate.Publish(new(context, second, second, false), second));
        Assert.False(other.Clearances.TryIssueRunway(1, ClearanceKind.Land, "17L", gate, second));
        Frame(sim, 2, 125);
        Frame(sim, 3, 120);
        Assert.Equal(FlightPhase.Landing, sim.Session.Phase);
        Assert.Equal(ClearanceStatus.Interrupted, sim.Clearances.Current!.Status);
        Assert.Equal(RunwayStatus.Occupied, gate.Inspect("ZSJN", "17L", Start.AddSeconds(3)));
        Frame(sim, 4, 10, FlightMilestoneKind.RunwayVacated, "ZSJN");
        Assert.Equal(ClearanceStatus.Interrupted, sim.Clearances.Current.Status);
        Assert.Equal(RunwayStatus.Unknown, gate.Inspect("ZSJN", "17L", Start.AddSeconds(4)));
    }

    [Fact]
    public void CrossingBeforeReadbackWarnsAndCannotBeAuthorizedRetroactively()
    {
        var gate = new RunwaySafetyGate();
        var sim = Resume(gate, FlightPhase.TaxiOut, true);
        Assert.True(gate.Publish(new(Origin, Start, Start, false), Start));
        Assert.True(sim.Clearances.TryIssueRunway(1, ClearanceKind.Cross, "17L", gate, Start));
        var call = Frame(sim, 1, 12, FlightMilestoneKind.CrossingStarted);
        Assert.Contains("Unauthorized", call!.Message);
        Assert.Equal(FlightPhase.TaxiOut, sim.Session.Phase);
        var now = Start.AddSeconds(1);
        Assert.False(sim.Clearances.TryReadback(1, "CCA1234", sim.Clearances.Current!.Instruction, Origin, now));
        Assert.Equal(ClearanceStatus.Interrupted, sim.Clearances.Current.Status);
        Assert.Equal(RunwayStatus.Occupied, gate.Inspect("ZBAD", "17L", now));
    }

    [Fact]
    public void UnauthorizedTouchdownStillAdvancesAfterThreeObservations()
    {
        var sim = Resume(new RunwaySafetyGate(), FlightPhase.Final, false);
        Frame(sim, 1, 125);
        Frame(sim, 2, 120);
        var call = Frame(sim, 3, 115);
        Assert.Equal(FlightPhase.Landing, sim.Session.Phase);
        Assert.Contains("Unauthorized", call!.Message);
        Assert.False(call.IsOperationalClearance);
        Assert.Null(sim.Clearances.Current);
    }

    [Fact]
    public void APrivateGateCannotBypassTheSharedRunway()
    {
        var shared = new RunwaySafetyGate();
        var first = Resume(shared, FlightPhase.TaxiOut, true);
        var second = Resume(shared, FlightPhase.TaxiOut, true, "CCA5678");
        Authorize(first, ClearanceKind.Takeoff, Origin);
        var unrelated = new RunwaySafetyGate();
        Assert.True(unrelated.Publish(new(Origin, Start, Start, false), Start));
        Assert.False(second.Clearances.TryIssueRunway(1, ClearanceKind.Takeoff, "17L", unrelated, Start));
        Assert.Null(second.Clearances.Current);
        Assert.Equal(RunwayStatus.Reserved, shared.Inspect("ZBAD", "17L", Start));
        Assert.Equal(RunwayStatus.Clear, unrelated.Inspect("ZBAD", "17L", Start));
    }

    [Fact]
    public void AirborneReportIsNotVacancyButAFreshIdentifiedExitCanRecover()
    {
        var sim = Resume(new RunwaySafetyGate(), FlightPhase.TaxiOut, true);
        Authorize(sim, ClearanceKind.Takeoff, Origin);
        Frame(sim, 1, 80, FlightMilestoneKind.TakeoffRoll);
        var at = Start.AddSeconds(2);
        sim.Session.Inputs.Publish(FlightSource.Simulator, new(at, false, 120, 1000, 160), at);
        sim.Receive("airborne", En, at);
        Assert.Equal(FlightPhase.Climb, sim.Session.Phase);
        Assert.Equal(ClearanceStatus.Interrupted, sim.Clearances.Current!.Status);
        Assert.Equal(RunwayStatus.Occupied, sim.Runway.Inspect("ZBAD", "17L", at));
        Frame(sim, 3, 165, FlightMilestoneKind.RunwayVacated, runway: "17R", airborne: true);
        Assert.Equal(RunwayStatus.Occupied, sim.Runway.Inspect("ZBAD", "17L", Start.AddSeconds(3)));
        Frame(sim, 4, 170, FlightMilestoneKind.RunwayVacated, airborne: true);
        Assert.Equal(RunwayStatus.Unknown, sim.Runway.Inspect("ZBAD", "17L", Start.AddSeconds(4)));
        Assert.Equal(ClearanceStatus.Interrupted, sim.Clearances.Current.Status);
        Assert.False(sim.Clearances.BlocksHandoff);
    }

    [Fact]
    public void RollingReportCannotExecuteOrAuthorizeSubsequentMovement()
    {
        var sim = Resume(new RunwaySafetyGate(), FlightPhase.TaxiOut, true);
        Authorize(sim, ClearanceKind.Takeoff, Origin);
        sim.Receive("rolling", En, Start.AddSeconds(1));
        Assert.Equal(FlightPhase.Takeoff, sim.Session.Phase);
        Assert.Equal(ClearanceStatus.Interrupted, sim.Clearances.Current!.Status);
        var call = Frame(sim, 2, 80, FlightMilestoneKind.TakeoffRoll);
        Assert.Contains("Unauthorized", call!.Message);
        Assert.Equal(RunwayStatus.Occupied, sim.Runway.Inspect("ZBAD", "17L", Start.AddSeconds(2)));
        for (int i = 3; i <= 5; i++) Frame(sim, i, 170, airborne: true);
        Assert.Equal(FlightPhase.Climb, sim.Session.Phase);
        Assert.Equal(ClearanceStatus.Interrupted, sim.Clearances.Current.Status);
        Assert.Equal(RunwayStatus.Unknown, sim.Runway.Inspect("ZBAD", "17L", Start.AddSeconds(5)));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void BackupRebindWithdrawsAuthorityButNotPhysicalOccupation(bool alreadyOnRunway)
    {
        var gate = new RunwaySafetyGate();
        var sim = Resume(gate, FlightPhase.TaxiOut, true);
        Authorize(sim, ClearanceKind.Cross, Origin);
        if (alreadyOnRunway)
        {
            Frame(sim, 1, 10, FlightMilestoneKind.CrossingStarted);
            Assert.Equal(ClearanceStatus.Executing, sim.Clearances.Current!.Status);
        }
        var when = Start.AddSeconds(1);
        var inputs = sim.Session.Inputs;
        var prior = inputs.Observe(when);
        inputs.Publish(FlightSource.AircraftAdapter, prior.Sample, when);
        inputs.Publish(FlightSource.AircraftAdapter, null, when);
        Assert.Same(prior.Sample, inputs.Observe(when).Sample);
        Assert.Equal(prior.SourceRevision, inputs.Observe(when).SourceRevision);

        if (alreadyOnRunway) Frame(sim, 2, 12);
        else Frame(sim, 2, 12, FlightMilestoneKind.CrossingStarted);
        Assert.Equal(ClearanceStatus.Interrupted, sim.Clearances.Current!.Status);
        Assert.Equal(RunwayStatus.Occupied, gate.Inspect("ZBAD", "17L", Start.AddSeconds(2)));
        Assert.True(sim.Clearances.BlocksHandoff);
    }
}
