using System.Runtime.CompilerServices;

namespace ATCX.Speech.Asr;

/// <summary>
/// Owns one continuous recognition session. It forwards the complete live audio stream to a real provider,
/// normalizes partial/final events, and supports explicit cancellation without fabricating text.
/// </summary>
public sealed class ContinuousSpeechSession(IAsrProvider provider) : IAsyncDisposable
{
    private readonly object _gate = new();
    private CancellationTokenSource? _active;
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
        CancellationTokenSource linked;
        string sessionId;
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_active is not null) throw new InvalidOperationException("A recognition session is already active.");
            sessionId = options?.SessionId is { Length: > 0 } supplied ? supplied : Guid.NewGuid().ToString("N");
            linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            _active = linked;
            _activeId = sessionId;
        }

        long sequence = 0;
        try
        {
            var providerOptions = (options ?? new AsrRequestOptions()) with { SessionId = sessionId };
            await foreach (var update in provider.RecognizeAsync(
                ValidateAudio(audio, linked.Token), providerOptions, linked.Token)
                .WithCancellation(linked.Token).ConfigureAwait(false))
            {
                var normalized = AsrResultNormalizer.Normalize(update, sessionId, sequence++, DateTimeOffset.UtcNow);
                if (normalized is not null) yield return normalized;
            }
        }
        finally
        {
            lock (_gate)
            {
                if (ReferenceEquals(_active, linked))
                {
                    _active = null;
                    _activeId = null;
                }
            }
            linked.Dispose();
        }
    }

    /// <summary>Requests cancellation of the current provider stream.</summary>
    public async Task StopAsync()
    {
        CancellationTokenSource? active;
        lock (_gate) active = _active;
        if (active is not null) await active.CancelAsync().ConfigureAwait(false);
    }

    public async ValueTask DisposeAsync()
    {
        CancellationTokenSource? active;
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
