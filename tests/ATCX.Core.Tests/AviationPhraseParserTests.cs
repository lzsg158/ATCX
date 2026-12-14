using ATCX.Core.Control;
using ATCX.Core.Domain;
using ATCX.Core.Radio;
using ATCX.Speech.Asr;
using ATCX.Speech.VoicePro;
using Xunit;

namespace ATCX.Core.Tests;

public sealed class AviationPhraseParserTests
{
    private static SpeechRecognitionResult Final(string text, double? confidence = .95, bool final = true) =>
        AsrResultNormalizer.Normalize(new(text, null, confidence, final), "radio-1", 21, DateTimeOffset.UnixEpoch)!;

    private static AviationPhrase Parse(string text) =>
        Assert.IsType<AviationPhrase>(AviationPhraseParser.Parse(Final(text)));

    [Theory]
    [InlineData("Air China Wun Too Tree Fower, climb to five thousand feet.", ClearanceKind.Climb, 5000)]
    [InlineData("Climb to 5000 feet, air china one two three four", ClearanceKind.Climb, 5000)]
    [InlineData("国航 幺 两 三 四，上升到五千英尺。", ClearanceKind.Climb, 5000)]
    [InlineData("爬升至五洞洞洞英尺，国航1234", ClearanceKind.Climb, 5000)]
    [InlineData("国航一二三四 下降至一万两千五百英尺", ClearanceKind.Descend, 12500)]
    [InlineData("CCA1234 descend to twelve thousand five hundred feet", ClearanceKind.Descend, 12500)]
    [InlineData("CCA1234 maintain wun too fife zero zero feet", ClearanceKind.Maintain, 12500)]
    [InlineData("cca1234 maintain 12500ft", ClearanceKind.Maintain, 12500)]
    [InlineData("保持12500英尺 国航幺两三四", ClearanceKind.Maintain, 12500)]
    public void PreservesIntentCallsignAndFeet(string text, ClearanceKind kind, int feet)
    {
        var phrase = Parse(text);
        Assert.Equal("CCA1234", phrase.Callsign);
        Assert.Equal(new ClearanceInstruction(kind, AltitudeFeet: feet), phrase.Instruction);
        Assert.Null(phrase.FlightLevel);
    }

    [Theory]
    [InlineData("国航幺两三四 上升至高度层三三洞", 330)]
    [InlineData("CCA1234 climb to flight level tree tree zero", 330)]
    [InlineData("CCA1234 descend to FL090", 90)]
    public void NeverEquatesPressureLevelsAndFeet(string text, int fl)
    {
        var phrase = Parse(text);
        Assert.Equal(fl, phrase.FlightLevel);
        Assert.Null(phrase.Instruction);
    }

    [Theory]
    [InlineData("按航路R1","cleared via R1", ClearanceKind.Route,"R1")]
    [InlineData("航路 R1","route R1", ClearanceKind.Route,"R1")]
    [InlineData("推出 P1","pushback P1", ClearanceKind.Pushback,"P1")]
    [InlineData("同意推出P1","pushback approved P1", ClearanceKind.Pushback,"P1")]
    [InlineData("经A/B滑行","taxi via A/B", ClearanceKind.Taxi,"A/B")]
    [InlineData("滑行路线 A-B","taxi route A-B", ClearanceKind.Taxi,"A-B")]
    [InlineData("允许进近ILS17L","cleared approach ILS17L", ClearanceKind.Approach,"ILS17L")]
    [InlineData("进近 ILS17L","approach ILS17L", ClearanceKind.Approach,"ILS17L")]
    [InlineData("进近 APP19","approach APP19", ClearanceKind.Approach,"APP19")]
    [InlineData("原地等待","hold position", ClearanceKind.HoldPosition,null)]
    public void CoreReferencesAreOrdinalNotFuzzy(string zh, string en, ClearanceKind kind, string? route)
    {
        var exact = new ClearanceInstruction(kind, Route: route);
        Assert.Equal(exact, Parse($"国航幺两三四，{zh}").Instruction);
        Assert.Equal(exact, Parse($"{en}, CCA1234").Instruction);
    }

    [Theory]
    [InlineData("跑道幺拐左可以起飞","runway one seven left cleared for takeoff", ClearanceKind.Takeoff, "17L")]
    [InlineData("跑道 17L 起飞","takeoff runway 17L", ClearanceKind.Takeoff, "17L")]
    [InlineData("跑道洞幺右可以落地","runway zero one right cleared to land", ClearanceKind.Land, "01R")]
    [InlineData("跑道 19 着陆","land runway 19", ClearanceKind.Land, "19")]
    [InlineData("穿越跑道三六中","cross runway tree six centre", ClearanceKind.Cross, "36C")]
    public void RequiredDesignatorIsNeverInferred(string zh, string en, ClearanceKind kind, string runway)
    {
        var expected = new ClearanceInstruction(kind, Runway: runway);
        Assert.Equal(expected, Parse($"国航幺两三四，{zh}").Instruction);
        Assert.Equal(expected, Parse($"CCA1234 {en}").Instruction);
    }

