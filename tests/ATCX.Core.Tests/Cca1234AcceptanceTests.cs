using ATCX.Core.Acc;
using ATCX.Core.Continuity;
using ATCX.Core.Domain;
using ATCX.SimConnect.Windows;
using ATCX.Speech;
using ATCX.Speech.Audio;
using ATCX.Speech.Doubao;
using Xunit;

namespace ATCX.Core.Tests;

/// <summary>Training replay only. All coordinates, tracks, cycles, sectors, frequencies and targets are synthetic.</summary>
public class Cca1234AcceptanceTests
{
    private const Language Zh = Language.ChineseMandarin;
    private const Language En = Language.InternationalEnglish;
    private static readonly FlightIdentity Case = new("ZBAD", "ZSJN", "CCA1234", "A320");

    [Theory]
    [InlineData(Zh, "2610", "2610", false, NavigationMode.MatchingLabels)]
    [InlineData(En, "2001", "2001", false, NavigationMode.MatchingLabels)]
    [InlineData(Zh, "2001", "2610", false, NavigationMode.Mismatch)]
    [InlineData(En, "2610", "2001", false, NavigationMode.Mismatch)]
    [InlineData(Zh, "2610", "2610", true, NavigationMode.Mismatch)]
    [InlineData(En, null, "2001", false, NavigationMode.Partial)]
    [InlineData(Zh, null, null, false, NavigationMode.Unavailable)]
    public async Task GateToGateWithSourceLoss(Language language, string? plan, string? aircraft,
        bool absentFix, NavigationMode navigation)
    {
        var json = plan is null ? "{invalid" :
            System.Text.Json.JsonSerializer.Serialize(new { origin = new { icao_code = "ZBAD" }, destination = new { icao_code = "ZSJN" }, general = new { airac = plan } });
        var engine = new FlightContinuityEngine(Case)
        {
            Navigation = NavigationEvidence.FromPlanJson(json) with { AircraftCycle = aircraft, MissingFix = absentFix },
            Levels = new TrainingLevels(18000, 6000)
        };
        var dialogue = new FlightDialogue(engine);
        var now = DateTimeOffset.UnixEpoch;
        var log = new List<FlightContact>();
        var zh = language == Zh;
        FlightContact Report(string chinese, string english)
        {
            var result = dialogue.Receive(zh ? chinese : english, language, now);
            log.Add(result);
            return result;
        }

        // Exercise the same DLL-free decoder and ACC classes used by the WPF host.
        NationalAirportPoint[] points = [new("TEST-A","CN",new(1,1)), new("TEST-B","CN",new(1,4))];
        var grid = new NationalAirspaceBuilder().Build(points);
        var radar = new AccRadarAutomationMonitor(new AccSectorDirectory(grid.Sectors));
        var routes = new NationalRoutePathBuilder().Build(new NationalRouteNetworkBuilder().Build(points));
        var route = Assert.Single(routes.Airways);
        var tracker = new AccRouteTracker(new SimulatedRouteDirectory(routes.Fixes, routes.Airways));
        double progress = 0;
        void Frame(double lon, bool ground, double altitude, double vertical, double speed)
        {
            now = now.AddSeconds(1);
            var data = SimConnectNativeClient.Decode([1, lon, altitude, speed, 90, vertical, ground ? 1 : 0, speed],
                null, now, now)!; // No radio feed is available.
            var own = SimConnectAccTrackAdapter.FromOwnAircraft(data.LatitudeDegrees, data.LongitudeDegrees,
                altitude, speed, 90, now, Case.Callsign, vertical);
            var result = tracker.Track(new AccAircraftTrack(Case.Callsign, own.Position, altitude, speed, 90, route.Ident));
            Assert.False(result.IsDeviating);
            Assert.True(result.ProgressPercent >= progress);
            progress = result.ProgressPercent;
            Assert.NotNull(Assert.Single(radar.Evaluate([own]).Assignments).SectorId);
            engine.Inputs.Publish(FlightSource.Simulator, new(data.ReceivedAtUtc, data.OnGround!.Value,
                data.AltitudeFeet, data.VerticalSpeedFpm, data.GroundSpeedKnots!.Value), now);
            if (engine.Tick(now, language) is { } call) log.Add(call);
        }

        Frame(1, true, 0, 0, 0);
        Report("请求推出", "request pushback");
        Report("正在推出", "pushing back");
        Assert.Equal(FlightPhase.Pushback, Report("推出完成", "pushback complete").Phase);
        Report("正在滑出", "taxiing out");
        Assert.Equal(ControllerPosition.Tower, Report("到达等待点", "at holding point").Seat);
        Assert.Equal(FlightPhase.TaxiOut, Report("请求起飞", "request takeoff").Phase);
        Assert.Contains("18000", Report("开始起飞滑跑", "rolling").Message);
        for (var i = 0; i < 3; i++) Frame(1.1, false, 500 + i * 20, 1200, 170);
        Assert.Equal(FlightPhase.Climb, engine.Phase);

        // Lost telemetry, no backup, heartbeat and restoration at the original phase.
        now = now.AddSeconds(6);
        log.Add(engine.Tick(now, language)!);
        Assert.Equal(TrackingMode.PilotReports, log[^1].Tracking);
        Assert.DoesNotContain("18000", log[^1].Message);
        now = now.AddSeconds(60);
        log.Add(engine.Tick(now, language)!);
        Assert.Equal(FlightPhase.Climb, log[^1].Phase);
        Frame(1.5, false, 16000, 1100, 250);
        Assert.Equal(TrackingMode.Simulator, log[^1].Tracking);
        for (var i = 0; i < 16; i++) Frame(2, false, 18000, 0, 270);
        Assert.Equal(FlightPhase.Cruise, engine.Phase);
        Assert.Contains("6000", log[^1].Message);
        Assert.Equal(FlightPhase.Cruise, Report("请求下降", "request descent").Phase);
        for (var i = 0; i < 3; i++) Frame(2.5, false, 17950 - i * 20, -1200, 250);
        Assert.Equal(FlightPhase.Descent, engine.Phase);
        Frame(3, false, 6000, -600, 200);
        Report("开始进近", "on approach");
        Report("最后进近", "on final");
        for (var i = 0; i < 3; i++) Frame(4, true, 0, 0, 100 - i * 10);
        Assert.Equal(FlightPhase.Landing, engine.Phase);
        Frame(4, true, 0, 0, 12);
        Report("已脱离跑道", "runway vacated");
        Assert.Equal(FlightPhase.TaxiIn, Report("已停稳到位", "parked").Phase);
        Frame(4, true, 0, 0, 0);
        Report("已停稳到位", "parked");
        Assert.Equal(100d, progress, 4);
        Assert.Null(engine.Tick(now.AddHours(1), language));
        Assert.Equal(Enum.GetValues<FlightPhase>(), log.Select(x => x.Phase).Distinct().ToArray());
        Assert.Equal(6, log.Select(x => x.Seat).Distinct().Count());

        var voices = new ControllerVoiceAssignments();
        foreach (var seat in Enum.GetValues<ControllerPosition>())
            voices.SetSelection(new(seat, seat + "-zh", seat + "-en"));
        var audio = new RecordingAudio();
        var tts = new FlightVoice(audio, audio);
        foreach (var call in log)
        {
            Assert.False(call.IsOperationalClearance);
            Assert.Equal(navigation, call.Navigation);
            Assert.Contains(zh ? "国航幺两三四" : "AIR CHINA Wun Too Tree Fower", call.Message);
            Assert.Equal(VoiceResult.Played, await tts.SpeakAsync(call, voices, default));
            Assert.Equal(call.Seat + (zh ? "-zh" : "-en"), audio.Last!.VoiceId);
            Assert.Equal(call.Message, audio.Last.Text);
        }
        Assert.Equal(log.Count, audio.Count);
    }

