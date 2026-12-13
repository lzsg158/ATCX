namespace ATCX.Speech;

public enum SpeechLanguage { ChineseMandarin, InternationalEnglish }

public sealed record SpeechRequest(
    string Text,
    SpeechLanguage Language,
    string VoiceId,
    double Speed = 1.0);

public sealed record SpeechAudio(
    Stream Content,
    string ContentType,
    string Provider,
    string RequestId);

/// <summary>
/// Provider-neutral TTS contract. Implementations must keep credentials server-side
/// and must not log API keys or raw authorization headers.
/// </summary>
public interface ITtsProvider
{
    string Name { get; }
    Task<SpeechAudio> SynthesizeAsync(
        SpeechRequest request,
        CancellationToken cancellationToken = default);
}
