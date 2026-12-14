using ATCX.Core.Continuity;
using ATCX.Core.Domain;
using Xunit;

namespace ATCX.Core.Tests;

public class PilotSpeechTests
{
    private const Language Zh = Language.ChineseMandarin;
    private const Language En = Language.InternationalEnglish;
    private const string Id = "CCA1234";

    [Theory]
    [InlineData(Zh, "国航幺两三四，申请推出。", "请求推出")]
    [InlineData(Zh, "国航 一 二 三 四 跑道已脱离", "已脱离跑道")]
    [InlineData(Zh, "国航1234，请重复", "重复")]
    [InlineData(En, "Air China Wun Too Tree Fower, request take off.", "request takeoff")]
    [InlineData(En, "AIR CHINA one two three four   vacated runway", "runway vacated")]
    [InlineData(En, "cca1234, REQUEST PUSH BACK", "request pushback")]
    [InlineData(En, "Air China 1234, going around", "going around")]
    [InlineData(En, "request lower altitude", "request descent")]
    public void RecognizesOnlyCompletePilotPhrases(Language language, string input, string expected)
        => Assert.Equal(expected, PilotSpeech.Recognize(input, 0.75f, language, Id));

    [Theory]
    [InlineData(En, "not on final")]
    [InlineData(En, "request descent descending")]
    [InlineData(En, "CCA12345 airborne")]
    [InlineData(En, "Air China one two three five airborne")]
    [InlineData(En, "airborne?")]
    [InlineData(En, "已离地")]
    [InlineData(Zh, "国航幺两三五，正在推出")]
    [InlineData(Zh, "未脱离跑道")]
    [InlineData(Zh, "还没有开始下降")]
    public void WrongAircraftNegationOrQuestionCannotBecomeReport(Language language, string input)
        => Assert.Null(PilotSpeech.Recognize(input, 1, language, Id));

    [Fact]
    public void ConfidenceMustBeFiniteAndInRange()
    {
        foreach (var score in new[] { -1f, 0.749f, float.NaN, float.PositiveInfinity, 1.01f })
            Assert.Null(PilotSpeech.Recognize("airborne", score, En, Id));
    }

    [Theory]
    [InlineData(Zh)]
    [InlineData(En)]
    public void MicrophoneChoicesRoundTripThroughDialogueVocabulary(Language language)
    {
        var dialogue = FlightDialogue.Vocabulary(language);
        var grammar = PilotSpeech.Vocabulary(language, Id);
        Assert.All(dialogue, word => Assert.Contains(word, grammar));
        foreach (var item in grammar)
        {
            var result = PilotSpeech.Recognize(item, 1, language, Id);
            Assert.NotNull(result);
            Assert.Contains(result, dialogue);
        }
    }

    [Fact]
    public void RequestDoesNotAdvanceButMatchingReportDoes()
    {
        var engine = new FlightContinuityEngine(new("ZBAD","ZSJN",Id,"A320"));
        var dialogue = new FlightDialogue(engine);
        var time = DateTimeOffset.UnixEpoch;
        var request = PilotSpeech.Recognize("Air China one two three four request push back", 1, En, Id);
        var report = PilotSpeech.Recognize("国航幺两三四，正在推离", 1, Zh, Id);
        Assert.Equal(FlightPhase.AtStand, dialogue.Receive(request!, En, time).Phase);
        var reply = dialogue.Receive(report!, Zh, time);
        Assert.Equal(FlightPhase.Pushback, reply.Phase);
        Assert.False(reply.IsOperationalClearance);
    }
}