    [Theory]
    [InlineData("联系塔台幺幺八点幺", "Tower", "118.100")]
    [InlineData("联系区调频率幺两三点四五", "ACC", "123.450")]
    [InlineData("contact approach one two three decimal fower fife", "Approach", "123.450")]
    [InlineData("contact clearance 118.025", "Clearance", "118.025")]
    [InlineData("contact ground 121.9", "Ground", "121.900")]
    [InlineData("contact departure 119.50", "Departure", "119.500")]
    public void ContactIsOnlyMetadata(string body, string station, string frequency)
    {
        var phrase = Parse($"CCA1234 {body}");
        Assert.Equal("Contact", phrase.Intent);
        Assert.Equal(station, phrase.Station);
        Assert.Equal(frequency, phrase.Frequency);
        Assert.Null(phrase.Instruction);
    }

    [Theory]
    [InlineData("go around", "GoAround", null, null)]
    [InlineData("复飞", "GoAround", null, null)]
    [InlineData("line up and wait runway 01R", "LineUp", "01R", null)]
    [InlineData("跑道洞幺右进入等待", "LineUp", "01R", null)]
    [InlineData("hold short of runway 01R", "HoldShort", "01R", null)]
    [InlineData("跑道洞幺右外等待", "HoldShort", "01R", null)]
    [InlineData("direct PIMOL", "Direct", null, "PIMOL")]
    [InlineData("direct papa india mike oscar lima", "Direct", null, "PIMOL")]
    [InlineData("直飞PIMOL", "Direct", null, "PIMOL")]
    public void NeverPromotesAnAdvisoryToAClearance(string body, string intent, string? runway, string? fix)
    {
        var phrase = Parse($"CCA1234 {body}");
        Assert.Equal(intent, phrase.Intent);
        Assert.Equal(runway, phrase.Runway);
        Assert.Equal(fix, phrase.Waypoint);
        Assert.Null(phrase.Instruction);
    }

    [Theory]
    [InlineData("maintain 5000 feet")]
    [InlineData("CCA1234 climb to")]
    [InlineData("CCA1234 maintain 5000")]
    [InlineData("CCA1234 maintain 50,00 feet")]
    [InlineData("CCA1234 maintain 100000000000000000000000 feet")]
    [InlineData("CCA1234 maintain 60001 feet")]
    [InlineData("CCA1234 maintain zero feet")]
    [InlineData("CCA1234 climb to flight level 33")]
    [InlineData("CCA1234 not cleared to land runway 17L")]
    [InlineData("CCA1234 land runway 17L or 17R")]
    [InlineData("CCA1234 climb to 5000 feet and descend to 3000 feet")]
    [InlineData("CCA1234 maintain 5000 feet CCA1235")]
    [InlineData("CCA1234 approach CCA1235")]
    [InlineData("CCA1234 contact tower 136.999")]
    [InlineData("CCA1234 maintain and maintain 5000 feet")]
    [InlineData("CCA1234 maintain 5000 feet?")]
    [InlineData("CCA1234 contact tower 118")]
    [InlineData("CCA1234 contact tower 118.10.1")]
    [InlineData("CCA1234 contact tower 137.0")]
    [InlineData("CCA1234 takeoff runway 37")]
    [InlineData("CCA1234 cross runway 00")]
    [InlineData("CCA1234 land runway 1R")]
    [InlineData("CCA1234 land runway 01LR")]
    [InlineData("CCA1234 cleared for takeoff")]
    [InlineData("CCA1234 taxi via")]
    [InlineData("CCA1234 pushback approved")]
    [InlineData("国航幺两三四 不要起飞")]
    [InlineData("国航幺两三四 保持五千米")]
    [InlineData("国航幺两三四 保持三千五英尺")]
    [InlineData("国航幺两三四 穿越跑道")]
    [InlineData("国航幺两三四 直飞PIMOL或者LULUN")]
    public void RejectsIncompleteAmbiguousUnsupportedOrNegatedText(string text) =>
        Assert.Null(AviationPhraseParser.Parse(Final(text)));

    [Fact]
    public void UsesTheSameAirlineDirectoryAsClearanceRecoveryAndSwitchesBetweenTurns()
    {
        var callsigns = new CallsignEngine();
        foreach (var airline in callsigns.GetDomesticDirectory())
        {
            var id = airline.IcaoOperatorDesignator + "1079";
            var spoken = callsigns.Pronounce(id);
            Assert.Equal(id, Parse($"{spoken.Chinese}，原地等待。").Callsign);
            Assert.Equal(id, Parse($"{spoken.English}, hold position.").Callsign);
        }
        Assert.Equal(Language.ChineseMandarin, Parse("国航1079，原地等待").Language);
        Assert.Equal(Language.InternationalEnglish, Parse("CCA1079 hold position").Language);
        Assert.Null(AviationPhraseParser.ParseText("CCA1079 hold position", Language.ChineseMandarin));
        Assert.NotNull(AviationPhraseParser.ParseText("CCA1079 hold position", Language.InternationalEnglish));
    }

    [Fact]
    public void ConfidenceMustComeFromAFinalRecognitionNeverFromExpectedValues()
    {
        const string text = "CCA1234 maintain 5000 feet";
        foreach (var value in new double?[] { null, -.1, 0, .8999, 1.1, double.NaN, double.PositiveInfinity })
        {
            Assert.Null(AviationPhraseParser.Parse(Final(text, value)));
            Assert.Null(AviationPhraseParser.Parse(Final(text) with { Confidence = value }));
        }
        Assert.Null(AviationPhraseParser.Parse(Final(text, 1, false)));
        Assert.Null(AviationPhraseParser.Parse(null));
        Assert.Null(AviationPhraseParser.Parse(Final(text) with { Text = new string(' ', 256) + text }));
        Assert.NotNull(AviationPhraseParser.Parse(Final(text, .90)));
    }
}
