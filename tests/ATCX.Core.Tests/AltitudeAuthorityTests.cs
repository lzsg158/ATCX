using System.Text;
using ATCX.Core.Continuity;
using ATCX.Core.Control;
using ATCX.Core.Domain;
using ATCX.Core.Vertical;
using Xunit;

namespace ATCX.Core.Tests;

public sealed class AltitudeAuthorityTests
{
    private const Language En = Language.InternationalEnglish;
    private const string Callsign = "CCA1234";
    private static readonly DateTimeOffset T = DateTimeOffset.UnixEpoch;
    private static readonly FlightIdentity Identity = new("ZBAD", "ZSJN", Callsign, "A320");
    private static readonly ClearanceInstruction Descent = new(ClearanceKind.Descend, AltitudeFeet: 7000);
    private static readonly ClearanceInstruction Lower = new(ClearanceKind.Descend, AltitudeFeet: 6000);
    private static readonly OperationalContext Context =
        new("ZSJN", "01", true, false, false, true, true, AuthorityMode.AuthorizedSimulation);

    private readonly FlightContinuityEngine flight = Cruise();
    private readonly ClearanceSession control;
    private long ownerRevision;
    private bool pending;

    public AltitudeAuthorityTests() => control = Bind(flight);

    private static FlightContinuityEngine Cruise()
    {
        FlightContinuityEngine engine = new(Identity);
        for (var i = 1; i <= (int)FlightPhase.Cruise; i++)
            engine.Report((FlightPhase)i, T, En);
        Frame(engine, 0);
        return engine;
    }

    private ClearanceSession Bind(FlightContinuityEngine engine) =>
        new(engine, () => ControllerPosition.Center, () => pending, () => ownerRevision);

    private static DateTimeOffset Frame(FlightContinuityEngine engine, int seconds, int feet = 12000)
    {
        var now = T.AddSeconds(seconds);
        engine.Inputs.Publish(FlightSource.Simulator, new(now, false, feet, 0, 250), now);
        return now;
    }

    private void Activate()
    {
        Assert.True(control.TryIssue(4, Descent, Context, T));
        Assert.True(control.TryReadback(4, Callsign, Descent, Context, T));
        Assert.NotNull(control.GetVerifiedAltitude(T));
    }

