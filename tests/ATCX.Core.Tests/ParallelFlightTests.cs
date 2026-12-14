using ATCX.Core.Continuity;
using ATCX.Core.Domain;
using ATCX.Core.Plans;
using Xunit;

namespace ATCX.Core.Tests;

public class ParallelFlightTests
{
    private static readonly FlightIdentity Flight = new("ZBAD", "ZSJN", "CCA1234", "A320");
    private static readonly DateTimeOffset Start = DateTimeOffset.UnixEpoch;
    private const Language Zh = Language.ChineseMandarin;
    private const Language En = Language.InternationalEnglish;

    // Interface capability profiles, not aircraft builds. Cycles are test labels only.
    [Theory]
    [InlineData(true, "2610", "2610", false, NavigationMode.MatchingLabels)]
    [InlineData(false, "2001", "2001", false, NavigationMode.MatchingLabels)]
    [InlineData(true, "2001", "2001", false, NavigationMode.MatchingLabels)]
    [InlineData(false, "2610", "2610", false, NavigationMode.MatchingLabels)]
    [InlineData(false, null, null, false, NavigationMode.Unavailable)]
    [InlineData(true, "2610", "2001", false, NavigationMode.Mismatch)]
    [InlineData(true, "2001", "2610", true, NavigationMode.Mismatch)]
    public void Cca1234ReplaysWithGenericOrAdditionalFeed(bool extraFeed, string? cycle, string? onboard,
        bool dropBoth, NavigationMode expected)
    {
        var session = new FlightContinuityEngine(Flight) { Levels = new(18000, 6000) };
        var dialogue = new FlightDialogue(session);
        var t = Start;
        var plan = cycle is null ? null : PlanDraft.Import(
            $"<OFP><origin><icao_code>ZBAD</icao_code></origin><destination><icao_code>ZSJN</icao_code></destination><params><airac>{cycle}</airac></params></OFP>").Plan;
        var snapshot = extraFeed ? new NavigationSnapshot(Flight, t, onboard, null, null, null) : null;
        session.Navigation = NavigationSnapshot.Review(Flight, plan, snapshot, extraFeed ? null : onboard, false, t).Evidence;
        var phases = new HashSet<FlightPhase>();
        var seats = new HashSet<ControllerPosition>();

        void Verify(FlightContact call, FlightPhase phase)
        {
            Assert.Equal(phase, call.Phase);
            Assert.Equal(expected, call.Navigation);
            Assert.False(call.IsOperationalClearance);
            Assert.Contains(call.Language == Zh ? "国航幺两三四" : "AIR CHINA", call.Message);
            phases.Add(phase);
            seats.Add(call.Seat);
        }
        void Say(string input, FlightPhase expectedPhase, Language language = Zh)
        {
            var words = PilotSpeech.Recognize(input, .95f, language, Flight.Callsign);
            Assert.NotNull(words);
            Verify(dialogue.Receive(words!, language, t), expectedPhase);
        }
        void Frame(bool ground, double altitude, double rate, double speed, bool generic = true, bool adapter = true)
        {
            t = t.AddSeconds(1);
            var sample = new FlightSample(t, ground, altitude, rate, speed);
            session.Inputs.Publish(FlightSource.Simulator, generic ? sample : null, t);
            session.Inputs.Publish(FlightSource.AircraftAdapter, extraFeed && adapter ? sample : null, t);
        }

        Frame(true, 0, 0, 0);
        Verify(session.Tick(t, Zh)!, FlightPhase.AtStand);
        Say("国航幺两三四，正在推出", FlightPhase.Pushback);
        Say("推出完毕", FlightPhase.Pushback);
        Say("taxiing out", FlightPhase.TaxiOut, En);
        Say("到达等待点", FlightPhase.TaxiOut);
        Say("rolling", FlightPhase.Takeoff, En);
        for (int i = 0; i < 3; i++)
        {
            Frame(false, 400 + i * 20, 1100, 160);
            if (session.Tick(t, Zh) is { } call) Verify(call, i < 2 ? FlightPhase.Takeoff : FlightPhase.Climb);
        }
        Assert.Equal(FlightPhase.Climb, session.Phase);
        Frame(false, 12000, 900, 220, generic: false, adapter: !dropBoth);
        var lost = session.Tick(t, Zh)!;
        Verify(lost, FlightPhase.Climb);
        Assert.Equal(extraFeed && !dropBoth ? TrackingMode.AircraftAdapter : TrackingMode.PilotReports, lost.Tracking);
        // Remove model input and verify the generic source alone, then reconnect.
        Frame(false, 14000, 800, 240, adapter: false);
        Assert.Equal(TrackingMode.Simulator, session.Tick(t, Zh)!.Tracking);
        Frame(false, 18000, 0, 230);
        Say("进入巡航", FlightPhase.Cruise);
        Say("established in hold", FlightPhase.Cruise, En);
        t = t.AddMinutes(1);
        Verify(session.Tick(t, En)!, FlightPhase.Cruise);
        Assert.True(session.IsHolding);

        var checkpoint = session.Capture(t);
        session = new(Flight);
        Assert.True(session.TryResume(checkpoint, t, true));
        Assert.True(session.IsHolding);
        session.Navigation = NavigationSnapshot.Review(Flight, plan, snapshot, extraFeed ? null : onboard, false, t).Evidence;
        dialogue = new(session);
        Say("退出等待", FlightPhase.Cruise);
        Say("request descent", FlightPhase.Cruise, En);
        for (int i = 0; i < 3; i++)
        {
            Frame(false, 17800 - i * 20, -1200, 240, generic: !extraFeed);
            if (session.Tick(t, En) is { } call) Verify(call, i < 2 ? FlightPhase.Cruise : FlightPhase.Descent);
        }
        Assert.Equal(FlightPhase.Descent, session.Phase);
        Frame(false, 6000, -500, 175);
        Say("开始进近", FlightPhase.Approach);
        Say("on final", FlightPhase.Final, En);
        Say("复飞", FlightPhase.Climb);
        Assert.True(session.InGoAround);
        Say("开始进近", FlightPhase.Approach);
        Say("最后进近", FlightPhase.Final);
        Frame(true, 0, 0, 60);
        Say("已接地", FlightPhase.Landing);
        Frame(true, 0, 0, 12);
        Say("runway vacated", FlightPhase.TaxiIn, En);
        Frame(true, 0, 0, 0);
        Say("已停稳到位", FlightPhase.Parked);
        Assert.Equal(Enum.GetValues<FlightPhase>().Length, phases.Count);
        Assert.Equal(6, seats.Count);
        Assert.Null(session.Tick(t.AddMinutes(1), Zh));
    }

