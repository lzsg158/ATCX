using System.Runtime.CompilerServices;

namespace ATCX.Speech.Asr;

/// <summary>
/// Owns one continuous recognition session. Stop ends microphone input gracefully so the provider
/// can flush its final utterance; external cancellation and disposal abort the whole operation.
/// </summary>
public sealed class ContinuousSpeechSession(IAsrProvider provider) : IAsyncDisposable
{
    private sealed record ActiveSession(AsyncCancellationScope Operation, AsyncCancellationScope AudioInput);

    private readonly object _gate = new();
    private ActiveSession? _active;
    private string? _activeId;
    private bool _disposed;

    public string? ActiveSessionId
    {
        get { lock (_gate) return _activeId; }
    }

    public async IAsyncEnumerable<SpeechRecognitionResult> RecognizeAsync(
        IAsyncEnumerable<AudioChunk> audio,
        AsrRequestOptions? options = null,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(audio);
        ArgumentNullException.ThrowIfNull(provider);
        ActiveSession active;
        string sessionId;
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_active is not null) throw new InvalidOperationException("A recognition session is already active.");
            sessionId = options?.SessionId is { Length: > 0 } supplied ? supplied : Guid.NewGuid().ToString("N");
            active = new ActiveSession(
                new AsyncCancellationScope(cancellationToken),
                new AsyncCancellationScope(cancellationToken));
            _active = active;
            _activeId = sessionId;
        }

        long sequence = 0;
        try
        {
            var providerOptions = (options ?? new AsrRequestOptions()) with { SessionId = sessionId };
            await foreach (var update in provider.RecognizeAsync(
                ValidateAudio(audio, active.AudioInput.Token), providerOptions, active.Operation.Token)
                .WithCancellation(active.Operation.Token).ConfigureAwait(false))
            {
                var normalized = AsrResultNormalizer.Normalize(update, sessionId, sequence++, DateTimeOffset.UtcNow);
                if (normalized is not null) yield return normalized;
            }
        }
        finally
        {
            lock (_gate)
            {
                if (ReferenceEquals(_active, active))
                {
                    _active = null;
                    _activeId = null;
                }
            }
            await active.AudioInput.DisposeAsync().ConfigureAwait(false);
            await active.Operation.DisposeAsync().ConfigureAwait(false);
        }
    }

    /// <summary>
    /// Stops microphone input without cancelling the ASR connection. A streaming provider can
    /// send its end-of-input event and return any final transcript before closing.
    /// </summary>
    public Task StopAsync()
    {
        ActiveSession? active;
        lock (_gate) active = _active;
        return active?.AudioInput.CancelAsync() ?? Task.CompletedTask;
    }

    public async ValueTask DisposeAsync()
    {
        ActiveSession? active;
        lock (_gate) { _disposed = true; active = _active; }
        if (active is not null)
        {
            await active.AudioInput.CancelAsync().ConfigureAwait(false);
            await active.Operation.CancelAsync().ConfigureAwait(false);
        }
    }

    private static async IAsyncEnumerable<AudioChunk> ValidateAudio(
        IAsyncEnumerable<AudioChunk> audio,
        [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        await foreach (var chunk in audio.WithCancellation(cancellationToken).ConfigureAwait(false))
        {
            cancellationToken.ThrowIfCancellationRequested();
            chunk.Validate();
            yield return chunk;
        }
    }
}
