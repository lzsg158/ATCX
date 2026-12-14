using System.Runtime.CompilerServices;

namespace ATCX.Speech.Asr;

/// <summary>
/// Owns one continuous recognition session. It forwards the complete live audio stream to a real provider,
/// normalizes partial/final events, and supports explicit cancellation without fabricating text.
/// </summary>
public sealed class ContinuousSpeechSession(IAsrProvider provider) : IAsyncDisposable
{
    private readonly object _gate = new();
    private AsyncCancellationScope? _active;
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
        AsyncCancellationScope scope;
        string sessionId;
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_active is not null) throw new InvalidOperationException("A recognition session is already active.");
            sessionId = options?.SessionId is { Length: > 0 } supplied ? supplied : Guid.NewGuid().ToString("N");
            scope = new AsyncCancellationScope(cancellationToken);
            _active = scope;
            _activeId = sessionId;
        }

        long sequence = 0;
        try
        {
            var providerOptions = (options ?? new AsrRequestOptions()) with { SessionId = sessionId };
            await foreach (var update in provider.RecognizeAsync(
                ValidateAudio(audio, scope.Token), providerOptions, scope.Token)
                .WithCancellation(scope.Token).ConfigureAwait(false))
            {
                var normalized = AsrResultNormalizer.Normalize(update, sessionId, sequence++, DateTimeOffset.UtcNow);
                if (normalized is not null) yield return normalized;
            }
        }
        finally
        {
            lock (_gate)
            {
                if (ReferenceEquals(_active, scope))
                {
                    _active = null;
                    _activeId = null;
                }
            }
            await scope.DisposeAsync().ConfigureAwait(false);
        }
    }

    public Task StopAsync()
    {
        AsyncCancellationScope? active;
        lock (_gate) active = _active;
        return active?.CancelAsync() ?? Task.CompletedTask;
    }

    public async ValueTask DisposeAsync()
    {
        AsyncCancellationScope? active;
        lock (_gate) { _disposed = true; active = _active; }
        if (active is not null) await active.CancelAsync().ConfigureAwait(false);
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
