using Xunit;
using ATCX.Core.Domain;
using ATCX.Core.Engine;

namespace ATCX.Core.Tests;

public class AtcEngineTests
{
    [Theory]
    [InlineData("请求起飞", Language.ChineseMandarin, PilotIntent.RequestTakeoff)]
    [InlineData("Request taxi", Language.InternationalEnglish, PilotIntent.RequestTaxi)]
    [InlineData("请求推出", Language.ChineseMandarin, PilotIntent.RequestPushback)]
    public void ParsesBilingualRequests(string text, Language language, PilotIntent expected)
        => Assert.Equal(expected, IntentParser.Parse(text, language));

    [Fact]
    public void OnlineReadOnlyModeNeverGrantsClearance()
    {
        var aircraft = new AircraftState(true, true);
        var context = new OperationalContext("ZBAA", "01", true, false, true, true, true,
            AuthorityMode.OnlineReadOnly);
        var response = new AtcEngine().Process(
            new PilotRequest("CCA123", "请求起飞", Language.ChineseMandarin, ControllerPosition.Tower),
            aircraft, context);

        Assert.Equal(DecisionStatus.Blocked, response.Status);
        Assert.False(response.IsOperationalClearance);
    }

    [Fact]
    public void MissingTelemetryFailsClosed()
    {
        var context = new OperationalContext("ZBAA", "01", true, false, true, true, true,
            AuthorityMode.AuthorizedSimulation);
        var result = SafetyGate.Evaluate(PilotIntent.RequestTakeoff, new AircraftState(false), context);
        Assert.Equal(DecisionStatus.NeedsData, result.Status);
    }
}


public class DoubaoConfigurationTests
{
    [Fact]
    public void VoiceProfileSelectsConfiguredLanguageVoice()
    {
        var options = new ATCX.Speech.Doubao.DoubaoTtsOptions
        {
            MandarinVoiceId = "mandarin-test-voice",
            EnglishVoiceId = "english-test-voice"
        };

        Assert.Equal("mandarin-test-voice",
            ATCX.Speech.Doubao.DoubaoVoiceProfile.SelectVoice(
                ATCX.Core.Domain.Language.ChineseMandarin, options));
        Assert.Equal("english-test-voice",
            ATCX.Speech.Doubao.DoubaoVoiceProfile.SelectVoice(
                ATCX.Core.Domain.Language.InternationalEnglish, options));
    }

    [Fact]
    public void MissingVoiceFailsWithEnvironmentVariableHint()
    {
        var options = new ATCX.Speech.Doubao.DoubaoTtsOptions();
        var error = Assert.Throws<InvalidOperationException>(() =>
            ATCX.Speech.Doubao.DoubaoVoiceProfile.SelectVoice(
                ATCX.Speech.SpeechLanguage.InternationalEnglish, options));
        Assert.Contains("ATCX_SPEECH_DOUBAO_ENGLISH_VOICE_ID", error.Message);
    }
}
