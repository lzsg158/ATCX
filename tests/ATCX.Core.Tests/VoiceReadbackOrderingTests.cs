using ATCX.Core.Control;
using ATCX.Core.Continuity;
using ATCX.Core.Domain;
using ATCX.Core.Engine;
using ATCX.Speech.VoicePro;
using Xunit;
using static ATCX.Core.Tests.ReadbackScenario;

namespace ATCX.Core.Tests;

// Exercise the serialized host boundary, not a live recognizer or microphone.
public sealed class VoiceReadbackOrderingTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void NewChannelPartialRetiresOldVoiceAndTextBeforeReplacementCapture(bool typed)
    {
        var s = new ReadbackScenario();
        var stale = s.Capture();
        var partial = Echo() with { IsFinal = false, SessionId = "new-session" };
        var ignored = s.Bridge.Submit(stale, 2, partial, En, At);
        Assert.False(ignored.Accepted || ignored.Repeat);
        Assert.Empty(ignored.Message);

        var late = typed ? s.Bridge.SubmitText(stale, 1, Correct, En, At)
            : s.Bridge.Submit(stale, 1, Echo(), En, At);
        Assert.False(late.Accepted || late.Repeat);
        Assert.Null(s.Bridge.Capture(stale.Issued, 1, At));
        Assert.Equal(0, s.Calls);
        Assert.Same(stale.Issued, s.Core.Current);

        var fresh = s.Capture(2, "new-session");
        Assert.True(s.Bridge.SubmitText(fresh, 2, "国航幺两三四 航路 R1", Zh, At).Accepted);
        Assert.Equal(1, s.Calls);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    public void OlderOrDuplicateFinalCannotOvertakeBoundPartial(long sequence)
    {
        var s = new ReadbackScenario();
        var ticket = s.Capture();
        var partial = Echo(sequence: 2) with { IsFinal = false };
        Assert.Empty(s.Bridge.Submit(ticket, 1, partial, En, At).Message);
        var late = s.Bridge.Submit(ticket, 1, Echo(sequence: sequence), En, At);
        Assert.False(late.Accepted || late.Repeat);
        Assert.Equal(0, s.Calls);
        Assert.Same(ticket.Issued, s.Core.Current);

        Assert.True(s.Bridge.Submit(ticket, 1, Echo(sequence: 3), En, At).Accepted);
        Assert.Equal(ClearanceStatus.Active, s.Core.Current!.Status);
        Assert.Equal(1, s.Calls);
    }

    [Fact]
    public void UnboundPartialsCannotPoisonLiveSequence()
    {
        var s = new ReadbackScenario();
        var old = s.Capture();
        var live = s.Capture(2, "live");
        var partial = Echo(sequence: 99) with { IsFinal = false, SessionId = "live" };
        Assert.Empty(s.Bridge.Submit(old, 1, partial, En, At).Message);
        Assert.Empty(s.Bridge.Submit(live, 2, partial with { SessionId = "other" }, En, At).Message);
        Assert.Empty(s.Bridge.Submit(live, 2, partial with { Timestamp = At.AddTicks(-1) }, En, At).Message);
        Assert.Empty(s.Bridge.Submit(live, 2, partial with { Timestamp = At.AddTicks(1) }, En, At).Message);
        Assert.True(s.Bridge.Submit(live, 2, Echo() with { SessionId = "live" }, En, At).Accepted);
        Assert.Equal(1, s.Calls);
    }

    private sealed class ReentrantReviewer : IVoiceReadbackController
    {
        public Action<string>? OnCheck { get; set; }
        public bool Reviewed { get; private set; }

        public SimulationInput? Poll(SimulationFrame frame) =>
            new SimulationInput.Issue(frame, 1, new(ClearanceKind.Route, "R1"), Context);

        public bool VerifyReference(FlightIdentity flight, NavigationEvidence nav, ClearanceInstruction instruction)
        {
            OnCheck?.Invoke(Reviewed ? "commit" : "refresh");
            return instruction.Route == "R1";
        }

        public OperationalContext? ReviewReadback(FlightIdentity flight, ClearanceRecord issued, DateTimeOffset now)
        {
            Reviewed = true;
            OnCheck?.Invoke("review");
            return Context;
        }
    }

    [Theory]
    [InlineData("refresh", "partial")]
    [InlineData("review", "partial")]
    [InlineData("review", "replace")]
    [InlineData("review", "same-channel")]
    [InlineData("review", "withdraw")]
    [InlineData("commit", "replace")]
    [InlineData("commit", "same-channel")]
    public void SupersededDuringSynchronousReviewCannotActivateOrConsumeReplacement(string stage, string action)
    {
        var session = new FlightContinuityEngine(new("ZBAD", "ZSJN", "CCA1234", "A320"))
            { Navigation = new("ZBAD", "ZSJN", "2612", "2612") };
        session.Inputs.Publish(FlightSource.Simulator, new(At, true, 0, 0, 0), At);
        var source = new ReentrantReviewer();
        var bridge = new VoiceReadbackBridge(session, source);
        var core = bridge.Driver.Automation.Clearances;
        bridge.Driver.Tick(At, En);
        var old = Assert.IsType<VoiceReadbackTicket>(bridge.Capture(core.Current, 1, At, "audio"));
        VoiceReadbackTicket? replacement = null;
        source.OnCheck = phase =>
        {
            if (phase != stage) return;
            source.OnCheck = null;
            if (action == "partial")
                bridge.Submit(old, 2, Echo() with { IsFinal = false, SessionId = "new" }, En, At);
            else if (action == "withdraw") bridge.Capture(null, 1, At);
            else if (action == "same-channel") replacement = bridge.Capture(core.Current, 1, At, "audio");
            else replacement = bridge.Capture(core.Current, 2, At, "new");
        };

        var result = bridge.Submit(old, 1, Echo(), En, At);
        Assert.Null(source.OnCheck);
        Assert.False(result.Accepted || result.Repeat);
        Assert.Same(old.Issued, core.Current);
        Assert.Equal(stage != "refresh", source.Reviewed);
        Assert.False(bridge.SubmitText(old, 1, Correct, En, At).Accepted);
        if (action is "partial" or "withdraw")
            replacement = bridge.Capture(core.Current, 2, At, "new");
        Assert.NotNull(replacement);
        Assert.True(bridge.SubmitText(replacement, replacement.Generation, Correct, En, At).Accepted);
        Assert.Equal(ClearanceStatus.Active, core.Current!.Status);
    }

    [Fact]
    public void CoreRechecksVetoAfterReferenceCallbackWithoutCancellingTheInstruction()
    {
        var flight = new FlightContinuityEngine(new("ZBAD", "ZSJN", "CCA1234", "A320"))
            { Navigation = new("ZBAD", "ZSJN", "2612", "2612") };
        flight.Inputs.Publish(FlightSource.Simulator, new(At, true, 0, 0, 0), At);
        using var attempt = new CancellationTokenSource();
        var reviewing = false;
        var core = new ClearanceSession(flight, () => ControllerPosition.Clearance, () => false, () => 1,
            instruction =>
            {
                if (reviewing) attempt.Cancel();
                return instruction.Route == "R1";
            });
        var route = new ClearanceInstruction(ClearanceKind.Route, "R1");
        Assert.True(core.TryIssue(1, route, Context, At));
        var issued = core.Current;
        reviewing = true;
        Assert.False(core.TryReadback(1, "CCA1234", route, Context, At, attempt.Token));
        Assert.True(attempt.IsCancellationRequested);
        Assert.Same(issued, core.Current);
        Assert.Equal(ClearanceFailure.OutOfOrder, core.Failure);
        reviewing = false;
        Assert.True(core.TryReadback(1, "CCA1234", route, Context, At));
    }
}
