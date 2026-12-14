using ATCX.Core.Continuity;
using ATCX.Core.Domain;
using Xunit;

namespace ATCX.Core.Tests;

public sealed class RunwayPhysicalObservationTests
{
    private static readonly FlightIdentity Flight = new("ZBAD", "ZSJN", "CCA1234", "A320");
    private static readonly DateTimeOffset Start = DateTimeOffset.UnixEpoch;
    private const Language En = Language.InternationalEnglish;

    [Theory]
    [InlineData(FlightPhase.Takeoff, false, true, false, FlightPhase.Climb)]
    [InlineData(FlightPhase.Final, false, true, true, FlightPhase.Landing)]
    [InlineData(FlightPhase.Approach, true, false, true, FlightPhase.Landing)]
    public void ConfirmedPhysicalMotionIsRecordedWithoutAuthority(FlightPhase from, bool hold,
        bool unable, bool onGround, FlightPhase expected)
    {
        var engine = ArriveAt(from);
        var host = new FlightAutomation(engine, resumedAt: Start);
        if (hold) host.Receive("established in hold", En, Start);
        if (unable) host.Receive("unable", En, Start);
        Assert.Equal(hold, engine.IsHolding);
        Assert.Equal(unable, engine.Unable);
        FlightContact? contact = null;
        for (int i = 1; i <= 3; i++)
        {
            var at = Start.AddSeconds(i);
            engine.Inputs.Publish(FlightSource.Simulator,
                new(at, onGround, onGround ? 0 : 500, onGround ? 0 : 700, 120), at);
            contact = host.Tick(at, En);
            Assert.Equal(i < 3 ? from : expected, engine.Phase);
        }
        Assert.NotNull(contact);
        Assert.False(contact.IsOperationalClearance);
        Assert.Contains("Unauthorized or unverified runway movement", contact.Message);
        Assert.Null(host.Clearances.Current);
    }

    private static FlightContinuityEngine ArriveAt(FlightPhase phase)
    {
        var engine = new FlightContinuityEngine(Flight);
        for (var i = (int)FlightPhase.Pushback; i <= (int)phase; i++)
            engine.Report((FlightPhase)i, Start, En);
        Assert.Equal(phase, engine.Phase);
        return engine;
    }

    [Fact]
    public void OrdinaryDescentStillDoesNotAdvanceWhenUnable()
    {
        var engine = ArriveAt(FlightPhase.Cruise);
        new FlightDialogue(engine).Receive("unable", En, Start);
        Assert.True(engine.Unable);
        for (int i = 1; i <= 4; i++)
        {
            var at = Start.AddSeconds(i);
            engine.Inputs.Publish(FlightSource.Simulator, new(at, false, 26000 - 100 * i, -1400, 300), at);
            engine.Tick(at, En);
        }
        Assert.Equal(FlightPhase.Cruise, engine.Phase);
    }
}
