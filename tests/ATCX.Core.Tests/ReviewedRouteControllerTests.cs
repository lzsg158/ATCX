using ATCX.Core.Acc;
using ATCX.Core.Continuity;
using ATCX.Core.Control;
using ATCX.Core.Domain;
using ATCX.Speech.VoicePro;
using Xunit;

namespace ATCX.Core.Tests;

// Explicit synthetic independent fixtures only. No vendor, operational data,
// or source credentials. Exercise the same registered chain as StartVoice.
public sealed class ReviewedRouteControllerTests
{
    private static readonly FlightIdentity Flight = new("ZBAD", "ZSJN", "CCA1234", "A320");
    private static readonly DateTimeOffset Start = DateTimeOffset.UnixEpoch;
    private const Language En = Language.InternationalEnglish;
    private readonly FlightContinuityEngine session = new(Flight);
    private readonly InstructorSimulationController instructor = new();
    private readonly SupervisedSeatDesk desk = new();
    private readonly Authority authority = new();
    private readonly Reviewer reviewer = new();
    private readonly VoiceReadbackBridge bridge;
    private DateTimeOffset now = Start;
    private ClearanceRecord? Current => bridge.Driver.Automation.Clearances.Current;
    private SeatHandoff Seats => bridge.Driver.Automation.Handoffs;

    private static RouteFixEvidence[] Fixes() => [new("ALPHA", 1, 2), new("BRAVO", 3, 4)];

    private sealed class Authority : ISimulationRouteAuthority
    {
        public long Id = 1;
        public int EchoChecks;
        public bool Complete;
        public Func<RouteOrder, RouteOrder?> Filter = order => order;
        public RouteOrder? Authorize(RouteCheck check)
        {
            if (check.Stage == RouteStage.Readback) EchoChecks++;
            return Filter(new(check, Id, "R1", check.At,
                new("ZBAD", null, true, null, false, true, true, AuthorityMode.AuthorizedSimulation), Fixes(), Complete));
        }
    }

    private sealed class Reviewer : ISimulationRouteReviewer
    {
        public readonly FlightPlanImportResult Plan = new(true, FlightPlanFormat.JsonV2,
            new("ZBAD", "ZSJN", "2001"), "CCA1234", "A320", true, ["ALPHA","BRAVO"], FixEvidence: Fixes());
        public readonly NavigationSnapshot Snapshot = new(Flight, Start, "2001", Fixes(), null, null);
        public Func<RouteProof, RouteProof?> Filter = proof => proof;
        public RouteProof? Review(RouteCheck check) => Filter(new(check, "R1", Plan, Snapshot, 1, 1));
    }

    public ReviewedRouteControllerTests()
    {
        Publish();
        session.Navigation = NavigationCompatibility.Assess(Flight, reviewer.Plan, reviewer.Snapshot, null, false,
            now, TrackingMode.Simulator, "2612", 1, 1, session.Inputs.Observe(now).SourceRevision).Review.Evidence;
        var source = new VoiceReviewedRouteController(session, authority, reviewer, instructor);
        bridge = new(session, new VoiceAutomaticSeatController(source, desk.Receivers));
    }

    private void Publish(int speed = 0) => session.Inputs.Publish(FlightSource.Simulator,
        new(now, true, 80, 0, speed) { Simulator = new(1, "A320", "Synthetic") }, now);
    private void Tick()
    {
        session.Navigation = session.Navigation with { };
        bridge.Driver.Tick(now, En);
    }

    private bool Echo(string text = "CCA1234 route R1")
    {
        var ticket = bridge.Capture(Current, 1, now, "local");
        session.Navigation = session.Navigation with { };
        return bridge.SubmitText(ticket, 1, text, En, now).Accepted;
    }

    [Fact]
    public void IndependentApprovalAndCorrectEchoStillRequireSeparateClosureAndReceivingDecisions()
    {
        Tick();
        Assert.Equal(ClearanceStatus.AwaitingReadback, Current?.Status);
        Assert.Equal(new ClearanceInstruction(ClearanceKind.Route, "R1"), Current!.Instruction);
        Assert.False(Echo("CCA1234 route R2"));
        Assert.Equal(0, authority.EchoChecks);
        Assert.True(Echo());
        Assert.Equal(1, authority.EchoChecks);
        Tick();
        Assert.Equal(ClearanceStatus.Active, Current?.Status);
        Assert.Null(Seats.Target);
        authority.Complete = true;
        Tick();
        Assert.Equal(ClearanceStatus.Completed, Current?.Status);
        Tick();
        Assert.Equal(ControllerPosition.Ground, Seats.Target);
        Tick();
        desk.Dispatch(desk.Displayed!, ControllerPosition.Ground, AccHandoffStatus.Accepted, Tick);
        Tick();
        Assert.Equal(ControllerPosition.Clearance, Seats.Owner);
        desk.Dispatch(desk.Displayed!, ControllerPosition.Ground, AccHandoffStatus.Completed, Tick);
        Assert.Equal(ControllerPosition.Ground, Seats.Owner);
        Assert.Equal(1, Current?.Id);
    }

