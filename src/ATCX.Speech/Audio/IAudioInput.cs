using ATCX.Speech.Asr;

namespace ATCX.Speech.Audio;

/// <summary>Platform-neutral live microphone/audio capture contract.</summary>
public interface IAudioInput
{
    IAsyncEnumerable<AudioChunk> CaptureAsync(
        AudioCaptureOptions? options = null,
        CancellationToken cancellationToken = default);
}
