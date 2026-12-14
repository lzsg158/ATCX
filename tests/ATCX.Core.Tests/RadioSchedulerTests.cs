using System.Collections.Concurrent;
using ATCX.Speech.Audio;
using ATCX.Speech.VoicePro;
using Xunit;

namespace ATCX.Core.Tests;

public class RadioSchedulerTests
{
    private static readonly TimeSpan Budget = TimeSpan.FromSeconds(5);
    private static TaskCompletionSource Signal() => new(TaskCreationOptions.RunContinuationsAsynchronously);
    private static Task<VoiceResult> Done(CancellationToken ct) => Task.FromResult(VoiceResult.Played);

    [Fact]
    public async Task EmergencyCancelsOnlyActiveOrdinaryAndJumpsQueuedTurnsWithoutReplay()
    {
        using var radio = new RadioScheduler();
        radio.Bind(1);
        var order = new ConcurrentQueue<string>();
        var entered = Signal();
        var cancelled = Signal();
        var released = Signal();
        var ordinary = radio.EnqueueAsync(1, "pending-readback", async ct =>
        {
            order.Enqueue("started");
            using var registration = ct.Register(() => cancelled.TrySetResult());
            entered.TrySetResult();
            await released.Task;
            return VoiceResult.Played; // late completion must not overwrite Interrupted
        });
        await entered.Task.WaitAsync(Budget);
        Assert.True(radio.IsBusy);
        var next = radio.EnqueueAsync(1, "next", ct => { order.Enqueue("next"); return Done(ct); });
        var urgent = radio.EnqueueAsync(1, "urgent", ct => { order.Enqueue("urgent"); return Done(ct); }, "engine");
        await cancelled.Task.WaitAsync(Budget);
        Assert.Equal(RadioStatus.Interrupted, await ordinary.WaitAsync(Budget));
        Assert.False(urgent.IsCompleted); // don't compete with output hardware still draining
        released.TrySetResult();
        Assert.Equal(RadioStatus.Played, await urgent.WaitAsync(Budget));
        Assert.Equal(RadioStatus.Played, await next.WaitAsync(Budget));
        Assert.Equal(new[] { "started", "urgent", "next" }, order);
        Assert.Equal(RadioStatus.Duplicate, await radio.EnqueueAsync(1, "pending-readback", Done));
    }

    [Fact]
    public async Task EmergencyBurstsAreDeduplicatedAndRateLimitedButRecoverByMonotonicTime()
    {
        var clock = new ManualClock();
        using var radio = new RadioScheduler(clock);
        radio.Bind(1);
        Assert.Equal(RadioStatus.Played, await radio.EnqueueAsync(1, "1", Done, "go-around"));
        Assert.Equal(RadioStatus.Duplicate, await radio.EnqueueAsync(1, "2", Done, "go-around"));
        Assert.Equal(RadioStatus.Duplicate, await radio.EnqueueAsync(1, "1", Done, "other-key"));
        Assert.Equal(RadioStatus.Played, await radio.EnqueueAsync(1, "3", Done, "two"));
        Assert.Equal(RadioStatus.Played, await radio.EnqueueAsync(1, "4", Done, "three"));
        radio.Bind(2);
        Assert.Equal(RadioStatus.RateLimited, await radio.EnqueueAsync(2, "5", Done, "four"));
        Assert.Equal(RadioStatus.Played, await radio.EnqueueAsync(2, "6", Done));
        clock.Advance(TimeSpan.FromSeconds(10));
        Assert.Equal(RadioStatus.Played, await radio.EnqueueAsync(2, "7", Done, "go-around"));
    }

