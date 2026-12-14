using System.Runtime.CompilerServices;
using ATCX.Speech;
using ATCX.Speech.Asr;
using ATCX.Speech.Audio;
using ATCX.Speech.VoicePro;
using Xunit;

namespace ATCX.Core.Tests;

public sealed class VoiceDeviceProbeTests
{
    [Theory]
    [InlineData(SpeechLanguage.ChineseMandarin, "模拟通话")]
    [InlineData(SpeechLanguage.InternationalEnglish, "Simulation")]
    public async Task ProbePlaysOnlyFixedPromptAfterMicrophoneClosed(SpeechLanguage language, string prefix)
    {
        var rig = new SyntheticRig();
        var report = await VoiceDeviceProbe.RunAsync(rig, rig, rig, rig, language, "test", TimeSpan.FromSeconds(5));
        Assert.Equal(VoiceHealth.Healthy, report.Health);
        Assert.Equal(new[] { VoiceStage.Capture, VoiceStage.Recognition, VoiceStage.Synthesis,
            VoiceStage.Playback, VoiceStage.Session }, report.Events.Select(x => x.Stage));
        Assert.StartsWith(prefix, rig.Prompt);
        Assert.DoesNotContain("transcript", rig.Prompt);
        Assert.True(rig.Played);
    }

    [Theory]
    [InlineData(VoiceStage.Capture, VoiceFault.Device)]
    [InlineData(VoiceStage.Recognition, VoiceFault.InvalidData)]
    [InlineData(VoiceStage.Synthesis, VoiceFault.Service)]
    [InlineData(VoiceStage.Playback, VoiceFault.Device)]
    public async Task FailedDeviceOrMissingFinalNotMarkedSuccessful(VoiceStage failure, VoiceFault expected)
    {
        var rig = new SyntheticRig(failure);
        var report = await VoiceDeviceProbe.RunAsync(rig, rig, rig, rig,
            SpeechLanguage.ChineseMandarin, "test", TimeSpan.FromSeconds(5));
        Assert.NotEqual(VoiceHealth.Healthy, report.Health);
        Assert.Contains(report.Events, e => e.Stage == failure && e.Fault == expected);
        Assert.False(rig.Played);
        Assert.DoesNotContain("secret", System.Text.Json.JsonSerializer.Serialize(report));
    }

    [Fact]
    public async Task ProviderThatIgnoresCancellationCannotBlockOrPlayLate()
    {
        var rig = new SyntheticRig(VoiceStage.Session);
        var report = await VoiceDeviceProbe.RunAsync(rig, rig, rig, rig,
            SpeechLanguage.ChineseMandarin, "test", TimeSpan.FromMilliseconds(100)).WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(VoiceFault.Timeout, report.Events.Last().Fault);
        rig.Release.TrySetResult();
        Assert.False(rig.Played);
    }

    private sealed class SyntheticRig(VoiceStage? fail = null) : IAudioInput, IAsrProvider, ITtsProvider, IAudioOutput
    {
        public string Name => "synthetic";
        public string? Prompt { get; private set; }
        public bool Played { get; private set; }
        public TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private bool _recording;

        public async IAsyncEnumerable<AudioChunk> CaptureAsync(AudioCaptureOptions? options,
            [EnumeratorCancellation] CancellationToken cancellationToken)
        {
            await Task.Yield();
            if (fail == VoiceStage.Capture) throw new IOException("secret");
            _recording = true;
            try { yield return new AudioChunk(new byte[3200], "audio/pcm", 16000, 1, DateTimeOffset.UtcNow); }
            finally { _recording = false; }
        }

        public async IAsyncEnumerable<AsrProviderUpdate> RecognizeAsync(IAsyncEnumerable<AudioChunk> audio,
            AsrRequestOptions options, [EnumeratorCancellation] CancellationToken cancellationToken)
        {
            await foreach (var _ in audio.WithCancellation(cancellationToken))
            {
                if (fail == VoiceStage.Session) await Release.Task;
                yield return new AsrProviderUpdate("transcript", null, null, false);
                if (fail != VoiceStage.Recognition)
                    yield return new AsrProviderUpdate("transcript", null, null, true);
                yield break;
            }
        }

        public Task<SpeechAudio> SynthesizeAsync(SpeechRequest request, CancellationToken cancellationToken)
        {
            if (_recording || fail == VoiceStage.Synthesis) throw new InvalidOperationException("secret");
            Prompt = request.Text;
            return Task.FromResult(new SpeechAudio(new MemoryStream(new byte[16]), "audio/wav", Name, "sample"));
        }

        public Task PlayAsync(Stream audio, string contentType, CancellationToken cancellationToken)
        {
            if (fail == VoiceStage.Playback) throw new IOException("secret");
            Played = true;
            return Task.CompletedTask;
        }

        public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
    }
}
