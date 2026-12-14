namespace ATCX.Speech.Audio;

/// <summary>
/// Complete provider-to-device playback path with last-request-wins cancellation.
/// Reuses the existing ITtsProvider and IAudioOutput implementations.
/// </summary>
public sealed class SpeechPlaybackService(ITtsProvider provider, IAudioOutput output) : IAsyncDisposable
{
    private readonly object _gate = new();
    private AsyncCancellationScope? _active;
    private bool _disposed;

    public async Task<bool> SpeakAsync(SpeechRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        AsyncCancellationScope turn;
        AsyncCancellationScope? previous;
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            previous = _active;
            turn = new AsyncCancellationScope(cancellationToken);
            _active = turn;
        }

        if (previous is not null) await previous.CancelAsync().ConfigureAwait(false);
        try
        {
            turn.Token.ThrowIfCancellationRequested();
            if (string.IsNullOrWhiteSpace(request.Text) || string.IsNullOrWhiteSpace(request.VoiceId))
                return false;

            var audio = await provider.SynthesizeAsync(request, turn.Token).ConfigureAwait(false);
            using var stream = audio.Content;
            turn.Token.ThrowIfCancellationRequested();
            await output.PlayAsync(stream, audio.ContentType, turn.Token).ConfigureAwait(false);
            return true;
        }
        catch (OperationCanceledException) when (turn.Token.IsCancellationRequested)
        {
            return false;
        }
        finally
        {
            lock (_gate) if (ReferenceEquals(_active, turn)) _active = null;
            await turn.DisposeAsync().ConfigureAwait(false);
        }
    }

    public async Task StopAsync(CancellationToken cancellationToken = default)
    {
        AsyncCancellationScope? active;
        lock (_gate) active = _active;
        if (active is not null) await active.CancelAsync().ConfigureAwait(false);
        await output.StopAsync(cancellationToken).ConfigureAwait(false);
    }

    public async ValueTask DisposeAsync()
    {
        AsyncCancellationScope? active;
        lock (_gate) { _disposed = true; active = _active; }
        if (active is not null) await active.CancelAsync().ConfigureAwait(false);
        await output.StopAsync().ConfigureAwait(false);
    }
}
