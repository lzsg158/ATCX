using ATCX.Speech.Asr;
using ATCX.Speech.Audio;
using Xunit;

namespace ATCX.Core.Tests;

public sealed class LiveVoiceRecognitionServiceTests
{
    [Fact]
    public async Task ConnectsAudioInputToProviderAndReturnsOnlyProviderTranscripts()
    {
        var input = new FakeAudioInput();
        var provider = new EchoAsrProvider();
        await using var session = new ContinuousSpeechSession(provider);
        var service = new LiveVoiceRecognitionService(input, session);

        var results = new List<SpeechRecognitionResult>();
        await foreach (var result in service.RecognizeMicrophoneAsync())
            results.Add(result);

        Assert.Equal(2, input.FramesProduced);
        Assert.Equal(2, provider.FramesConsumed);
        Assert.Equal(new[] { "provider transcript 1", "provider transcript 2" }, results.Select(x => x.Text));
        Assert.All(results, x => Assert.True(x.IsFinal));
    }

    [Fact]
    public async Task StopCancelsLiveRecognitionSession()
    {
        var input = new FakeAudioInput();
        var provider = new BlockingAsrProvider();
        await using var session = new ContinuousSpeechSession(provider);
        var service = new LiveVoiceRecognitionService(input, session);

        await using var enumerator = service.RecognizeMicrophoneAsync().GetAsyncEnumerator();
        var pending = enumerator.MoveNextAsync().AsTask();
        await provider.Started.Task.WaitAsync(TimeSpan.FromSeconds(2));
        await service.StopAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () => await pending);
    }

    private sealed class FakeAudioInput : IAudioInput
    {
        public int FramesProduced { get; private set; }

        public async IAsyncEnumerable<AudioChunk> CaptureAsync(
            AudioCaptureOptions? options = null,
            [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            for (var i = 0; i < 2; i++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                FramesProduced++;
                yield return new AudioChunk(new byte[] { 1, 2 }, "audio/pcm", 16000, 1,
                    DateTimeOffset.UnixEpoch.AddMilliseconds(i * 100));
                await Task.Yield();
            }
        }
    }

    private sealed class EchoAsrProvider : IAsrProvider
    {
        public string Name => "explicit-test-fake";
        public int FramesConsumed { get; private set; }

        public async IAsyncEnumerable<AsrProviderUpdate> RecognizeAsync(
            IAsyncEnumerable<AudioChunk> audio, AsrRequestOptions options,
            [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            await foreach (var _ in audio.WithCancellation(cancellationToken))
            {
                FramesConsumed++;
                yield return new AsrProviderUpdate($"provider transcript {FramesConsumed}", null, null, true);
            }
        }
    }

    private sealed class BlockingAsrProvider : IAsrProvider
    {
        public string Name => "explicit-blocking-test-fake";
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