    [Fact]
    public void StandaloneManagerPlanAndIncorrectReadbackCannotAuthorizeAnything()
    {
        var other = new AltitudeClearanceManager();
        Assert.True(other.Issue(Callsign, "ACC", 8000, T, T.AddMinutes(5)).Succeeded);
        Assert.Null(control.GetVerifiedAltitude(T));
        Assert.False(control.TryIssue(4, Descent, null, T));
        Assert.False(control.TryIssue(4, new(ClearanceKind.Maintain, AltitudeFeet: 7000), Context, T));
        Assert.True(control.TryIssue(4, Descent, Context, T));
        Assert.False(control.TryReadback(4, Callsign, Lower, Context, T));
        Assert.Null(control.GetVerifiedAltitude(T));
        Assert.Equal(ClearanceFailure.WrongReadback, control.AltitudeAudit[^1].Failure);
        Assert.True(control.TryReadback(4, Callsign, Descent, Context, T));
        Assert.Equal(7000, control.GetVerifiedAltitude(T)!.Instruction.AltitudeFeet);
        Assert.NotNull(control.AltitudeAudit[^1].MirrorId);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void AmendmentSupersedesAtomicallyAndNeedsNewReadback(bool active)
    {
        Assert.True(control.TryIssue(4, Descent, Context, T));
        if (active) Assert.True(control.TryReadback(4, Callsign, Descent, Context, T));
        var before = control.AltitudeAudit;
        Assert.True(control.TryAmendAltitude(4, 7, Lower, Context, Frame(flight, 1)));
        Assert.Equal(active ? 2 : 1, before.Count);
        Assert.Equal(AltitudeAction.Supersede, control.AltitudeAudit[^2].Action);
        Assert.Equal(7L, control.AltitudeAudit[^2].RelatedId);
        Assert.Equal(4L, control.AltitudeAudit[^1].RelatedId);
        Assert.Null(control.GetVerifiedAltitude(T.AddSeconds(1)));
        Assert.False(control.TryReadback(4, Callsign, Descent, Context, T.AddSeconds(1)));
        Assert.False(control.TryCancel(4, T.AddSeconds(1)));
        Assert.False(control.TryReadback(7, Callsign, Descent, Context, T.AddSeconds(1)));
        Assert.True(control.TryReadback(7, Callsign, Lower, Context, Frame(flight, 2)));
        Assert.Equal(6000, control.GetVerifiedAltitude(T.AddSeconds(2))!.Instruction.AltitudeFeet);
        Assert.True(control.TryCancel(7, Frame(flight, 3)));
        Assert.Null(control.GetVerifiedAltitude(T.AddSeconds(3)));
        Assert.Contains("cancelled", control.Tick(T.AddSeconds(3), En));
        Assert.False(control.BlocksHandoff);
    }

    [Fact]
    public void WrongExpectedIdOldTimeInvalidDirectionAndUnauthorizedReplacementDoNotMutate()
    {
        Activate();
        var now = Frame(flight, 1);
        Assert.False(control.TryAmendAltitude(3, 6, Lower, Context, now));
        Assert.False(control.TryAmendAltitude(4, 4, Lower, Context, now));
        Assert.False(control.TryAmendAltitude(4, 6, Descent, Context, now));
        Assert.False(control.TryAmendAltitude(4, 6, Lower, null, now));
        Assert.False(control.TryAmendAltitude(4, 6, Lower with { AltitudeFeet = 16000 }, Context, now));
        Assert.False(control.TryAmendAltitude(4, 6, Lower, Context, T));
        Assert.Null(control.GetVerifiedAltitude(T));
        Assert.Equal(4, control.GetVerifiedAltitude(now)!.Id);
        Assert.Equal(4, control.LastAltitudeId);
        Assert.False(control.TryIssue(long.MaxValue, Lower, Context, now));
        Assert.False(control.TryAmendAltitude(4, long.MaxValue, Lower, Context, now));
        Assert.True(control.TryAmendAltitude(4, 6, Lower, Context, now));
    }

    [Theory]
    [InlineData("telemetry-gap")]
    [InlineData("pending")]
    [InlineData("revision")]
    [InlineData("disconnect")]
    [InlineData("withdraw")]
    [InlineData("phase")]
    public void TerminalEventsNeverReplayAnActiveMirror(string cause)
    {
        Activate();
        var time = Frame(flight, cause == "telemetry-gap" ? 120 : 1);
        switch (cause)
        {
            case "pending": pending = true; break;
            case "revision": ownerRevision++; break;
            case "disconnect": control.SetConnected(false, time); break;
            case "withdraw": flight.Inputs.Publish(FlightSource.Simulator, null, time); break;
            case "phase": flight.Report(FlightPhase.Descent, time, En); break;
        }
        Assert.Null(control.GetVerifiedAltitude(time));
        Assert.Equal(AltitudeAction.Interrupt, control.AltitudeAudit[^1].Action);
        Assert.Equal(control.AltitudeAudit[1].MirrorId, control.AltitudeAudit[^1].MirrorId);
        Assert.NotNull(control.Tick(time, En));
        pending = false;
        var later = Frame(flight, 121);
        control.SetConnected(true, later);
        if (cause == "disconnect") later = Frame(flight, 122);
        Assert.Null(control.GetVerifiedAltitude(later));
        Assert.False(control.TryIssue(4, Lower, Context, later));
        Assert.True(control.TryIssue(5, Lower, Context, later));
    }

    [Fact]
    public void ReachingBoundaryPreservesMonitoringButCompletionCannotBeReplayed()
    {
        Activate();
        var later = Frame(flight, 1, 6900);
        Assert.Equal(7000, control.GetVerifiedAltitude(later)!.Instruction.AltitudeFeet);
        Assert.False(control.TryComplete(4, Context, later)); // crossing below is not capture
        later = Frame(flight, 2, 7000);
        Assert.True(control.TryComplete(4, Context, later));
        Assert.Equal(AltitudeAction.Complete, control.AltitudeAudit[^1].Action);
        Assert.Null(control.GetVerifiedAltitude(later));
        Assert.False(control.TryReadback(4, Callsign, Descent, Context, later));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ConfirmedRestartRestoresHistoryAndReplayFloorNotClearance(bool archive)
    {
        Activate();
        Assert.False(control.TryCancel(4, T.AddSeconds(-1)));
        var now = Frame(flight, 1);
        control.Refresh(now);
        Assert.Throws<ArgumentOutOfRangeException>(() => flight.Capture(T));
        var saved = flight.Capture(now);
        var bytes = control.ExportAltitudeAudit(now);
        Assert.False(new FlightContinuityEngine(Identity).TryResume(saved, T, true));
        var next = new FlightContinuityEngine(Identity);
        Assert.True(next.TryResume(archive ? Cruise().Capture(now) : saved, now, true));
        var resumed = new FlightAutomation(next, resumedAt: now).Clearances;
        if (archive)
        {
            Assert.False(resumed.TryRestoreAltitudeAudit(bytes, now, false));
            Assert.True(resumed.TryRestoreAltitudeAudit(bytes, now, true));
        }
        Assert.False(resumed.TryRestoreAltitudeAudit(bytes, now, true));
        Assert.Null(resumed.Current);
        Assert.Null(resumed.GetVerifiedAltitude(now));
        Assert.Equal(4, resumed.LastAltitudeId);
        Assert.Equal(AltitudeAction.Restart, resumed.AltitudeAudit[^1].Action);
        Assert.NotEqual(control.AltitudeAudit[0].Session, resumed.AltitudeAudit[^1].Session);
        Assert.Contains("fresh instructions", resumed.Tick(now, En));
        Frame(next, 1);
        Assert.False(resumed.TryIssue(4, Descent, Context, now));
        Assert.False(resumed.TryReadback(4, Callsign, Descent, Context, now));
        Assert.True(resumed.TryIssue(5, Descent, Context, now));
        Assert.Null(resumed.GetVerifiedAltitude(now));
        Assert.True(resumed.TryReadback(5, Callsign, Descent, Context, now));
        Assert.NotNull(resumed.GetVerifiedAltitude(now));
        Assert.Equal(Enumerable.Range(1, resumed.AltitudeAudit.Count), resumed.AltitudeAudit.Select(x => x.Sequence));
    }

    [Fact]
    public void CrossFlightMalformedFutureAndInconsistentHistoryAreRejectedWithoutSideEffects()
    {
        Activate();
        var bytes = control.ExportAltitudeAudit(T.AddSeconds(3));
        var another = Bind(new(Identity with { Aircraft = "TEST" }));
        Assert.False(another.TryRestoreAltitudeAudit(bytes, T.AddSeconds(3), true));
        var empty = Bind(Cruise());
        Assert.False(empty.TryRestoreAltitudeAudit(bytes, T, true));
        Assert.False(empty.TryRestoreAltitudeAudit("{"u8, T.AddSeconds(4), true));
        var changed = Encoding.UTF8.GetString(bytes).Replace("\"LastId\":4", "\"LastId\":10");
        Assert.False(empty.TryRestoreAltitudeAudit(Encoding.UTF8.GetBytes(changed), T.AddSeconds(4), true));
        Assert.Empty(empty.AltitudeAudit);
        Assert.Null(empty.Current);
    }

    [Fact]
    public void ReplacingSessionOnSameEngineInvalidatesPreviousProjection()
    {
        Activate();
        var next = Bind(flight);
        Assert.Null(control.GetVerifiedAltitude(T));
        Assert.False(control.TryIssue(9, Descent, Context, T));
        Assert.True(next.TryIssue(5, Descent, Context, T));
        Assert.Null(next.GetVerifiedAltitude(T));
    }

    [Fact]
    public void ManagerRejectsBackdatingAndRecordsExpiryOnceIncludingRevokePath()
    {
        var manager = new AltitudeClearanceManager();
        var end = T.AddMinutes(5);
        var first = manager.Issue(Callsign, "ACC", 9000, T, end).Clearance!;
        Assert.Null(manager.GetActive(Callsign, T.AddTicks(-1)));
        Assert.True(manager.Amend(first.Id, 1, 8000, T.AddSeconds(2)).Succeeded);
        Assert.False(manager.Amend(first.Id, 2, 7000, T).Succeeded);
        Assert.False(manager.Revoke(first.Id, 2, T).Succeeded);
        Assert.Null(manager.GetActive(Callsign, T));
        Assert.NotNull(manager.GetActive(Callsign, T.AddSeconds(4)));
        Assert.False(manager.Revoke(first.Id, 2, T.AddSeconds(3)).Succeeded);
        Assert.False(manager.Revoke(first.Id, 2, end).Succeeded);
        Assert.False(manager.Issue(Callsign, "ACC", 6000, T, end).Succeeded);
        Assert.Null(manager.GetActive(Callsign, T));
        Assert.Single(manager.GetHistory(Callsign), x => x.State == AltitudeClearanceState.Expired);
        Assert.True(manager.Issue(Callsign, "ACC", 6000, end, end.AddMinutes(1)).Succeeded);
    }
}
