using ATCX.Core.Continuity;
using ATCX.Core.Control;
using ATCX.Core.Domain;
using Xunit;

namespace ATCX.Core.Tests;

public sealed class ClearanceRecoveryTests
{
    private const Language En = Language.InternationalEnglish, Zh = Language.ChineseMandarin;
    private const string Callsign = "CCA1234";
    private static readonly DateTimeOffset T = DateTimeOffset.UnixEpoch;
    private static readonly ClearanceInstruction Instruction = new(ClearanceKind.Descend, AltitudeFeet: 7000);
    private static readonly OperationalContext Context = new("ZSJN", "01", true, false, false, true, true,
        AuthorityMode.AuthorizedSimulation);
    private readonly FlightContinuityEngine flight = new(new("ZBAD", "ZSJN", Callsign, "A320"));
    private readonly ClearanceSession session;

    public ClearanceRecoveryTests()
    {
        for (var i = 1; i <= (int)FlightPhase.Cruise; i++)
            flight.Report((FlightPhase)i, T, En);
        session = new(flight, () => ControllerPosition.Center, () => false, () => 1);
        Assert.True(session.TryIssue(10, Instruction, Context, Frame(0)));
    }

    private DateTimeOffset Frame(int seconds, int altitude = 12000)
    {
        var time = T.AddSeconds(seconds);
        flight.Inputs.Publish(FlightSource.Simulator, new(time, false, altitude, 0, 250), time);
        return time;
    }

    [Fact]
    public void MissedAndIncorrectCallsPromptExactValuesWithoutProlongingTheDeadline()
    {
        var expiry = session.Current!.ExpiresAt;
        var first = session.Tick(T, En);
        Assert.Contains("AIR CHINA", first);
        Assert.Contains("7000 feet", first);
        Assert.Null(session.Tick(T, En));
        // Keep simulator frames continuous while waiting for readback.
        for (int i = 1; i < 14; i++) Frame(i);
        Assert.Null(session.Tick(Frame(14), En));
        Assert.Contains("完整复诵", session.Tick(Frame(15), Zh));
        Assert.False(session.TryReadback(10, Callsign, Instruction with { AltitudeFeet = 9000 }, Context, Frame(16)));
        var corrected = session.Tick(Frame(16), Zh);
        Assert.Contains("复诵有误", corrected);
        Assert.Contains("7000", corrected);
        Assert.DoesNotContain("9000", corrected);
        Assert.False(session.TryRequestRepeat(10, "CCA123", Frame(17)));
        Assert.True(session.TryRequestRepeat(10, Callsign, Frame(17)));
        Assert.False(session.TryRequestRepeat(10, Callsign, Frame(17)));
        Assert.Contains("7000 feet", session.Tick(Frame(17), En));
        Assert.Equal(expiry, session.Current.ExpiresAt);
        for (int i = 18; i < 44; i++) Frame(i);
        Assert.True(session.TryReadback(10, Callsign, Instruction, Context, Frame(44)));
        Assert.Contains("Correct readback", session.Tick(Frame(44), En));
        Assert.Null(session.Tick(Frame(44), En));
        Assert.True(session.TryComplete(10, Context, Frame(45, 7000)));
        Assert.Contains("completed", session.Tick(Frame(45), En));
    }

