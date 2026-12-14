namespace ATCX.Speech.Audio;

/// <summary>
/// Complete provider-to-device playback path with last-request-wins cancellation.
/// Reuses the existing ITtsProvider and IAudioOutput implementations.
/// </summary>
public sealed class SpeechPlaybackService(ITtsProvider provider, IAudioOutput output) : IAsyncDisposable
{
    private readonly object _gate = new();
    private CancellationTokenSource? _active;
    private bool _disposed;

    public async Task<bool> SpeakAsync(SpeechRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        CancellationTokenSource turn;
        CancellationTokenSource? previous;
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            previous = _active;
            turn = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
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
        catch (OperationCanceledException) when (turn.IsCancellationRequested)
        {
            return false;
        }
        finally
        {
            lock (_gate) if (ReferenceEquals(_active, turn)) _active = null;
            turn.Dispose();
        }
    }

    public async Task StopAsync(CancellationToken cancellationToken = default)
    {
        CancellationTokenSource? active;
        lock (_gate) active = _active;
        if (active is not null) await active.CancelAsync().ConfigureAwait(false);
        await output.StopAsync(cancellationToken).ConfigureAwait(false);
    }

    public async ValueTask DisposeAsync()
    {
        CancellationTokenSource? active;
        lock (_gate) { _disposed = true; active = _active; }
        if (active is not null) await active.CancelAsync().ConfigureAwait(false);
        await output.StopAsync().ConfigureAwait(false);
    }
}