    [Fact]
    public async Task QueuedCancellationAndBackpressureCannotEvictEmergencyOrOtherOrdinaryTurns()
    {
        using var radio = new RadioScheduler();
        radio.Bind(1);
        var started = Signal();
        var release = Signal();
        using var cancel = new CancellationTokenSource();
        var first = radio.EnqueueAsync(1, "0", async ct =>
        {
            started.TrySetResult();
            await release.Task;
            return ct.IsCancellationRequested ? VoiceResult.Cancelled : VoiceResult.Played;
        }, "urgent");
        await started.Task.WaitAsync(Budget);
        int count = 0;
        var group = Enumerable.Range(1, 32).Select(i => radio.EnqueueAsync(1, $"ordinary{i}",
            ct => { Interlocked.Increment(ref count); return Done(ct); },
            token: i == 1 ? cancel.Token : default)).ToArray();
        Assert.Equal(RadioStatus.Overflow, await radio.EnqueueAsync(1, "full", Done));
        var second = radio.EnqueueAsync(1, "second", Done, "two");
        cancel.Cancel();
        Assert.Equal(RadioStatus.Cancelled, await group[0].WaitAsync(Budget));
        var fill = radio.EnqueueAsync(1, "replacement", Done);
        release.TrySetResult();
        Assert.Equal(RadioStatus.Played, await first.WaitAsync(Budget));
        Assert.Equal(RadioStatus.Played, await second.WaitAsync(Budget));
        Assert.All(await Task.WhenAll(group.Skip(1)).WaitAsync(Budget), r => Assert.Equal(RadioStatus.Played, r));
        Assert.Equal(RadioStatus.Played, await fill.WaitAsync(Budget));
        Assert.Equal(31, count);
    }

    [Fact]
    public async Task StuckOutputReturnsTextEligibleResultWithoutConcurrentSpeakerAccess()
    {
        using var radio = new RadioScheduler(timeout: TimeSpan.FromMilliseconds(500));
        radio.Bind(1);
        var entered = Signal();
        var release = Signal();
        var first = radio.EnqueueAsync(1, "1", async ct =>
        {
            entered.TrySetResult();
            await release.Task;
            return VoiceResult.Played;
        });
        await entered.Task.WaitAsync(Budget);
        var waiting = radio.EnqueueAsync(1, "2", Done);
        try
        {
            Assert.Equal(RadioStatus.Unavailable, await first.WaitAsync(Budget));
            Assert.Equal(RadioStatus.Unavailable, await waiting.WaitAsync(Budget));
            Assert.True(radio.IsBusy);
        }
        finally { release.TrySetResult(); }
        Assert.Equal(RadioStatus.Played, await radio.EnqueueAsync(1, "3", Done).WaitAsync(Budget));
    }

    [Fact]
    public async Task OnePlayerFailureOrCancellationDoesNotPoisonTheNext()
    {
        using var radio = new RadioScheduler();
        radio.Bind(1);
        Assert.Equal(RadioStatus.Unavailable,
            await radio.EnqueueAsync(1, "1", _ => throw new IOException()));
        Assert.Equal(RadioStatus.Cancelled,
            await radio.EnqueueAsync(1, "2", Done, token: new CancellationToken(true)));
        Assert.Equal(RadioStatus.Played, await radio.EnqueueAsync(1, "3", Done));
        radio.Dispose();
        Assert.Equal(RadioStatus.Cancelled, await radio.EnqueueAsync(1, "4", Done));
        Assert.False(radio.Bind(2));
    }

    [Fact]
    public async Task ConcurrentAdmissionsForTheSameSignalInvokeOnePlayer()
    {
        using var radio = new RadioScheduler();
        radio.Bind(1);
        int count = 0;
        var results = await Task.WhenAll(Enumerable.Range(1, 64).Select(i => Task.Run(() =>
            radio.EnqueueAsync(1, i.ToString(), ct =>
            {
                Interlocked.Increment(ref count);
                return Done(ct);
            }, "same-event")))).WaitAsync(Budget);
        Assert.Equal(1, count);
        Assert.Single(results, r => r == RadioStatus.Played);
        Assert.Equal(63, results.Count(r => r == RadioStatus.Duplicate));
    }

    private sealed class ManualClock : TimeProvider
    {
        private long now;
        public override long TimestampFrequency => TimeSpan.TicksPerSecond;
        public override long GetTimestamp() => now;
        internal void Advance(TimeSpan delta) => now += delta.Ticks;
    }
}
