using ATCX.Core.Domain;
using ATCX.Speech;

namespace ATCX.Speech.Doubao;

public enum VoiceGender { Default, Female, Male }

/// <summary>Maps language and optional voice gender to an enabled Doubao voice.</summary>
public static class DoubaoVoiceProfile
{
    public static string SelectVoice(Language language, DoubaoTtsOptions options)
        => SelectVoice(language == Language.ChineseMandarin
            ? SpeechLanguage.ChineseMandarin
            : SpeechLanguage.InternationalEnglish, VoiceGender.Default, options);

    public static string SelectVoice(SpeechLanguage language, DoubaoTtsOptions options)
        => SelectVoice(language, VoiceGender.Default, options);

    public static string SelectVoice(SpeechLanguage language, VoiceGender gender, DoubaoTtsOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        var voice = language == SpeechLanguage.ChineseMandarin
            ? gender == VoiceGender.Male ? options.MandarinMaleVoiceId : options.MandarinVoiceId
            : options.EnglishVoiceId;

        if (string.IsNullOrWhiteSpace(voice))
        {
            var variable = language == SpeechLanguage.ChineseMandarin
                ? gender == VoiceGender.Male
                    ? DoubaoTtsOptions.MandarinMaleVoiceEnvironmentVariable
                    : DoubaoTtsOptions.MandarinVoiceEnvironmentVariable
                : DoubaoTtsOptions.EnglishVoiceEnvironmentVariable;
            throw new InvalidOperationException($"No Doubao voice ID configured. Set {variable}.");
        }

        return voice;
    }
}
