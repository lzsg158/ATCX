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
    public void EachSeatCanHaveItsOwnChineseAndEnglishVoice()
    {
        var assignments = new ATCX.Speech.Doubao.ControllerVoiceAssignments();
        assignments.SetSelection(new ATCX.Speech.Doubao.ControllerSeatVoiceSelection(
            ControllerPosition.Ground, "ground-zh", "ground-en"));
        assignments.SetSelection(new ATCX.Speech.Doubao.ControllerSeatVoiceSelection(
            ControllerPosition.Tower, "tower-zh", "tower-en"));

        Assert.Equal("ground-zh", assignments.GetVoice(
            ControllerPosition.Ground, ATCX.Speech.SpeechLanguage.ChineseMandarin));
        Assert.Equal("tower-en", assignments.GetVoice(
            ControllerPosition.Tower, ATCX.Speech.SpeechLanguage.InternationalEnglish));
    }

    [Fact]
    public void MissingSeatSelectionDoesNotFallBackToADefault()
    {
        var assignments = new ATCX.Speech.Doubao.ControllerVoiceAssignments();
        var error = Assert.Throws<InvalidOperationException>(() =>
            assignments.GetVoice(ControllerPosition.Tower, ATCX.Speech.SpeechLanguage.ChineseMandarin));
        Assert.Contains("No voice selected for Tower", error.Message);
    }

    [Fact]
    public void MissingLanguageVoiceForSeatMustBeSelectedExplicitly()
    {
        var assignments = new ATCX.Speech.Doubao.ControllerVoiceAssignments();
        assignments.SetSelection(new ATCX.Speech.Doubao.ControllerSeatVoiceSelection(
            ControllerPosition.Approach, "approach-zh", null));

        var error = Assert.Throws<InvalidOperationException>(() =>
            assignments.GetVoice(ControllerPosition.Approach, ATCX.Speech.SpeechLanguage.InternationalEnglish));
        Assert.Contains("No English voice selected for Approach", error.Message);
    }
}
