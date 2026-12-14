using ATCX.Speech.Asr;

namespace ATCX.Speech.Audio;

/// <summary>
/// Composes platform microphone capture with the provider-neutral continuous ASR session.
/// The returned events are transcripts produced by the configured ASR provider.
/// </summary>
public sealed class LiveVoiceRecognitionService(
    IAudioInput audioInput,
    ContinuousSpeechSession recognitionSession)
{
    public IAsyncEnumerable<SpeechRecognitionResult> RecognizeMicrophoneAsync(
        AudioCaptureOptions? captureOptions = null,
        AsrRequestOptions? recognitionOptions = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(audioInput);
        ArgumentNullException.ThrowIfNull(recognitionSession);
        var audio = audioInput.CaptureAsync(captureOptions, cancellationToken);
        return recognitionSession.RecognizeAsync(audio, recognitionOptions, cancellationToken);
    }

    public Task StopAsync() => recognitionSession.StopAsync();
}
