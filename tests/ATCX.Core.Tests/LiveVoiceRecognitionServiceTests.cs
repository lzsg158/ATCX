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
    public async Task StopClosesMicrophoneInputAndReturnsFinalTranscript()
    {
        var input = new BlockingAudioInput();
        var provider = new StopAwareAsrProvider();
        await using var session = new ContinuousSpeechSession(provider);
        var service = new LiveVoiceRecognitionService(input, session);

        await using var enumerator = service.RecognizeMicrophoneAsync().GetAsyncEnumerator();
        Assert.True(await enumerator.MoveNextAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(2)));
        Assert.Equal("partial transcript", enumerator.Current.Text);

        await service.StopAsync();
        Assert.True(await enumerator.MoveNextAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(2)));
        Assert.Equal("final transcript", enumerator.Current.Text);
        Assert.True(enumerator.Current.IsFinal);
        Assert.False(await enumerator.MoveNextAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(2)));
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

    private sealed class BlockingAudioInput : IAudioInput
    {
        public async IAsyncEnumerable<AudioChunk> CaptureAsync(
            AudioCaptureOptions? options = null,
            [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            yield return new AudioChunk(new byte[] { 1, 2 }, "audio/pcm", 16000, 1, DateTimeOffset.UtcNow);
            await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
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
}