    [Theory]
    [InlineData("A320", Zh)]
    [InlineData("unknown model", En)]
    public void PilotReportsOnlyWithNoPlanOrSimulator(string model, Language language)
    {
        var engine = new FlightContinuityEngine(Case with { Aircraft = model });
        var dialogue = new FlightDialogue(engine);
        var reports = language == Zh
            ? new[] { "正在推出","正在滑出","开始起飞滑跑","已离地","进入巡航","开始下降","开始进近","最后进近","已接地","已脱离跑道","已停稳到位" }
            : new[] { "pushing back","taxiing out","rolling","airborne","established in cruise","descending",
                "on approach","on final","touchdown","runway vacated","parked" };
        var i = 0;
        foreach (var report in reports)
        {
            var call = dialogue.Receive(report, language, DateTimeOffset.UnixEpoch.AddMinutes(++i));
            Assert.Equal((FlightPhase)i, call.Phase);
            Assert.Equal(TrackingMode.PilotReports, call.Tracking);
            Assert.Equal(NavigationMode.Unavailable, call.Navigation);
            Assert.False(call.IsOperationalClearance);
        }
        Assert.Equal(FlightPhase.Parked, engine.Phase);
    }

    internal sealed class RecordingAudio : ITtsProvider, IAudioOutput
    {
        public string Name => "offline";
        public SpeechRequest? Last { get; private set; }
        public int Count { get; private set; }
        public Task<SpeechAudio> SynthesizeAsync(SpeechRequest request, CancellationToken cancellationToken = default)
        {
            Last = request;
            return Task.FromResult(new SpeechAudio(new MemoryStream(), "test", Name, "training"));
        }
        public Task PlayAsync(Stream audio, string contentType, CancellationToken cancellationToken = default)
        { Count++; return Task.CompletedTask; }
        public Task StopAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
    }
}
