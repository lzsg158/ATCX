using ATCX.Core.Radio;
using Xunit;

namespace ATCX.Core.Tests;

public class CallsignEngineTests
{
    private readonly CallsignEngine engine = new();

    [Theory]
    [InlineData("CCA981", "国航九八幺", "Air China Niner Ait Wun")]
    [InlineData("CES5123", "东航五幺两三", "China Eastern Fife Wun Too Tree")]
    [InlineData("CSN3285", "南航三两八五", "China Southern Tree Too Ait Fife")]
    public void RecognizedAirlineCallsUseRadiotelephonyNameAndDigitByDigitSuffix(
        string callsign, string chinese, string english)
    {
        var result = engine.Pronounce(callsign);
        Assert.True(result.AirlineRecognized);
        Assert.Equal(chinese, result.Chinese);
        Assert.Equal(english, result.English);
    }

    [Fact]
    public void UnknownCallsignUsesPhoneticAlphabetInsteadOfGuessingAirline()
    {
        var result = engine.Pronounce("XYZ123");
        Assert.False(result.AirlineRecognized);
        Assert.Null(result.AirlineDesignator);
        Assert.Equal("X-ray Yankee Zulu Wun Too Tree", result.English);
    }

    [Fact]
    public void AircraftRegistrationIsSpelledRatherThanTreatedAsAirlineFlightNumber()
    {
        var result = engine.Pronounce("N123AB");
        Assert.False(result.AirlineRecognized);
        Assert.Equal("November Wun Too Tree Alfa Bravo", result.English);
    }

    [Fact]
    public void LanguageSelectionReturnsConfiguredSpeechText()
    {
        Assert.Equal("国航九八幺", engine.GetSpeechText("CCA981", CallsignLanguage.ChineseMandarin));
        Assert.Equal("Air China Niner Ait Wun", engine.GetSpeechText("CCA981", CallsignLanguage.InternationalEnglish));
    }

    [Theory]
    [InlineData("")]
    [InlineData("CCA-981-INVALID")]
    [InlineData("CCA 98/1")]
    public void InvalidCallsignIsRejected(string callsign)
    {
        Assert.Throws<ArgumentException>(() => engine.Pronounce(callsign));
    }

    [Fact]
    public void AirlineDirectoryCanBeExtendedWithoutChangingCore()
    {
        var custom = new CallsignEngine(new[]
        {
            new AirlineCallsignEntry("ABC", "测试航空", "TEST AIR")
        });
        var result = custom.Pronounce("ABC007");
        Assert.Equal("测试航空洞洞拐", result.Chinese);
        Assert.Equal("TEST AIR Zero Zero Seven", result.English);
    }
}
