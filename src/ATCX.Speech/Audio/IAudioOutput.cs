namespace ATCX.Speech.Audio;

public interface IAudioOutput
{
    Task PlayAsync(Stream audio, string contentType, CancellationToken cancellationToken = default);
    Task StopAsync(CancellationToken cancellationToken = default);
}