    [Theory]
    [InlineData("missing")]
    [InlineData("failure")]
    [InlineData("old-frame")]
    [InlineData("read-only")]
    [InlineData("stale")]
    [InlineData("apron")]
    [InlineData("traffic")]
    [InlineData("weather")]
    [InlineData("runway")]
    [InlineData("approval-path")]
    [InlineData("finish")]
    [InlineData("free-text")]
    public void MissingAuthorityKeepsBilingualContinuityAndNoOwnershipChange(string fault)
    {
        authority.Filter = order => fault switch
        {
            "missing" => null,
            "failure" => throw new IOException(),
            "old-frame" => order with { Check = order.Check with { } },
            "read-only" => order with { Context = order.Context with { Authority = AuthorityMode.OnlineReadOnly } },
            "stale" => order with { ObservedAt = Start.AddSeconds(-1) },
            "apron" => order with { Context = order.Context with { AirportIcao = "ZSJN" } },
            "traffic" => order with { Context = order.Context with { TrafficPictureFresh = false } },
            "weather" => order with { Context = order.Context with { WeatherCurrent = false } },
            "runway" => order with { Context = order.Context with { RunwayStatusVerified = false } },
            "approval-path" => order with { ApprovedFixes = Fixes().Reverse().ToArray() },
            "finish" => order with { Finish = true },
            _ => order with { Reference = "cleared by AI" }
        };
        var note = bridge.Driver.Tick(now, En);
        Assert.Contains("Route clearance withheld", note!.Message);
        var answer = bridge.Driver.Receive("收到", Language.ChineseMandarin, now);
        Assert.Contains("航路许可暂缓", answer.Message);
        Assert.True(bridge.Driver.Automation.Clearances.Connected);
        Assert.Null(Current);
        Assert.False(Seats.IsPending);
    }

    [Theory]
    [InlineData("unavailable")]
    [InlineData("counterfeit")]
    [InlineData("different-key")]
    [InlineData("wrong-plan")]
    [InlineData("onboard")]
    [InlineData("different-operator")]
    [InlineData("moved")]
    [InlineData("stale-snapshot")]
    [InlineData("mixed")]
    [InlineData("runway")]
    [InlineData("rebuilt")]
    public void RejectedReferenceRequiresANewDecisionEvenWithMatchingLabels(string fault)
    {
        reviewer.Filter = p => fault switch
        {
            "unavailable" => null,
            "counterfeit" => p with { Check = p.Check with { } },
            "different-key" => p with { Reference = "X" },
            "wrong-plan" => p with { PlanRevision = 2 },
            "onboard" => p with { SnapshotRevision = 2 },
            "different-operator" => p with { Plan = p.Plan with { Callsign = "OTHER" } },
            "moved" => p with { Snapshot = p.Snapshot with { AircraftFixes = [new("ALPHA", 5, 8), Fixes()[1]] } },
            "stale-snapshot" => p with { Snapshot = p.Snapshot with { CapturedUtc = Start.AddHours(-1) } },
            "mixed" => p with { Snapshot = p.Snapshot with { Cycle = "2612" } },
            "runway" => p with { Plan = p.Plan with { DepartureRunway = "17L" } },
            _ => Rebuild(p)
        };
        RouteProof Rebuild(RouteProof proof)
        {
            session.Navigation = session.Navigation with { };
            return proof;
        }
        Tick();
        Assert.Null(Current);
        reviewer.Filter = p => p;
        Tick();
        Assert.Null(Current);
        authority.Id++;
        Tick();
        Assert.Equal(2, Current?.Id);
        Assert.Equal(ClearanceStatus.AwaitingReadback, Current?.Status);
    }

    [Theory]
    [InlineData("proof")]
    [InlineData("authority")]
    [InlineData("motion")]
    [InlineData("navigation")]
    [InlineData("disconnect")]
    public void LossDuringReadbackNeverRestoresAnOldApproval(string fault)
    {
        Tick();
        Assert.Equal(ClearanceStatus.AwaitingReadback, Current?.Status);
        if (fault == "proof") reviewer.Filter = _ => null;
        if (fault == "authority") authority.Filter = _ => null;
        if (fault == "motion") { now = now.AddSeconds(1); Publish(3); now = now.AddSeconds(1); Publish(); }
        if (fault == "navigation") session.Navigation = session.Navigation with
            { Revision = session.Navigation.Revision! with { Plan = 3 } };
        if (fault == "disconnect") instructor.Close(Tick);
        Assert.False(Echo());
        Tick();
        Assert.Equal(ClearanceStatus.Interrupted, Current?.Status);
        authority.Filter = a => a;
        reviewer.Filter = p => p;
        Tick();
        Assert.Equal(ClearanceStatus.Interrupted, Current?.Status);
        Assert.False(Seats.IsPending);
    }
}
