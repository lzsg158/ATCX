using ATCX.Speech.Asr;
using Xunit;

namespace ATCX.Core.Tests;

public sealed class ContinuousSpeechSessionTests
{
    [Fact]
    public async Task StreamsProviderUpdatesAndAssignsMonotonicSequenceNumbers()
    {
        var provider = new FakeAsrProvider();
        var session = new ContinuousSpeechSession(provider);
        var results = new List<SpeechRecognitionResult>();
        await foreach (var result in session.RecognizeAsync(Frames(3), new AsrRequestOptions("en-US", "test-session")))
            results.Add(result);

        Assert.Equal(3, results.Count);
        Assert.Equal(new long[] { 0, 1, 2 }, results.Select(x => x.Sequence));
        Assert.All(results, x => Assert.Equal("test-session", x.SessionId));
        Assert.Equal(3, provider.FramesReceived);
        Assert.Null(session.ActiveSessionId);
    }

    [Fact]
    public async Task RejectsConcurrentSession()
    {
        var provider = new BlockingAsrProvider();
        var session = new ContinuousSpeechSession(provider);
        var enumerator = session.RecognizeAsync(Frames(1)).GetAsyncEnumerator();
        var pending = enumerator.MoveNextAsync().AsTask();
        await provider.Started.Task.WaitAsync(TimeSpan.FromSeconds(2));

        await Assert.ThrowsAsync<InvalidOperationException>(async () =>
        {
            await foreach (var _ in session.RecognizeAsync(Frames(1))) { }
        });
        await session.DisposeAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => pending);
        await enumerator.DisposeAsync();
    }

    [Fact]
    public async Task StopEndsAudioInputGracefullyAndPreservesFinalTranscript()
    {
        var provider = new StopAwareAsrProvider();
        var session = new ContinuousSpeechSession(provider);
        var enumerator = session.RecognizeAsync(FramesUntilCancelled()).GetAsyncEnumerator();
        Assert.True(await enumerator.MoveNextAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(2)));
        Assert.Equal("partial transcript", enumerator.Current.Text);

        await session.StopAsync();
        Assert.True(await enumerator.MoveNextAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(2)));
        Assert.Equal("final transcript", enumerator.Current.Text);
        Assert.True(enumerator.Current.IsFinal);
        Assert.False(await enumerator.MoveNextAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(2)));
        await enumerator.DisposeAsync();
    }

    [Fact]
    public async Task DisposeWaitsForInFlightCancellationCallbacksBeforeSessionCompletes()
    {
        var provider = new CancellationBarrierAsrProvider();
        var session = new ContinuousSpeechSession(provider);
        var enumerator = session.RecognizeAsync(Frames(1)).GetAsyncEnumerator();
        var pending = enumerator.MoveNextAsync().AsTask();
        await provider.Started.Task.WaitAsync(TimeSpan.FromSeconds(2));

        var dispose = session.DisposeAsync().AsTask();
        await provider.CancellationCallbackStarted.Task.WaitAsync(TimeSpan.FromSeconds(2));
        await WaitUntilAsync(() => session.ActiveSessionId is null);
        Assert.False(pending.IsCompleted);

        provider.ReleaseCancellationCallback.TrySetResult();
        await dispose.WaitAsync(TimeSpan.FromSeconds(2));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => pending);
        provider.ReleaseRegistration();
        await enumerator.DisposeAsync();
    }

    private static async Task WaitUntilAsync(Func<bool> predicate)
    {
        var timeout = DateTime.UtcNow + TimeSpan.FromSeconds(2);
        while (!predicate())
        {
            if (DateTime.UtcNow >= timeout) throw new TimeoutException("Expected lifecycle transition did not occur.");
            await Task.Delay(5);
        }
    }

    private static async IAsyncEnumerable<AudioChunk> Frames(int count)
    {
        for (var i = 0; i < count; i++)
        {
            yield return new AudioChunk(new byte[] { 1, 2, 3, 4 }, "audio/pcm", 16000, 1,
                DateTimeOffset.UnixEpoch.AddMilliseconds(i));
            await Task.Yield();
        }
    }

    private static async IAsyncEnumerable<AudioChunk> FramesUntilCancelled(
        [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        yield return new AudioChunk(new byte[] { 1, 2, 3, 4 }, "audio/pcm", 16000, 1, DateTimeOffset.UtcNow);
        await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
    }

    private sealed class FakeAsrProvider : IAsrProvider
    {
        public string Name => "test-provider";
        public int FramesReceived { get; private set; }
        public async IAsyncEnumerable<AsrProviderUpdate> RecognizeAsync(
            IAsyncEnumerable<AudioChunk> audio, AsrRequestOptions options,
            [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            await foreach (var _ in audio.WithCancellation(cancellationToken))
            {
                FramesReceived++;
                yield return new AsrProviderUpdate($"frame {FramesReceived}", "en-US", 0.95, true);
            }
        }
    }

    private sealed class BlockingAsrProvider : IAsrProvider
    {
        public string Name => "blocking-test-provider";
        public TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public async IAsyncEnumerable<AsrProviderUpdate> RecognizeAsync(
            IAsyncEnumerable<AudioChunk> audio, AsrRequestOptions options,
            [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            await foreach (var _ in audio.WithCancellation(cancellationToken))
            {
                Started.TrySetResult();
                await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
                yield break;
            }
        }
    }

    private sealed class StopAwareAsrProvider : IAsrProvider
    {
        public string Name => "stop-aware-test-provider";
        public async IAsyncEnumerable<AsrProviderUpdate> RecognizeAsync(
            IAsyncEnumerable<AudioChunk> audio, AsrRequestOptions options,
            [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            var enumerator = audio.GetAsyncEnumerator(cancellationToken);
            try
            {
                bool moved;
                try { moved = await enumerator.MoveNextAsync(); }
                catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested) { moved = false; }
                if (moved) yield return new AsrProviderUpdate("partial transcript", "en-US", 0.8, false);

                while (true)
                {
                    try { moved = await enumerator.MoveNextAsync(); }
                    catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested) { break; }
                    if (!moved) break;
                }
            }
            finally
            {
                await enumerator.DisposeAsync();
            }

            yield return new AsrProviderUpdate("final transcript", "en-US", 0.99, true);
        }
    }

    private sealed class CancellationBarrierAsrProvider : IAsrProvider
    {
        public string Name => "cancellation-barrier-test-provider";
        public TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource CancellationCallbackStarted { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource ReleaseCancellationCallback { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private CancellationTokenRegistration _registration;

        public async IAsyncEnumerable<AsrProviderUpdate> RecognizeAsync(
            IAsyncEnumerable<AudioChunk> audio, AsrRequestOptions options,
            [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            await foreach (var _ in audio.WithCancellation(cancellationToken))
            {
                _registration = cancellationToken.Register(() =>
                {
                    CancellationCallbackStarted.TrySetResult();
                    ReleaseCancellationCallback.Task.GetAwaiter().GetResult();
                });
                Started.TrySetResult();
                await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
                yield break;
            }
        }

        public void ReleaseRegistration() => _registration.Dispose();
    }
}
