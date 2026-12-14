using ATCX.Core.Continuity;
using ATCX.Core.Control;
using ATCX.Core.Domain;
using ATCX.Core.Engine;
using ATCX.Speech.Asr;
using ATCX.Speech.VoicePro;
using Xunit;

namespace ATCX.Core.Tests;

// Offline authority fixture. The voice bridge never supplies this context or issues a clearance.
internal sealed class ReadbackScenario : IVoiceReadbackController
{
    public static readonly DateTimeOffset At = DateTimeOffset.UnixEpoch;
    public const Language En = Language.InternationalEnglish;
    public const Language Zh = Language.ChineseMandarin;
    public const string Correct = "CCA1234 route R1";
    public static readonly OperationalContext Context = new("ZBAD", "17L", true, false, true, true, true,
        AuthorityMode.AuthorizedSimulation);
    public readonly FlightContinuityEngine Flight = new(new("ZBAD", "ZSJN", "CCA1234", "A320"))
        { Navigation = new("ZBAD", "ZSJN", "2612", "2612") };
    public readonly VoiceReadbackBridge Bridge;
    public ClearanceSession Core => Bridge.Driver.Automation.Clearances;
    public OperationalContext? Review = Context;
    public bool Fail, Revoked;
    public int Calls;
    private Func<SimulationFrame, SimulationInput>? next;

    public ReadbackScenario(FlightPhase phase = FlightPhase.AtStand)
    {
        for (var n = 1; n <= (int)phase; n++) Flight.Report((FlightPhase)n, At, En);
        if (phase == FlightPhase.TaxiOut) new FlightDialogue(Flight).Receive("at holding point", En, At);
        var ground = phase is FlightPhase.AtStand or FlightPhase.TaxiOut;
        Flight.Inputs.Publish(FlightSource.Simulator, new(At, ground, ground ? 0 : 12000, 0, ground ? 0 : 250), At);
        Bridge = new(Flight, this, resumedAt: phase == FlightPhase.AtStand ? null : At);
        if (phase == FlightPhase.TaxiOut)
        {
            Assert.True(Bridge.Driver.Automation.Runway.Publish(new(Context, At, At, false), At));
            next = frame => new SimulationInput.IssueRunway(frame, 1, ClearanceKind.Takeoff, "17L");
        }
        else if (phase == FlightPhase.Cruise)
            next = frame => new SimulationInput.Issue(frame, 1,
                new(ClearanceKind.Descend, AltitudeFeet: 7000), Context, frame.VerticalOwner);
        else next = frame => new SimulationInput.Issue(frame, 1, new(ClearanceKind.Route, "R1"), Context);
        Assert.Contains("Simulation instruction 1", Bridge.Driver.Tick(At, En)!.Message);
        Assert.Equal(ClearanceStatus.AwaitingReadback, Core.Current!.Status);
    }

    public SimulationInput? Poll(SimulationFrame frame)
    {
        var poll = next;
        next = null;
        return poll?.Invoke(frame);
    }

    public bool VerifyReference(FlightIdentity flight, NavigationEvidence navigation,
        ClearanceInstruction instruction) => !Revoked && flight == Flight.Flight && instruction.Route == "R1";

    public OperationalContext? ReviewReadback(FlightIdentity flight, ClearanceRecord issued, DateTimeOffset now)
    {
        Calls++;
        return Fail ? throw new InvalidOperationException() :
            flight == Flight.Flight && ReferenceEquals(issued, Core.Current) ? Review : null;
    }

    public VoiceReadbackTicket Capture(long generation = 1, string sessionId = "audio") =>
        Assert.IsType<VoiceReadbackTicket>(Bridge.Capture(Core.Current, generation, At, sessionId));
    public static SpeechRecognitionResult Echo(string text = Correct, long sequence = 0) =>
        new("audio", sequence, text, null, null, .95, true, At);
}

public sealed class VoiceReadbackBridgeTests
{
    private const Language En = ReadbackScenario.En;
    private static readonly DateTimeOffset At = ReadbackScenario.At;

