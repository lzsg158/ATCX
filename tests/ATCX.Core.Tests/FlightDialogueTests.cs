using ATCX.Core.Continuity;
using ATCX.Core.Domain;
using ATCX.Speech;
using ATCX.Speech.Audio;
using ATCX.Speech.Doubao;
using Xunit;

namespace ATCX.Core.Tests;

public class FlightDialogueTests
{
    private static readonly DateTimeOffset Now = DateTimeOffset.UnixEpoch;
    private static readonly FlightIdentity Flight = new("ZBAD", "ZSJN", "CCA1234", "A320");
    private const Language En = Language.InternationalEnglish;
    private const Language Zh = Language.ChineseMandarin;

    [Theory]
    [InlineData(En, "request pushback", "No clearance")]
    [InlineData(Zh, "请求推出", "不是推出许可")]
    [InlineData(En, "not pushing back", "not understood")]
    [InlineData(Zh, "没有推出", "未能识别")]
    public void RequestsAndNegationsCannotAdvance(Language language, string request, string expected)
    {
        var reply = new FlightDialogue(new(Flight)).Receive(request, language, Now);
        Assert.Equal(FlightPhase.AtStand, reply.Phase);
        Assert.Contains(expected, reply.Message);
        if (language == En) Assert.DoesNotMatch("[一-龥]", reply.Message);
        Assert.False(reply.IsOperationalClearance);
    }

    [Fact]
    public void ClimbAndDescentTargetsRequireLiveHeightAndValidUserInput()
    {
        var engine = new FlightContinuityEngine(Flight) { Levels = new(18000, 6000) };
        var dialogue = new FlightDialogue(engine);
        foreach (var report in new[] { "pushing back", "taxiing out", "rolling", "airborne" })
            dialogue.Receive(report, En, Now);
        Assert.DoesNotContain("18000", engine.Contact(Now, En).Message);
        engine.Inputs.Publish(FlightSource.Simulator, new(Now, false, 10000, 300, 210), Now);
        Assert.Contains("climb target 18000", engine.Tick(Now, En)!.Message);
        var at = Now.AddSeconds(1);
        engine.Inputs.Publish(FlightSource.Simulator, new(at, false, 18000, 0, 210), at);
        Assert.Contains("Confirm established", engine.Tick(at, En)!.Message);
        dialogue.Receive("进入巡航", Zh, at);
        Assert.Equal(FlightPhase.Cruise, dialogue.Receive("request descent", En, at).Phase);
        Assert.Contains("下降目标6000", dialogue.Receive("开始下降", Zh, at).Message);
        Assert.False(new TrainingLevels(100, 200).Valid);
    }

    [Fact]
    public void FinalApproachAndGoAroundChangeSeats()
    {
        var dialogue = new FlightDialogue(new(Flight));
        foreach (var report in new[] { "正在推出", "正在滑出", "开始起飞滑跑", "已离地", "开始下降", "开始进近" })
            dialogue.Receive(report, Zh, Now);
        Assert.Equal(ControllerPosition.Tower, dialogue.Receive("on final", En, Now).Seat);
        Assert.Equal(ControllerPosition.Departure, dialogue.Receive("复飞", Zh, Now).Seat);
    }

    [Fact]
    public async Task SeatLanguageAndCancellationArePreserved()
    {
        var audio = new FakeAudio();
        var voice = new FlightVoice(audio, audio);
        var assignments = new ControllerVoiceAssignments();
        var session = new FlightContinuityEngine(Flight);
        var contact = session.Contact(Now, En);
        Assert.Equal(VoiceResult.Unassigned, await voice.SpeakAsync(contact, assignments, default));
        Assert.Null(audio.Request);
        assignments.SetSelection(new(contact.Seat, "zh", "en"));
        Assert.Equal(VoiceResult.Played, await voice.SpeakAsync(contact, assignments, default));
        Assert.Equal("en", audio.Request!.VoiceId);
        Assert.Equal(contact.Message, audio.Request.Text);
        Assert.Equal(VoiceResult.Played, await voice.SpeakAsync(session.Contact(Now, Zh), assignments, default));
        Assert.Equal("zh", audio.Request!.VoiceId);
        Assert.Equal(VoiceResult.Cancelled, await voice.SpeakAsync(contact, assignments, new CancellationToken(true)));
        Assert.Equal(2, audio.PlayCount);
    }

    [Fact]
    public async Task FailureOrUnresponsiveProviderDoesNotBlockNextTurn()
    {
        var audio = new FakeAudio();
        var voice = new FlightVoice(audio, audio);
        var assignments = new ControllerVoiceAssignments();
        var session = new FlightContinuityEngine(Flight);
        var contact = session.Contact(Now, En);
        assignments.SetSelection(new(contact.Seat, null, "fail"));
        Assert.Equal(VoiceResult.Unavailable, await voice.SpeakAsync(contact, assignments, default));
        assignments.SetSelection(new(contact.Seat, null, "hang"));
        Assert.Equal(VoiceResult.Unavailable, await voice.SpeakAsync(contact, assignments, default, TimeSpan.FromMilliseconds(25)));
        assignments.SetSelection(new(contact.Seat, null, "ok"));
        Assert.Equal(VoiceResult.Played, await voice.SpeakAsync(contact, assignments, default));
        Assert.Equal(1, audio.PlayCount);
    }

    [Fact]
    public void HoldingPointPersistsUntilDepartureAndRejectResetsSeat()
    {
        var session = new FlightContinuityEngine(Flight);
        var dialogue = new FlightDialogue(session);
        Assert.Equal(ControllerPosition.Clearance, dialogue.Receive("到达等待点", Zh, Now).Seat);
        dialogue.Receive("正在推出", Zh, Now);
        dialogue.Receive("正在滑出", Zh, Now);
        var holding = dialogue.Receive("到达等待点", Zh, Now);
        Assert.Contains("未签发起飞许可", holding.Message);
        Assert.Equal(ControllerPosition.Tower, session.Tick(Now.AddMinutes(1), En)!.Seat);
        dialogue.Receive("rolling", En, Now.AddMinutes(1));
        Assert.Equal(FlightPhase.Takeoff, dialogue.Receive("taxiing out", En, Now.AddMinutes(1)).Phase);
        Assert.Equal(ControllerPosition.Ground, dialogue.Receive("rejecting takeoff", En, Now.AddMinutes(1)).Seat);
    }

    private sealed class FakeAudio : ITtsProvider, IAudioOutput
    {
        public string Name => "fake";
        public SpeechRequest? Request { get; private set; }
        public int PlayCount { get; private set; }
        public Task<SpeechAudio> SynthesizeAsync(SpeechRequest request, CancellationToken cancellationToken = default)
        {
            Request = request;
            return request.VoiceId switch
            {
                "fail" => throw new IOException(),
                "hang" => new TaskCompletionSource<SpeechAudio>().Task,
                _ => Task.FromResult(new SpeechAudio(new MemoryStream(), "test", Name, "id"))
            };
        }
        public Task PlayAsync(Stream audio, string contentType, CancellationToken cancellationToken = default)
        { PlayCount++; return Task.CompletedTask; }
        public Task StopAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
    }
}
