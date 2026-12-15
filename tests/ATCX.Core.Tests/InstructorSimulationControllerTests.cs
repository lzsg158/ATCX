using ATCX.Core.Continuity;
using ATCX.Core.Control;
using ATCX.Core.Domain;
using ATCX.Speech.Asr;
using ATCX.Speech.VoicePro;
using Xunit;

namespace ATCX.Core.Tests;

public sealed class InstructorSimulationControllerTests
{
    private static readonly DateTimeOffset At = DateTimeOffset.UnixEpoch;
    private static readonly FlightIdentity Flight = new("ZBAD", "ZSJN", "CCA1234", "A320");
    private static readonly OperationalContext Review = new("ZBAD", null, true, null, false, true, true,
        AuthorityMode.AuthorizedSimulation);
    private const Language En = Language.InternationalEnglish;
    private const ControllerPosition Ground = ControllerPosition.Ground;
    private const string Echo = "CCA1234 hold position";
    private readonly InstructorSimulationController source = new();
    private readonly FlightContinuityEngine session = new(Flight);
    private readonly VoiceReadbackBridge bridge;
    private DateTimeOffset time = At;
    private ClearanceSession Core => bridge.Driver.Automation.Clearances;
    private SimulationFrame Shown => source.Latest!;

    public InstructorSimulationControllerTests()
    {
        bridge = new(session, source);
        Publish();
        Tick();
        bridge.Driver.Receive("pushing back", En, time);
        Tick();
        Assert.Equal(Ground, Shown.Target);
        Decide(InstructorAction.Accept);
        Decide(InstructorAction.CompleteHandoff);
        Assert.Equal(Ground, Shown.Owner);
        Assert.Null(Shown.Target);
    }

