using ATCX.Core.Domain;
using ATCX.Speech;

namespace ATCX.Speech.Doubao;

/// <summary>Maps ATCX language selection to a console-enabled Doubao voice.</summary>
public static class DoubaoVoiceProfile
{
    public static string SelectVoice(Language language, DoubaoTtsOptions options)
        => SelectVoice(language == Language.ChineseMandarin
            ? SpeechLanguage.ChineseMandarin
            : SpeechLanguage.InternationalEnglish, options);

    public static string SelectVoice(SpeechLanguage language, DoubaoTtsOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        var voice = language == SpeechLanguage.ChineseMandarin
            ? options.MandarinVoiceId
            : options.EnglishVoiceId;

        if (string.IsNullOrWhiteSpace(voice))
        {
            var variable = language == SpeechLanguage.ChineseMandarin
                ? DoubaoTtsOptions.MandarinVoiceEnvironmentVariable
                : DoubaoTtsOptions.EnglishVoiceEnvironmentVariable;
            throw new InvalidOperationException($"No Doubao voice ID configured. Set {variable}.");
        }

        return voice;
    }
}
