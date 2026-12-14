namespace ATCX.Speech.VoicePro;

/// <summary>
/// Text remains available at all times. Voice is a cancellable supplement, never an
/// authority for issuing a clearance. Use one instance per flight and rotate the generation
/// on every PTT, seat change or explicit reconnect. No transport transition replays audio.
/// </summary>
public sealed partial class VoiceTransport : IDisposable
{
    private readonly object _gate = new();
    private readonly TimeSpan _timeout;
    private readonly TimeProvider _clock;
    private readonly int _capacity;
    private CancellationTokenSource? _session;
    private long _generation, _lastFinal = -1;
    private bool _disposed, _listening;
    private int _workers;

    public VoiceTransport(VoiceDiagnostics? diagnostics = null, TimeSpan? timeout = null,
        int capacity = 256, TimeProvider? clock = null)
    {
        if (capacity is < 1 or > 4096) throw new ArgumentOutOfRangeException(nameof(capacity));
        _capacity = capacity;
        _clock = clock ?? TimeProvider.System;
        _timeout = timeout ?? TimeSpan.FromSeconds(30);
        if (_timeout <= TimeSpan.Zero || _timeout > TimeSpan.FromMinutes(5))
            throw new ArgumentOutOfRangeException(nameof(timeout));
        Diagnostics = diagnostics ?? new VoiceDiagnostics();
    }

    public VoiceDiagnostics Diagnostics { get; }
    public long Generation { get { lock (_gate) return _generation; } }
    public bool VoiceEnabled { get { lock (_gate) return _session != null; } }
    public bool IsCurrent(long generation)
    {
        lock (_gate) return generation == _generation && _session != null;
    }

    public long Recover()
    {
        CancellationTokenSource? previous;
        long generation;
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            previous = _session;
            generation = checked(++_generation);
            _session = new();
            _lastFinal = -1;
            _listening = false;
            Diagnostics.Record(generation, VoiceStage.Session, TimeSpan.Zero);
        }
        if (previous != null) _ = AbortAsync(previous);
        return generation;
    }

    public bool Fallback(long generation, VoiceStage stage, VoiceFault fault) =>
        Fail(generation, stage, fault, TimeSpan.Zero);

    private bool Fail(long generation, VoiceStage stage, VoiceFault fault, TimeSpan elapsed)
    {
        CancellationTokenSource? previous;
        lock (_gate)
        {
            if (_session == null || _generation != generation) return false;
            Diagnostics.Record(generation, stage, elapsed, fault);
            previous = _session;
            _session = null;
        }
        _ = AbortAsync(previous);
        return true;
    }

    // Never run untrusted provider cancellation callbacks synchronously on the dispatcher.
    private static async Task AbortAsync(CancellationTokenSource source)
    {
        try { await source.CancelAsync().ConfigureAwait(false); }
        catch (AggregateException) { /* Failed callbacks must not undo text takeover. */ }
        finally { source.Dispose(); }
    }

    public bool AcceptFinal(long generation, long sequence, bool isFinal, bool ptt)
    {
        lock (_gate)
        {
            if (_session == null || generation != _generation || sequence <= _lastFinal) return false;
            _lastFinal = sequence;
            return isFinal && ptt;
        }
    }

    /// <summary>
    /// Wrap an individual operation that throws on failure. Value-returning providers must
    /// translate unavailable results to exceptions or explicitly call Fallback themselves.
    /// Caller cancellation (e.g. emergency preemption) is not a service outage.
    /// </summary>
    public Task<bool> RunAsync(long generation, VoiceStage stage, Func<CancellationToken, Task> operation,
        CancellationToken cancellationToken = default) =>
        ExecuteAsync(generation, stage, (token, _) => operation(token), cancellationToken);

    private async Task<bool> ExecuteAsync(long generation, VoiceStage stage,
        Func<CancellationToken, Action, Task> operation, CancellationToken cancel, bool recordSuccess = true)
    {
        CancellationToken session;
        lock (_gate)
        {
            if (_session == null || generation != _generation || cancel.IsCancellationRequested) return false;
            session = _session.Token;
        }

        // Bound detached, non-cooperative provider calls as well as the time spent waiting.
        if (Interlocked.Increment(ref _workers) > 8)
        {
            Interlocked.Decrement(ref _workers);
            Fallback(generation, stage, VoiceFault.Service);
            return false;
        }
        var start = _clock.GetTimestamp();
        using var deadline = new CancellationTokenSource(_timeout, _clock);
        using var wait = CancellationTokenSource.CreateLinkedTokenSource(session, cancel, deadline.Token);
        var abort = new CancellationTokenSource();
        void Heartbeat()
        {
            try { deadline.CancelAfter(_timeout); }
            catch (ObjectDisposedException) { /* Late provider after timeout. */ }
        }
        var token = abort.Token;
        var worker = Task.Run(async () =>
        {
            try
            {
                token.ThrowIfCancellationRequested();
                await operation(token, Heartbeat).ConfigureAwait(false);
            }
            finally { Interlocked.Decrement(ref _workers); }
        });
        try
        {
            await worker.WaitAsync(wait.Token).ConfigureAwait(false);
            wait.Token.ThrowIfCancellationRequested();
            lock (_gate)
            {
                if (_session == null || generation != _generation) return false;
                if (recordSuccess) Diagnostics.Record(generation, stage, _clock.GetElapsedTime(start));
                return true;
            }
        }
        catch (Exception error)
        {
            // Observe eventual faults even if a native call outlives its deadline.
            _ = worker.ContinueWith(t => { _ = t.Exception; }, CancellationToken.None,
                TaskContinuationOptions.OnlyOnFaulted, TaskScheduler.Default);
            if (!session.IsCancellationRequested && !cancel.IsCancellationRequested)
            {
                var fault = deadline.IsCancellationRequested ? VoiceFault.Timeout : VoiceDiagnostics.Classify(error);
                Fail(generation, stage, fault, _clock.GetElapsedTime(start));
            }
            return false;
        }
        finally
        {
            if (!worker.IsCompleted) _ = AbortAsync(abort);
            else abort.Dispose();
        }
    }

    public void Dispose()
    {
        CancellationTokenSource? previous;
        lock (_gate)
        {
            _disposed = true;
            previous = _session;
            _session = null;
        }
        if (previous != null) _ = AbortAsync(previous);
    }
}
