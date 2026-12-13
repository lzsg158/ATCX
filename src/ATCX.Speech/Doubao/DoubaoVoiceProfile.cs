using ATCX.Core.Domain;

namespace ATCX.Speech.Doubao;

/// <summary>
/// Maps ATCX language selection to a console-enabled Doubao voice.
/// Do not assume a voice ID is available until enabled for the account.
/// </summary>
public static class DoubaoVoiceProfile
{
    public static string SelectVoice(Language language, DoubaoTtsOptions options)
    {
        var voice = language == Language.ChineseMandarin
            ? options.MandarinVoiceId
            : options.EnglishVoiceId;

        if (string.IsNullOrWhiteSpace(voice))
            throw new InvalidOperationException(
                $"No Doubao voice ID configured for {language}. Configure it in user secrets/environment.");

        return voice;
    }
}