    private void Publish(long generation = 1) => session.Inputs.Publish(FlightSource.Simulator,
        new FlightSample(time, true, 50, 0, 0) { Simulator = new(generation, "A320", "Synthetic aircraft") }, time);
    private void Tick() => bridge.Driver.Tick(time, En);
    private void Decide(InstructorAction action, OperationalContext? context = null)
    {
        source.Dispatch(new(Shown, action, Ground, context, new(ClearanceKind.HoldPosition)), Tick);
        Tick(); // observe the post-dispatch state; not a second instruction
    }
    private VoiceReadbackTicket Issue()
    {
        Decide(InstructorAction.Issue, Review);
        Assert.Equal(ClearanceStatus.AwaitingReadback, Core.Current?.Status);
        return Assert.IsType<VoiceReadbackTicket>(bridge.Capture(Core.Current, 1, time, "ptt"));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ExplicitIndependentReviewStillRequiresAnExactCoreEcho(bool voice)
    {
        var ticket = Issue();
        Assert.False(bridge.SubmitText(ticket, 1, Echo, En, time).Accepted);
        Decide(InstructorAction.RecheckReadback, Review);
        var next = bridge.Capture(Core.Current, 1, time, "ptt");
        Assert.Equal(ClearanceStatus.AwaitingReadback, Core.Current!.Status);
        var reply = voice
            ? bridge.Submit(next, 1, new("ptt", 0, Echo, null, null, .98, true, time), En, time)
            : bridge.SubmitText(next, 1, "国航幺两三四 原地等待", Language.ChineseMandarin, time);
        Assert.True(reply.Accepted);
        Assert.Equal(ClearanceStatus.Active, Core.Current.Status);
        Assert.False(bridge.SubmitText(next, 1, Echo, En, time).Accepted);
        // The instructor has not yet received a new active-state frame: the old
        // pending-state decision is deliberately rejected, even for the same ID.
        Decide(InstructorAction.Cancel);
        Assert.Equal(ClearanceStatus.Active, Core.Current.Status);
        Decide(InstructorAction.Cancel);
        Assert.Equal(ClearanceStatus.Cancelled, Core.Current.Status);
    }

    [Theory]
    [InlineData("expired")]
    [InlineData("new-generation")]
    [InlineData("disconnected")]
    [InlineData("wrong-airport")]
    [InlineData("wrong-seat")]
    [InlineData("no-final")]
    [InlineData("unknown-confidence")]
    [InlineData("wrong-action")]
    [InlineData("closed-station")]
    public void NoReadbackThroughWeakOrChangedEvidence(string variation)
    {
        var ticket = Issue();
        if (variation == "wrong-seat")
            source.Dispatch(new(Shown, InstructorAction.RecheckReadback, ControllerPosition.Tower, Review), Tick);
        else Decide(InstructorAction.RecheckReadback, variation == "wrong-airport"
            ? Review with { AirportIcao = "ZSJN" } : Review);
        if (variation == "expired") { time += TimeSpan.FromSeconds(6); Publish(); }
        if (variation == "new-generation") { time += TimeSpan.FromSeconds(1); Publish(2); }
        if (variation == "disconnected") session.Inputs.Publish(FlightSource.Simulator, null, time);
        if (variation == "closed-station") source.Close(Tick);
        var result = new SpeechRecognitionResult("ptt", 0,
            variation == "wrong-action" ? "CCA1234 runway 17L cleared to land" : Echo,
            null, null, variation == "unknown-confidence" ? null : .98, variation != "no-final", time);
        Assert.False(bridge.Submit(ticket, 1, result, En, time).Accepted);
        Assert.NotEqual(ClearanceStatus.Active, Core.Current!.Status);
    }

    [Fact]
    public void InstructorClosureRevokesCoreLinkAndCannotBeReopenedByANewFlight()
    {
        var ticket = Issue();
        Decide(InstructorAction.RecheckReadback, Review);
        Assert.True(bridge.SubmitText(ticket, 1, Echo, En, time).Accepted);
        source.Close(Tick);
        Assert.False(Core.Connected);
        Assert.Equal(ClearanceStatus.Interrupted, Core.Current!.Status);
        source.Reset();
        var replacement = new VoiceReadbackBridge(new FlightContinuityEngine(Flight), source);
        replacement.Driver.Tick(time, En);
        Assert.False(replacement.Driver.Automation.Clearances.Connected);
    }

    [Fact]
    public void NoPilotOrHeartbeatCanCreateAnIssueOrManufactureAnAuthority()
    {
        bridge.Driver.Receive(Echo, En, time);
        for (var i = 0; i < 10; ++i) Tick();
        Assert.Null(Core.Current);
        foreach (var context in new OperationalContext?[] { null, Review with { WeatherCurrent = false },
            Review with { TrafficPictureFresh = false }, Review with { RunwayStatusVerified = false },
            Review with { Authority = AuthorityMode.OnlineReadOnly } })
        {
            Decide(InstructorAction.Issue, context);
            Assert.Null(Core.Current);
        }
        source.Dispatch(new(Shown, InstructorAction.Issue, Ground, Review, new(ClearanceKind.Taxi, "A")), Tick);
        Assert.Null(Core.Current);
        Assert.False(source.VerifyReference(Flight, session.Navigation, new(ClearanceKind.Route, "R1")));
        source.Dispatch(new(Shown, InstructorAction.Issue, Ground, Review, new(ClearanceKind.HoldPosition)), () => { });
        Tick();
        Assert.Null(Core.Current);
        var old = Shown;
        time += TimeSpan.FromSeconds(1);
        Publish(2);
        source.Dispatch(new(old, InstructorAction.Issue, Ground, Review, new(ClearanceKind.HoldPosition)), Tick);
        Assert.Null(Core.Current);
    }

    // Backup attach + detach can happen between two UI polls. The primary
    // sample and its source revision do not identify that interruption.
    private void RebindBetweenPulses()
    {
        var old = Shown.Observation;
        session.Inputs.Publish(FlightSource.AircraftAdapter, old.Sample, time);
        session.Inputs.Publish(FlightSource.AircraftAdapter, null, time);
        var current = session.Inputs.Observe(time);
        Assert.Same(old.Sample, current.Sample);
        Assert.Equal(old.SourceRevision, current.SourceRevision);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ApprovalCannotFollowAnInterruptedMailbox(bool refreshFirst)
    {
        var old = Shown;
        RebindBetweenPulses();
        if (refreshFirst) Tick();
        source.Dispatch(new(old, InstructorAction.Issue, Ground, Review, new(ClearanceKind.HoldPosition)), Tick);
        Assert.Null(Core.Current);
        Tick();
        Assert.Null(Core.Current);
        Issue(); // A fresh human decision on the next live view is still valid.
    }

    [Fact]
    public void ReboundInvalidatesInstructorReadbackEvenWithUnchangedPrimarySample()
    {
        var ticket = Issue();
        Decide(InstructorAction.RecheckReadback, Review);
        RebindBetweenPulses();
        Tick();
        Assert.Null(source.ReviewReadback(Flight, ticket.Issued, time));
        Assert.False(bridge.SubmitText(ticket, 1, Echo, En, time).Accepted);
        Assert.NotEqual(ClearanceStatus.Active, Core.Current?.Status);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void StaleApprovalCannotReachCoreWithOrWithoutAHeartbeat(bool refreshFirst)
    {
        var ticket = Issue();
        Decide(InstructorAction.RecheckReadback, Review);
        RebindBetweenPulses();
        if (refreshFirst) Tick();
        Assert.False(bridge.SubmitText(ticket, 1, Echo, En, time).Accepted);
        Assert.Equal(ClearanceStatus.Interrupted, Core.Current?.Status);
    }
}
