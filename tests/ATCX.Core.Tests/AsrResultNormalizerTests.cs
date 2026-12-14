using ATCX.Speech;
using ATCX.Speech.Asr;
using Xunit;

namespace ATCX.Core.Tests;

public sealed class AsrResultNormalizerTests
{
    [Theory]
    [InlineData("zh", "zh-CN", SpeechLanguage.ChineseMandarin)]
    [InlineData("zh_CN", "zh-CN", SpeechLanguage.ChineseMandarin)]
    [InlineData("cmn", "zh-CN", SpeechLanguage.ChineseMandarin)]
    [InlineData("en", "en-US", SpeechLanguage.InternationalEnglish)]
    [InlineData("en-US", "en-US", SpeechLanguage.InternationalEnglish)]
    [InlineData("en-GB", "en-GB", SpeechLanguage.InternationalEnglish)]
    public void NormalizesSupportedLanguageTags(string input, string expectedTag, SpeechLanguage expectedLanguage)
    {
        var result = AsrResultNormalizer.Normalize(
            new AsrProviderUpdate("  CCA1234, climb to 6000 feet.  ", input, 0.91, true),
            "session-1", 4, DateTimeOffset.UnixEpoch);
        Assert.NotNull(result);
        Assert.Equal(expectedTag, result.LanguageTag);
        Assert.Equal(expectedLanguage, result.Language);
        Assert.Equal("CCA1234, climb to 6000 feet.", result.Text);
        Assert.Equal(0.91, result.Confidence);
        Assert.True(result.IsFinal);
        Assert.Equal(4, result.Sequence);
    }

    [Theory]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    [InlineData(-0.1)]
    [InlineData(1.1)]
    public void InvalidConfidenceIsNotTrusted(double confidence)
    {
        var result = AsrResultNormalizer.Normalize(
            new AsrProviderUpdate("turn left", "en-US", confidence, false),
            "s", 0, DateTimeOffset.UnixEpoch);
        Assert.NotNull(result);
        Assert.Null(result.Confidence);
    }

    [Fact]
    public void EmptyTranscriptIsDiscardedAndUnknownLanguageIsNotGuessed()
    {
        Assert.Null(AsrResultNormalizer.Normalize(
            new AsrProviderUpdate("  ", "en-US", 0.9, true), "s", 0, DateTimeOffset.UnixEpoch));
        var unknown = AsrResultNormalizer.Normalize(
            new AsrProviderUpdate("hello", "fr-FR", 0.9, true), "s", 0, DateTimeOffset.UnixEpoch);
        Assert.Null(unknown!.Language);
        Assert.Equal("fr-FR", unknown.LanguageTag);
    }
}
