using ATCX.Speech.Asr;
using Xunit;

namespace ATCX.Core.Tests;

public sealed class ContinuousSpeechSessionTests
{
    [Fact]
    public async Task StreamsRealProviderUpdatesAndAssignsMonotonicSequenceNumbers()
    {
        var provider = new FakeAsrProvider();
        var session = new ContinuousSpeechSession(provider);
        var audio = Frames(3);
        var results = new List<SpeechRecognitionResult>();
        await foreach (var result in session.RecognizeAsync(audio, new AsrRequestOptions("en-US", "test-session")))
            results.Add(result);

        Assert.Equal(3, results.Count);
        Assert.Equal(new long[] { 0, 1, 2 }, results.Select(x => x.Sequence));
        Assert.All(results, x => Assert.Equal("test-session", x.SessionId));
        Assert.Equal(3, provider.FramesReceived);
        Assert.Null(session.ActiveSessionId);
    }

    [Fact]
    public async Task RejectsConcurrentSessionAndStopCancelsProvider()
    {
        var provider = new BlockingAsrProvider();
        var session = new ContinuousSpeechSession(provider);
        using var cts = new CancellationTokenSource();
        var enumerator = session.RecognizeAsync(Frames(1), cancellationToken: cts.Token).GetAsyncEnumerator();
        var pending = enumerator.MoveNextAsync().AsTask();
        await provider.Started.Task.WaitAsync(TimeSpan.FromSeconds(2));

        await Assert.ThrowsAsync<InvalidOperationException>(async () =>
        {
            await foreach (var _ in session.RecognizeAsync(Frames(1))) { }
        });
        await session.StopAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () => await pending);
        await enumerator.DisposeAsync();
        Assert.Null(session.ActiveSessionId);
    }

    private static async IAsyncEnumerable<AudioChunk> Frames(int count)
    {
        for (var i = 0; i < count; i++)
        {
            yield return new AudioChunk(new byte[] { 1, 2, 3 }, "audio/pcm", 16000, 1, DateTimeOffset.UnixEpoch.AddMilliseconds(i));
            await Task.Yield();
        }
    }

    private sealed class FakeAsrProvider : IAsrProvider
    {
        public string Name => "test-provider";
        public int FramesReceived { get; private set; }
        public async IAsyncEnumerable<AsrProviderUpdate> RecognizeAsync(
            IAsyncEnumerable<AudioChunk> audio, AsrRequestOptions options,
            [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            await foreach (var frame in audio.WithCancellation(cancellationToken))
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
}