    [Fact]
    public void ExactTimeoutWinsOverBackloggedReadbackAndNoHeartbeatReopensIt()
    {
        Assert.False(session.TryReadback(10, Callsign, Instruction, Context, Frame(45)));
        Assert.Equal(ClearanceStatus.Expired, session.Current!.Status);
        Assert.Contains("expired", session.Tick(Frame(45), En));
        Assert.Null(session.Tick(Frame(46), En));
        Assert.False(session.TryReadback(10, Callsign, Instruction, Context, T.AddSeconds(44)));
        Assert.False(session.TryRequestRepeat(10, Callsign, Frame(46)));
        Assert.False(session.BlocksHandoff);
        Assert.True(session.TryIssue(11, Instruction, Context, Frame(46)));
        Assert.False(session.TryReadback(10, Callsign, Instruction, Context, Frame(47)));
        Assert.True(session.TryReadback(11, Callsign, Instruction, Context, Frame(47)));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void RejectionIsTerminalForOnlyTheAddressedInstruction(bool active)
    {
        if (active) Assert.True(session.TryReadback(10, Callsign, Instruction, Context, T));
        Assert.False(session.TryReject(9, Callsign, T));
        Assert.False(session.TryReject(10, "CCA0000", T));
        Assert.True(session.TryReject(10, Callsign, T));
        Assert.False(session.TryReject(10, Callsign, T));
        Assert.Equal(ClearanceStatus.Rejected, session.Current!.Status);
        Assert.Contains("无法执行", session.Tick(T, Zh));
        Assert.False(session.TryComplete(10, Context, T));
        Assert.False(session.BlocksHandoff);
        Assert.True(session.TryIssue(11, Instruction with { AltitudeFeet = 9000 }, Context, T));
        Assert.False(session.TryReadback(11, Callsign, Instruction, Context, T));
        Assert.Equal(ClearanceStatus.AwaitingReadback, session.Current.Status);
        Assert.Contains("9000", session.Tick(T, En));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void LostRadioUsesTextAndCannotRestorePriorAuthority(bool active)
    {
        if (active) Assert.True(session.TryReadback(10, Callsign, Instruction, Context, T));
        session.SetConnected(false, Frame(1));
        Assert.False(session.Connected);
        Assert.True(session.BlocksHandoff);
        Assert.Equal(ClearanceStatus.Interrupted, session.Current!.Status);
        Assert.Contains("文字", session.Tick(Frame(1), Zh));
        Assert.False(session.TryReadback(10, Callsign, Instruction, Context, Frame(1)));
        Assert.False(session.TryIssue(11, Instruction, Context, Frame(1)));
        session.SetConnected(true, Frame(1)); // Loss wins tied timestamps.
        Assert.False(session.Connected);
        session.SetConnected(false, Frame(2));
        Assert.Null(session.Tick(Frame(2), En));
        Assert.Contains("Radio lost", session.Tick(Frame(31), En));
        session.SetConnected(true, Frame(32));
        session.SetConnected(false, T.AddSeconds(30)); // A late callback cannot tear down the new link.
        Assert.True(session.Connected);
        Assert.Contains("Radio restored", session.Tick(Frame(32), En));
        Assert.Null(session.Tick(Frame(32), En));
        Assert.False(session.BlocksHandoff);
        Assert.False(session.TryComplete(10, Context, Frame(32)));
        Assert.False(session.TryIssue(10, Instruction, Context, Frame(32)));
        Assert.True(session.TryIssue(11, Instruction, Context, Frame(33)));
        Assert.True(session.TryReadback(11, Callsign, Instruction, Context, Frame(34)));
        Assert.True(session.TryComplete(11, Context, Frame(35, 7000)));
    }

    [Fact]
    public void DuplicateLinkHeartbeatRejectsAnOlderOppositeSignalWithoutRepeatingTheMessage()
    {
        session.SetConnected(true, Frame(3));
        session.SetConnected(false, T.AddSeconds(1));
        Assert.True(session.Connected);
        Assert.Equal(ClearanceStatus.AwaitingReadback, session.Current!.Status);
        session.SetConnected(false, Frame(4));
        Assert.Contains("Radio lost", session.Tick(Frame(4), En));
        session.SetConnected(false, Frame(8));
        session.SetConnected(true, T.AddSeconds(7));
        Assert.False(session.Connected);
        Assert.Null(session.Tick(Frame(8), En));
        session.SetConnected(true, Frame(9));
        Assert.True(session.Connected);
    }

    [Fact]
    public void StaleTelemetryTurnsARepeatIntoAnInterruptionRatherThanAReplayedInstruction()
    {
        Assert.True(session.TryRequestRepeat(10, Callsign, T));
        var message = session.Tick(T.AddSeconds(6), En);
        Assert.Contains("void", message);
        Assert.DoesNotContain("7000", message);
        Assert.Equal(ClearanceStatus.Interrupted, session.Current!.Status);
        Assert.False(session.BlocksHandoff);
        Assert.False(session.TryReadback(10, Callsign, Instruction, Context, Frame(7)));
        Assert.True(session.TryIssue(11, Instruction, Context, Frame(7)));
    }

    [Fact]
    public void AnActiveRepeatHasNoNewAuthorityAndCannotBridgeAnObservationGap()
    {
        Assert.True(session.TryReadback(10, Callsign, Instruction, Context, T));
        var expiry = session.Current!.ExpiresAt;
        for (var second = 5; second < 20; second += 5) session.Refresh(Frame(second));
        Assert.True(session.TryRequestRepeat(10, Callsign, Frame(20)));
        Assert.Contains("no new instruction", session.Tick(Frame(20), En));
        Assert.Equal(expiry, session.Current.ExpiresAt);
        Assert.Null(session.Tick(T, En));
        Assert.Contains("void", session.Tick(Frame(120), En));
        Assert.Equal(ClearanceStatus.Interrupted, session.Current.Status);
        Assert.False(session.TryComplete(10, Context, Frame(120)));
    }
}