    [Theory]
    [InlineData(FlightPhase.AtStand, "CCA1234 route R1")]
    [InlineData(FlightPhase.AtStand, "国航幺两三四 航路 R1")]
    [InlineData(FlightPhase.Cruise, "CCA1234 descend to 7000 feet")]
    [InlineData(FlightPhase.Cruise, "国航幺两三四 下降至7000英尺")]
    [InlineData(FlightPhase.TaxiOut, "CCA1234 runway 17L cleared for takeoff")]
    [InlineData(FlightPhase.TaxiOut, "国航幺两三四 跑道17左可以起飞")]
    public void ExplicitEchoReachesTheOnlyAuthorityOnce(FlightPhase phase, string text)
    {
        var s = new ReadbackScenario(phase);
        var ticket = s.Capture();
        var final = ReadbackScenario.Echo(text);
        var part = s.Bridge.Submit(ticket, 1, final with { IsFinal = false }, En, At);
        Assert.False(part.Accepted || part.Repeat);
        Assert.Empty(part.Message);
        Assert.Equal(0, s.Calls);
        Assert.Same(ticket.Issued, s.Core.Current);
        var next = final with { Sequence = 1 };
        Assert.True(s.Bridge.Submit(ticket, 1, next, En, At).Accepted);
        Assert.False(s.Bridge.Submit(ticket, 1, next, En, At).Accepted);
        Assert.Equal(1, s.Calls);
        Assert.Equal(ClearanceStatus.Active, s.Core.Current!.Status);
        Assert.Contains("Correct readback", s.Bridge.Driver.Tick(At, En)!.Message);
        if (phase == FlightPhase.Cruise) Assert.Equal(7000, s.Core.GetVerifiedAltitude(At)!.Instruction.AltitudeFeet);
        if (phase == FlightPhase.TaxiOut)
            Assert.Equal(RunwayStatus.Reserved, s.Bridge.Driver.Automation.Runway.Inspect("ZBAD", "17L", At));
    }

    [Theory]
    [InlineData("unknown-confidence")]
    [InlineData("low-confidence")]
    [InlineData("non-finite")]
    [InlineData("old-utterance")]
    [InlineData("future")]
    [InlineData("wrong-session")]
    [InlineData("old-generation")]
    [InlineData("negative-sequence")]
    [InlineData("wrong-callsign")]
    [InlineData("wrong-reference")]
    [InlineData("wrong-kind")]
    [InlineData("wrong-frequency")]
    [InlineData("partial-echo")]
    public void RejectsUnboundOrIncompleteFinalBeforeReview(string fault)
    {
        var s = new ReadbackScenario();
        var ticket = s.Capture();
        var echo = ReadbackScenario.Echo();
        var final = fault switch
        {
            "unknown-confidence" => echo with { Confidence = null },
            "low-confidence" => echo with { Confidence = .4 },
            "non-finite" => echo with { Confidence = double.NaN },
            "old-utterance" => echo with { Timestamp = At.AddTicks(-1) },
            "future" => echo with { Timestamp = At.AddTicks(1) },
            "wrong-session" => echo with { SessionId = "another" },
            "negative-sequence" => echo with { Sequence = -1 },
            "wrong-callsign" => echo with { Text = "CCA1243 route R1" },
            "wrong-reference" => echo with { Text = "CCA1234 route R2" },
            "wrong-kind" => echo with { Text = "CCA1234 pushback R1" },
            "wrong-frequency" => echo with { Text = "CCA1234 contact tower 118.100" },
            "partial-echo" => echo with { Text = "CCA1234 route" },
            _ => echo
        };
        Assert.False(s.Bridge.Submit(ticket, fault == "old-generation" ? 2 : 1, final, En, At).Accepted);
        Assert.Equal(0, s.Calls);
        Assert.Same(ticket.Issued, s.Core.Current);
    }