    [Fact]
    public void ImmediateAdapterReconnectionCannotMixConfirmations()
    {
        var session = new FlightContinuityEngine(Flight);
        foreach (var step in new[] { FlightPhase.Pushback, FlightPhase.TaxiOut, FlightPhase.Takeoff })
            session.Report(step, Start, Zh);
        for (var i = 1; i <= 5; i++)
        {
            var now = Start.AddSeconds(i);
            if (i == 3) session.Inputs.Publish(FlightSource.AircraftAdapter, null, now);
            session.Inputs.Publish(FlightSource.AircraftAdapter, new(now, false, 300, 950, 160), now);
            session.Tick(now, Zh);
            Assert.Equal(i < 5 ? FlightPhase.Takeoff : FlightPhase.Climb, session.Phase);
        }
    }

    [Fact]
    public void ComparisonIsScopedByTimeIdentityCycleAndPilotFlags()
    {
        var item = NavigationSnapshot.Parse("""
            {"Flight":{"Origin":"ZBAD","Destination":"ZSJN","Callsign":"CCA1234","Aircraft":"A320"},
            "CapturedUtc":"1970-01-01T00:00:00Z","Cycle":"2001"}
            """);
        Assert.True(item.Applies(Flight, Start));
        Assert.False(item.Applies(Flight with { Callsign = "OTHER" }, Start));
        Assert.False(item.Applies(Flight, Start.AddMinutes(16)));
        Assert.False(item.Applies(Flight, Start.AddSeconds(-1)));
        Assert.True(NavigationSnapshot.Review(Flight, null, item, "2610", false, Start).HasConflict);
        Assert.True(NavigationSnapshot.Review(Flight, null, item, "2001", true, Start).Evidence.MissingFix);
        Assert.Null(NavigationSnapshot.Review(Flight, null, item, null, false, Start.AddMinutes(16)).Evidence.AircraftCycle);
        Assert.Throws<InvalidDataException>(() => NavigationSnapshot.Parse("{}"));
    }
}
