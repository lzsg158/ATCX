using ATCX.Speech.Audio;

namespace ATCX.Speech.VoicePro;

public enum RadioStatus { Played, Interrupted, Stale, Duplicate, RateLimited, Cancelled, Unavailable, Unassigned, Overflow }

/// <summary>
/// One output channel, separate FIFO lanes for emergency and ordinary traffic.
/// Results describe audio only. Text delivery and pending clearances belong to the caller.
/// Interrupted or failed audio is never automatically replayed.
/// </summary>
public sealed class RadioScheduler : IDisposable
{
    private sealed class Turn(long generation, string id, string? signal, Func<CancellationToken, Task<VoiceResult>> play)
    {
        internal readonly long Generation = generation;
        internal readonly string Id = id;
        internal readonly string? Signal = signal;
        internal readonly Func<CancellationToken, Task<VoiceResult>> Play = play;
        internal readonly TaskCompletionSource<RadioStatus> Result = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal readonly CancellationTokenSource Stop = new();
    }

    private readonly object gate = new();
    private readonly List<Turn> pending = new();
    private readonly Queue<string> recentIds = new();
    private readonly Queue<(long Timestamp, string Signal)> bursts = new();
    private readonly TimeProvider clock;
    private readonly TimeSpan deadline;
    private long generation;
    private Turn? active;
    private bool disposed;
    private bool suspended;

    public RadioScheduler(TimeProvider? timeProvider = null, TimeSpan? timeout = null)
    {
        clock = timeProvider ?? TimeProvider.System;
        deadline = timeout ?? TimeSpan.FromSeconds(30);
        if (deadline <= TimeSpan.Zero || deadline > TimeSpan.FromMinutes(5))
            throw new ArgumentOutOfRangeException(nameof(timeout));
    }

    // Remain busy until the player really returns, including after cancellation.
    public bool IsBusy { get { lock (gate) return active != null || pending.Count != 0; } }

    public bool Bind(long nextGeneration)
    {
        lock (gate)
        {
            if (disposed || nextGeneration <= 0 || nextGeneration < generation) return false;
            if (nextGeneration == generation) return !suspended;
            suspended = false;
            generation = nextGeneration;
            Flush(RadioStatus.Stale);
            recentIds.Clear();
            // Radio-wide burst protection survives reconnection/handover.
            return true;
        }
    }

    /// <summary>Silence the bound generation without mutating the transport's typed ticket.</summary>
    public void Suspend()
    {
        lock (gate)
        {
            suspended = true;
            Flush(RadioStatus.Stale);
        }
    }

    public async Task<RadioStatus> EnqueueAsync(long generation, string messageId,
        Func<CancellationToken, Task<VoiceResult>> play, string? emergencyKey = null,
        CancellationToken token = default)
    {
        ArgumentNullException.ThrowIfNull(play);
        ArgumentException.ThrowIfNullOrWhiteSpace(messageId);
        if (emergencyKey != null) ArgumentException.ThrowIfNullOrWhiteSpace(emergencyKey);
        if (messageId.Length > 128 || emergencyKey?.Length > 128)
            throw new ArgumentException("Use stable compact IDs, not transcripts.");
        Turn next;
        lock (gate)
        {
            if (disposed || token.IsCancellationRequested) return RadioStatus.Cancelled;
            if (suspended || generation <= 0 || generation != this.generation) return RadioStatus.Stale;
            if (recentIds.Contains(messageId) || pending.Any(t => t.Id == messageId)
                || active?.Generation == generation && active.Id == messageId)
                return RadioStatus.Duplicate;

            if (emergencyKey != null)
            {
                var now = clock.GetTimestamp();
                while (bursts.TryPeek(out var first) && clock.GetElapsedTime(first.Timestamp, now) >= TimeSpan.FromSeconds(10))
                    bursts.Dequeue();
                if (bursts.Any(b => b.Signal == emergencyKey) || active?.Signal == emergencyKey
                    || pending.Any(t => t.Signal == emergencyKey)) return RadioStatus.Duplicate;
                if (bursts.Count >= 3 || pending.Count(t => t.Signal != null) >= 3) return RadioStatus.RateLimited;
                bursts.Enqueue((now, emergencyKey));
            }
            else if (pending.Count(t => t.Signal == null) >= 32) return RadioStatus.Overflow;

            next = new(generation, messageId, emergencyKey, play);
            recentIds.Enqueue(messageId);
            if (recentIds.Count > 128) recentIds.Dequeue();
            var insert = emergencyKey == null ? -1 : pending.FindIndex(t => t.Signal == null);
            if (insert < 0) pending.Add(next); else pending.Insert(insert, next);
            if (emergencyKey != null && active is { Signal: null })
                StopTurn(active, RadioStatus.Interrupted);
            if (active == null) StartNext();
        }

        // Even a broken device that ignores cancellation cannot block the caller or
        // allow two outputs to overlap. Each queued turn has its own end-to-end limit.
        using var limit = new CancellationTokenSource(deadline, clock);
        using var onTimeout = limit.Token.Register(() => Cancel(next, RadioStatus.Unavailable));
        using var onCaller = token.Register(() => Cancel(next, RadioStatus.Cancelled));
        return await next.Result.Task.ConfigureAwait(false);
    }

    private void Cancel(Turn turn, RadioStatus result)
    {
        lock (gate)
        {
            if (turn == active) StopTurn(turn, result);
            else if (pending.Remove(turn)) StopTurn(turn, result);
        }
    }

    private void StopTurn(Turn turn, RadioStatus result)
    {
        if (!turn.Result.TrySetResult(result)) return;
        if (turn == active) _ = CancelPlayerAsync(turn.Stop);
        else turn.Stop.Dispose();
    }

    private static async Task CancelPlayerAsync(CancellationTokenSource source)
    {
        try { await source.CancelAsync().ConfigureAwait(false); }
        catch (AggregateException) { /* Device cancellation callbacks cannot mute other seats. */ }
    }

    private void Flush(RadioStatus reason)
    {
        foreach (var turn in pending) StopTurn(turn, reason);
        pending.Clear();
        if (active != null) StopTurn(active, reason);
    }

    private void StartNext()
    {
        if (pending.Count == 0) return;
        var turn = pending[0];
        pending.RemoveAt(0);
        active = turn;
        _ = Task.Run(async () =>
        {
            RadioStatus result;
            try
            {
                turn.Stop.Token.ThrowIfCancellationRequested();
                result = await turn.Play(turn.Stop.Token).ConfigureAwait(false) switch
                {
                    VoiceResult.Played => RadioStatus.Played,
                    VoiceResult.Unassigned => RadioStatus.Unassigned,
                    VoiceResult.Cancelled => RadioStatus.Cancelled,
                    _ => RadioStatus.Unavailable
                };
            }
            catch (Exception) { result = RadioStatus.Unavailable; }
            lock (gate)
            {
                turn.Result.TrySetResult(result);
                active = null;
                turn.Stop.Dispose();
                StartNext();
            }
        });
    }

    public void Dispose()
    {
        lock (gate)
        {
            disposed = true;
            Flush(RadioStatus.Cancelled);
        }
    }
}
