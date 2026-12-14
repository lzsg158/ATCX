using ATCX.Core.Continuity;
using ATCX.Core.Domain;
using Xunit;

namespace ATCX.Core.Tests;

public class FlightRecoveryTests
{
    private static readonly FlightIdentity Flight = new("ZBAD", "ZSJN", "CCA1234", "A320");
    private static readonly DateTimeOffset Start = DateTimeOffset.UnixEpoch;
    private const Language En = Language.InternationalEnglish;
    private const Language Zh = Language.ChineseMandarin;

    private static FlightContinuityEngine At(FlightPhase phase)
    {
        var engine = new FlightContinuityEngine(Flight) { Levels = new(18000, 6000) };
        foreach (var step in Enum.GetValues<FlightPhase>().Skip(1).Take((int)phase))
            Assert.Equal(step, engine.Report(step, Start, En).Phase);
        return engine;
    }

    private static void Descend(FlightContinuityEngine engine, int second)
    {
        var now = Start.AddSeconds(second);
        engine.Inputs.Publish(FlightSource.Simulator, new(now, false, 16000, -600, 200), now);
        engine.Tick(now, En);
    }

    [Theory]
    [InlineData("进入等待", "退出等待", Zh)]
    [InlineData("established in hold", "leaving hold", En)]
    [InlineData("无法执行", "恢复正常", Zh)]
    [InlineData("unable", "resuming normal operations", En)]
    public void PausesAutoAdvanceWithoutInterruptingCalls(string begin, string end, Language language)
    {
        var engine = At(FlightPhase.Cruise);
        var dialogue = new FlightDialogue(engine);
        Descend(engine, 1);
        Descend(engine, 2);
        Assert.Contains(begin, FlightDialogue.Vocabulary(language));
        var paused = dialogue.Receive(begin, language, Start.AddSeconds(2));
        Assert.DoesNotContain("6000", paused.Message);
        Assert.True(engine.IsHolding || engine.Unable);
        for (var i = 3; i <= 6; i++) Descend(engine, i);
        Assert.Equal(FlightPhase.Cruise, engine.Phase);
        var disconnected = engine.Tick(Start.AddSeconds(12), language)!;
        Assert.Equal(TrackingMode.PilotReports, disconnected.Tracking);
        Assert.False(disconnected.IsOperationalClearance);
        Assert.NotNull(engine.Tick(Start.AddSeconds(72), language));
        dialogue.Receive(end, language, Start.AddSeconds(71));
        Assert.True(engine.IsHolding || engine.Unable);
        dialogue.Receive(end, language, Start.AddSeconds(72));
        Assert.False(engine.IsHolding);
        Assert.False(engine.Unable);
        Descend(engine, 73);
        Descend(engine, 74);
        Assert.Equal(FlightPhase.Cruise, engine.Phase);
        Descend(engine, 75);
        Assert.Equal(FlightPhase.Descent, engine.Phase);
    }

    [Fact]
    public void HoldingRequiresAirbornePhaseAndAnExplicitExit()
    {
        var engine = At(FlightPhase.TaxiOut);
        var dialogue = new FlightDialogue(engine);
        dialogue.Receive("进入等待", Zh, Start);
        Assert.False(engine.IsHolding);
        dialogue.Receive("rolling", En, Start);
        dialogue.Receive("airborne", En, Start);
        dialogue.Receive("进入等待", Zh, Start);
        Assert.True(engine.IsHolding);
        Assert.Equal(FlightPhase.Climb, dialogue.Receive("开始下降", Zh, Start).Phase);
        dialogue.Receive("退出等待", Zh, Start);
        Assert.Equal(FlightPhase.Descent, dialogue.Receive("开始下降", Zh, Start).Phase);
    }

    [Theory]
    [InlineData(FlightPhase.Final)]
    [InlineData(FlightPhase.Approach)]
    public void GoAroundNeverReplaysDepartureLevelAndCanRejoinApproach(FlightPhase phase)
    {
        var engine = At(phase);
        var dialogue = new FlightDialogue(engine);
        engine.Inputs.Publish(FlightSource.Simulator, new(Start, false, 1200, 700, 150), Start);
        var response = dialogue.Receive("going around", En, Start);
        Assert.True(engine.InGoAround);
        Assert.Contains("Going around", response.Message);
        Assert.DoesNotContain("18000", response.Message);
        Assert.Equal(FlightPhase.Approach, dialogue.Receive("开始进近", Zh, Start).Phase);
        Assert.False(engine.InGoAround);
        Assert.Equal(FlightPhase.Final, dialogue.Receive("on final", En, Start).Phase);
    }

    [Fact]
    public void RestoringPreservesConfirmedHoldButNeverReusesLiveData()
    {
        var original = At(FlightPhase.Descent);
        original.Navigation = new("ZBAD", "ZSJN", "2001", "2001");
        original.Inputs.Publish(FlightSource.Simulator, new(Start, false, 9000, 0, 170), Start);
        new FlightDialogue(original).Receive("进入等待", Zh, Start);
        var checkpoint = original.Capture(Start);
        var engine = new FlightContinuityEngine(Flight);
        Assert.True(engine.TryResume(checkpoint, Start.AddMinutes(1), true));
        Assert.Null(engine.Tick(Start, En));
        var first = engine.Tick(Start.AddMinutes(1), Zh)!;
        Assert.Contains("等待", first.Message);
        Assert.Equal(TrackingMode.PilotReports, first.Tracking);
        Assert.Equal(NavigationMode.Unavailable, first.Navigation);
        Assert.Equal(FlightPhase.Descent, first.Phase);
        Assert.False(first.IsOperationalClearance);
        Assert.False(engine.TryResume(checkpoint, Start.AddMinutes(2), true));
    }

    [Fact]
    public void RejectsUnconfirmedWrongFlightStaleContradictoryOrClosedRecovery()
    {
        var checkpoint = At(FlightPhase.Cruise).Capture(Start);
        var session = new FlightContinuityEngine(Flight);
        Assert.False(session.TryResume(checkpoint, Start, false));
        Assert.False(session.TryResume(checkpoint, Start.AddSeconds(-1), true));
        Assert.False(new FlightContinuityEngine(Flight with { Callsign = "CCA999" }).TryResume(checkpoint, Start, true));
        Assert.False(session.TryResume(At(FlightPhase.Parked).Capture(Start), Start, true));
        session.Inputs.Publish(FlightSource.Simulator, new(Start, true, 0, 0, 0), Start);
        Assert.False(session.TryResume(checkpoint, Start, true));
        session.Inputs.Publish(FlightSource.AircraftAdapter, new(Start, false, 12000, 0, 200), Start);
        Assert.False(session.TryResume(checkpoint, Start, true));
        Assert.Equal(FlightPhase.AtStand, session.Phase);
    }

    [Fact]
    public void ResumeAtHoldingPointRestoresTowerWithoutPermittingTakeoff()
    {
        var previous = At(FlightPhase.TaxiOut);
        new FlightDialogue(previous).Receive("at holding point", En, Start);
        var engine = new FlightContinuityEngine(Flight);
        Assert.True(engine.TryResume(previous.Capture(Start), Start, true));
        var call = engine.Tick(Start, En)!;
        Assert.Equal(ControllerPosition.Tower, call.Seat);
        Assert.Contains("No takeoff clearance", call.Message);
        Assert.Throws<ArgumentOutOfRangeException>(() => engine.Capture(Start.AddSeconds(-1)));
    }
}