    [Fact]
    public void GenerationRotationAndReplayAreIsolatedEvenForSameFlightAndValues()
    {
        var s = new ReadbackScenario();
        var old = s.Capture();
        var live = s.Capture(2, "new-session");
        var echo = ReadbackScenario.Echo() with { SessionId = "new-session" };
        Assert.False(s.Bridge.Submit(old, 1, echo, En, At).Accepted);
        var other = new ReadbackScenario();
        Assert.Null(s.Bridge.Capture(other.Core.Current, 1, At));
        Assert.False(other.Bridge.Submit(live, 2, echo, En, At).Accepted);
        Assert.False(s.Bridge.Submit(live, 2, echo with { Text = "CCA1234 route R2" }, En, At).Accepted);
        var next = s.Capture(2, "new-session");
        Assert.False(s.Bridge.Submit(next, 2, echo, En, At).Accepted);
        Assert.Equal(0, s.Calls);
        Assert.True(s.Bridge.Submit(next, 2, echo with { Sequence = 1 }, En, At).Accepted);
    }

    [Fact]
    public void ObservedNewGenerationInvalidatesOldTicketBeforeNextCapture()
    {
        var s = new ReadbackScenario();
        var old = s.Capture();
        Assert.False(s.Bridge.Submit(old, 2, ReadbackScenario.Echo(), En, At).Accepted);
        Assert.False(s.Bridge.Submit(old, 1, ReadbackScenario.Echo(), En, At).Accepted);
        Assert.Equal(0, s.Calls);
        Assert.Null(s.Bridge.Capture(old.Issued, 1, At));
        Assert.Same(old.Issued, s.Core.Current);
    }

    [Theory]
    [InlineData("registration-missing")]
    [InlineData("wrong-airport")]
    [InlineData("unavailable")]
    [InlineData("read-only")]
    [InlineData("review-fault")]
    [InlineData("control-lost")]
    [InlineData("reference-revoked")]
    [InlineData("navigation-change")]
    [InlineData("link-cycle")]
    [InlineData("reissued-same")]
    [InlineData("expired")]
    [InlineData("stale-source")]
    public void TrustedReviewAndCoreRevalidationAreBothRequired(string fault)
    {
        var s = new ReadbackScenario();
        var ticket = s.Capture();
        var now = At;
        switch (fault)
        {
            case "registration-missing":
                var offline = new VoiceReadbackBridge(new FlightContinuityEngine(s.Flight.Flight));
                Assert.False(offline.Submit(ticket, 1, ReadbackScenario.Echo(), En, At).Accepted);
                Assert.Null(offline.Driver.Automation.Clearances.Current);
                return;
            case "wrong-airport": s.Review = ReadbackScenario.Context with { AirportIcao = "XXXX" }; break;
            case "unavailable": s.Review = null; break;
            case "read-only": s.Review = ReadbackScenario.Context with { Authority = AuthorityMode.OnlineReadOnly }; break;
            case "review-fault": s.Fail = true; break;
            case "control-lost":
                var seats = s.Bridge.Driver.Automation.Handoffs;
                Assert.True(seats.Offer(seats.Owner, ControllerPosition.Ground, s.Flight.Phase, At, false, true));
                Assert.True(seats.Reject(seats.Id, ControllerPosition.Ground, At)); // same seat, new revision
                break;
            case "reference-revoked": s.Revoked = true; break;
            case "navigation-change": s.Flight.Navigation = new("ZBAD", "ZSJN", "2001", "2001"); break;
            case "link-cycle":
                s.Core.SetConnected(false, At);
                s.Core.SetConnected(true, now = At.AddSeconds(1));
                break;
            case "reissued-same":
                Assert.True(s.Core.TryCancel(1, At));
                Assert.True(s.Core.TryIssue(2, ticket.Issued.Instruction, ReadbackScenario.Context, At));
                Assert.Null(s.Bridge.Capture(ticket.Issued, 1, At));
                break;
            case "expired": now = At.AddSeconds(45); break;
            case "stale-source": now = At.AddSeconds(6); break;
        }
        var answer = s.Bridge.Submit(ticket, 1, ReadbackScenario.Echo(), En, now);
        Assert.False(answer.Accepted || answer.Repeat);
        Assert.Contains("Verify", answer.Message);
        Assert.NotEqual(ClearanceStatus.Active, s.Core.Current!.Status);
        if (fault == "wrong-airport")
        {
            Assert.Equal(1, s.Calls);
            Assert.Equal(ClearanceStatus.Interrupted, s.Core.Current.Status);
        }
    }
}
