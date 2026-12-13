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
