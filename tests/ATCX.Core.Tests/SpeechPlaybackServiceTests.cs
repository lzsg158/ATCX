using ATCX.Speech;
using ATCX.Speech.Audio;
using Xunit;

namespace ATCX.Core.Tests;

public sealed class SpeechPlaybackServiceTests
{
    [Fact]
    public async Task ReusesTtsProviderAndAudioOutputForFullPlayback()
    {
        var provider = new FakeTtsProvider();
        var output = new FakeAudioOutput();
        await using var service = new SpeechPlaybackService(provider, output);

        var played = await service.SpeakAsync(new SpeechRequest("Cleared for takeoff", SpeechLanguage.InternationalEnglish, "en-voice"));
        Assert.True(played);
        Assert.Equal(1, provider.Calls);
        Assert.Equal("audio/wav", output.ContentType);
        Assert.Equal(4, output.BytesPlayed);
    }

    [Fact]
    public async Task StopCancelsActiveSynthesisAndStopsOutput()
    {
        var provider = new BlockingTtsProvider();
        var output = new FakeAudioOutput();
        await using var service = new SpeechPlaybackService(provider, output);
        var speaking = service.SpeakAsync(new SpeechRequest("test", SpeechLanguage.ChineseMandarin, "zh-voice"));
        await provider.Started.Task.WaitAsync(TimeSpan.FromSeconds(2));

        await service.StopAsync();
        Assert.False(await speaking);
        Assert.Equal(1, output.StopCalls);
    }

    [Fact]
    public async Task StopWaitsForInFlightCancellationCallbacksBeforePlaybackCompletes()
    {
        var provider = new CancellationBarrierTtsProvider();
        var output = new FakeAudioOutput();
        await using var service = new SpeechPlaybackService(provider, output);
        var speaking = service.SpeakAsync(new SpeechRequest("test", SpeechLanguage.ChineseMandarin, "zh-voice"));
        await provider.Started.Task.WaitAsync(TimeSpan.FromSeconds(2));

        var stop = service.StopAsync();
        await provider.CancellationCallbackStarted.Task.WaitAsync(TimeSpan.FromSeconds(2));
        Assert.False(speaking.IsCompleted);

        provider.ReleaseCancellationCallback.TrySetResult();
        await stop.WaitAsync(TimeSpan.FromSeconds(2));
        Assert.False(await speaking.WaitAsync(TimeSpan.FromSeconds(2)));
        Assert.Equal(1, output.StopCalls);
        provider.ReleaseRegistration();
    }

    [Fact]
    public async Task DisposeWaitsForInFlightCancellationCallbacksBeforePlaybackCompletes()
    {
        var provider = new CancellationBarrierTtsProvider();
        var output = new FakeAudioOutput();
        var service = new SpeechPlaybackService(provider, output);
        var speaking = service.SpeakAsync(new SpeechRequest("test", SpeechLanguage.ChineseMandarin, "zh-voice"));
        await provider.Started.Task.WaitAsync(TimeSpan.FromSeconds(2));

        var dispose = service.DisposeAsync().AsTask();
        await provider.CancellationCallbackStarted.Task.WaitAsync(TimeSpan.FromSeconds(2));
        Assert.False(speaking.IsCompleted);

        provider.ReleaseCancellationCallback.TrySetResult();
        await dispose.WaitAsync(TimeSpan.FromSeconds(2));
        Assert.False(await speaking.WaitAsync(TimeSpan.FromSeconds(2)));
        provider.ReleaseRegistration();
    }

    private sealed class FakeTtsProvider : ITtsProvider
    {
        public string Name => "fake-tts";
        public int Calls { get; private set; }
        public Task<SpeechAudio> SynthesizeAsync(SpeechRequest request, CancellationToken cancellationToken = default)
        {
            Calls++;
            return Task.FromResult(new SpeechAudio(new MemoryStream(new byte[] { 1, 2, 3, 4 }), "audio/wav", Name, "request"));
        }
    }

    private sealed class BlockingTtsProvider : ITtsProvider
    {
        public string Name => "blocking-tts";
        public TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public async Task<SpeechAudio> SynthesizeAsync(SpeechRequest request, CancellationToken cancellationToken = default)
        {
            Started.TrySetResult();
            await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
            throw new InvalidOperationException("unreachable");
        }
    }

    private sealed class CancellationBarrierTtsProvider : ITtsProvider
    {
        public string Name => "cancellation-barrier-tts";
        public TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource CancellationCallbackStarted { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource ReleaseCancellationCallback { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private CancellationTokenRegistration _registration;

        public async Task<SpeechAudio> SynthesizeAsync(SpeechRequest request, CancellationToken cancellationToken = default)
        {
            _registration = cancellationToken.Register(() =>
            {
                CancellationCallbackStarted.TrySetResult();
                ReleaseCancellationCallback.Task.GetAwaiter().GetResult();
            });
            Started.TrySetResult();
            await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
            throw new InvalidOperationException("unreachable");
        }

        public void ReleaseRegistration() => _registration.Dispose();
    }

    private sealed class FakeAudioOutput : IAudioOutput
    {
        public string? ContentType { get; private set; }
        public int BytesPlayed { get; private set; }
        public int StopCalls { get; private set; }
        public async Task PlayAsync(Stream audio, string contentType, CancellationToken cancellationToken = default)
        {
            ContentType = contentType;
            using var memory = new MemoryStream();
            await audio.CopyToAsync(memory, cancellationToken);
            BytesPlayed = (int)memory.Length;
        }
        public Task StopAsync(CancellationToken cancellationToken = default) { StopCalls++; return Task.CompletedTask; }
    }
}
