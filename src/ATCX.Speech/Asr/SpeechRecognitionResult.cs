namespace ATCX.Speech.Asr;

/// <summary>Provider-independent, validated recognition event for ATCX consumers.</summary>
public sealed record SpeechRecognitionResult(
    string SessionId,
    long Sequence,
    string Text,
    SpeechLanguage? Language,
    string? LanguageTag,
    double? Confidence,
    bool IsFinal,
    DateTimeOffset Timestamp);

public static class AsrResultNormalizer
{
    public static SpeechRecognitionResult? Normalize(
        AsrProviderUpdate update, string sessionId, long sequence, DateTimeOffset receivedAt)
    {
        ArgumentNullException.ThrowIfNull(update);
        if (string.IsNullOrWhiteSpace(sessionId)) throw new ArgumentException("Session ID is required.", nameof(sessionId));
        if (sequence < 0) throw new ArgumentOutOfRangeException(nameof(sequence));

        var text = update.Text?.Trim();
        if (string.IsNullOrEmpty(text)) return null;

        var tag = NormalizeTag(update.LanguageTag);
        var language = tag is null ? null : tag.StartsWith("zh-", StringComparison.OrdinalIgnoreCase)
            ? SpeechLanguage.ChineseMandarin
            : tag.StartsWith("en-", StringComparison.OrdinalIgnoreCase)
                ? SpeechLanguage.InternationalEnglish : null;

        var confidence = update.Confidence is double value && double.IsFinite(value) && value is >= 0 and <= 1
            ? value : null;

        return new SpeechRecognitionResult(
            sessionId, sequence, text, language, tag, confidence, update.IsFinal,
            update.ProviderTimestamp ?? receivedAt);
    }

    private static string? NormalizeTag(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        var tag = value.Trim().Replace('_', '-');
        if (tag.Equals("zh", StringComparison.OrdinalIgnoreCase) ||
            tag.Equals("zh-cn", StringComparison.OrdinalIgnoreCase) ||
            tag.Equals("zh-hans", StringComparison.OrdinalIgnoreCase) ||
            tag.Equals("cmn", StringComparison.OrdinalIgnoreCase) ||
            tag.Equals("cmn-cn", StringComparison.OrdinalIgnoreCase))
            return "zh-CN";
        if (tag.Equals("en", StringComparison.OrdinalIgnoreCase) ||
            tag.Equals("en-us", StringComparison.OrdinalIgnoreCase) ||
            tag.Equals("en-gb", StringComparison.OrdinalIgnoreCase) ||
            tag.Equals("en-001", StringComparison.OrdinalIgnoreCase))
            return tag.Equals("en-gb", StringComparison.OrdinalIgnoreCase) ? "en-GB" : "en-US";
        return tag;
    }
}
