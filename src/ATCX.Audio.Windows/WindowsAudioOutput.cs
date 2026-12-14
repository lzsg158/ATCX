using NAudio.Wave;
using ATCX.Speech.Audio;
namespace ATCX.Audio.Windows;

public sealed class WindowsAudioOutput(RadioEffectSettings? radio = null) : IAudioOutput
{
    private readonly SemaphoreSlim gate = new(1, 1);
    private readonly object sync = new();
    private WaveOutEvent? active;
    public async Task PlayAsync(Stream audio, string contentType, CancellationToken cancellationToken = default)
    {
        await gate.WaitAsync(cancellationToken);
        try
        {
            using var buffer = new MemoryStream();
            await audio.CopyToAsync(buffer, cancellationToken);
            buffer.Position = 0;
            using WaveStream reader = contentType switch
            {
                "audio/mpeg" => new Mp3FileReader(buffer),
                "audio/wav" => new WaveFileReader(buffer),
                _ => throw new NotSupportedException("Unsupported audio format.")
            };
            cancellationToken.ThrowIfCancellationRequested();
            using var filtered = radio is { Enabled: true }
                ? WindowsRadioFilter.Apply(reader, radio, cancellationToken) : null;
            using var output = new WaveOutEvent();
            var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            output.PlaybackStopped += (_, e) => {
                if (e.Exception is not null) completion.TrySetException(e.Exception);
                else completion.TrySetResult();
            };
            output.Init(filtered ?? (IWaveProvider)reader);
            lock (sync) { active = output; output.Play(); }
            using var registration = cancellationToken.Register(() => {
                lock (sync) { if (active == output) output.Stop(); }
            });
            try { await completion.Task; cancellationToken.ThrowIfCancellationRequested(); }
            finally { lock (sync) { active = null; } }
        }
        finally { gate.Release(); }
    }
    public Task StopAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (sync) { active?.Stop(); }
        return Task.CompletedTask;
    }
}
