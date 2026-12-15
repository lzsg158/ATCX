using System.Runtime.CompilerServices;
using ATCX.Speech.Asr;
using ATCX.Speech.Audio;
using ATCX.Speech.VoicePro;
using Xunit;

namespace ATCX.Core.Tests;

public sealed class VoiceTransportTests
{
    private static readonly TimeSpan Guard = TimeSpan.FromSeconds(10);

    [Theory]
    [InlineData(VoiceStage.Capture)]
    [InlineData(VoiceStage.Recognition)]
    [InlineData(VoiceStage.Synthesis)]
    [InlineData(VoiceStage.Playback)]
    public async Task ProviderFailureLeavesTextInCharge(VoiceStage stage)
    {
        using var channel = new VoiceTransport();
        Assert.False(channel.VoiceEnabled);
        var g = channel.Recover();
        Assert.False(await channel.RunAsync(g, stage, _ => throw new EndOfStreamException("NOT_FOR_LOGS")));
        Assert.False(channel.VoiceEnabled);
        Assert.False(await channel.RunAsync(g, stage, _ => throw new InvalidOperationException()));
        var fault = Assert.Single(channel.Diagnostics.Snapshot().Events, e => e.Fault != VoiceFault.None);
        Assert.Equal((g, stage, VoiceFault.Disconnected), (fault.Generation, fault.Stage, fault.Fault));
        Assert.DoesNotContain("NOT_FOR_LOGS", fault.ToString());
    }

    [Fact]
    public async Task DeadlineDoesNotWaitForUncooperativeServiceOrAllowLateCompletion()
    {
        var time = new ManualDeadline();
        using var channel = new VoiceTransport(clock: time);
        var g = channel.Recover();
        var stuck = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var result = channel.RunAsync(g, VoiceStage.Playback, _ =>
        {
            entered.SetResult();
            return stuck.Task;
        });
        await entered.Task.WaitAsync(Guard);
        time.Fire();
        Assert.False(await result.WaitAsync(Guard));
        Assert.False(channel.VoiceEnabled);
        Assert.Contains(channel.Diagnostics.Snapshot().Events, e => e.Fault == VoiceFault.Timeout);
        var next = channel.Recover();
        stuck.SetException(new IOException());
        Assert.True(await channel.RunAsync(next, VoiceStage.Playback, _ => Task.CompletedTask));
        Assert.True(channel.IsCurrent(next));
    }

    [Fact]
    public async Task ExplicitPreemptionIsNotServiceLossButUnexpectedCancellationIs()
    {
        using var channel = new VoiceTransport();
        var g = channel.Recover();
        using var cancellation = new CancellationTokenSource();
        var preempted = channel.RunAsync(g, VoiceStage.Playback,
            token => Task.Delay(Timeout.InfiniteTimeSpan, token), cancellation.Token);
        await cancellation.CancelAsync();
        Assert.False(await preempted.WaitAsync(Guard));
        Assert.True(channel.IsCurrent(g));
        Assert.False(await channel.RunAsync(g, VoiceStage.Playback, _ => throw new OperationCanceledException()));
        Assert.False(channel.VoiceEnabled);
    }

    [Fact]
    public async Task LiveSessionRejectsPartialAndFlushesOneFinalOnGracefulStop()
    {
        using var channel = new VoiceTransport();
        var g = channel.Recover();
        using var release = new CancellationTokenSource();
        var recognizer = new Recognition();
        var finals = new List<SpeechRecognitionResult>();
        var listen = channel.ListenAsync(g, new Microphone(), recognizer, new(SessionId: "foreign"),
            r => { finals.Add(r); return Task.CompletedTask; }, release.Token);
        await recognizer.Ready.Task.WaitAsync(Guard);
        Assert.Empty(finals);
        await release.CancelAsync();
        Assert.True(await listen.WaitAsync(Guard));
        var final = Assert.Single(finals);
        Assert.True(final.IsFinal);
        Assert.Equal(channel.SessionId(g), final.SessionId);
        Assert.True(channel.VoiceEnabled);
        Assert.Contains(channel.Diagnostics.Snapshot().Events, e => e.Stage == VoiceStage.Capture);
        Assert.False(await channel.ListenAsync(g, new Microphone(), new Recognition(), new(),
            _ => throw new Exception(), CancellationToken.None));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task FiniteDeadlineCoversBothStartupAndStalledFinalAfterStop(bool releaseAfterAudio)
    {
        var time = new ManualDeadline();
        using var channel = new VoiceTransport(clock: time);
        var g = channel.Recover();
        using var release = new CancellationTokenSource();
        var recognizer = new Recognition(stallAfterStop: true);
        var mic = new Microphone(stall: !releaseAfterAudio);
        var listen = channel.ListenAsync(g, mic, recognizer, new(),
            _ => throw new InvalidOperationException(), release.Token);
        if (releaseAfterAudio)
        {
            await recognizer.Ready.Task.WaitAsync(Guard);
            await release.CancelAsync();
            await recognizer.Flushing.Task.WaitAsync(Guard);
        }
        else await mic.Opened.Task.WaitAsync(Guard);
        time.Fire();
        Assert.False(await listen.WaitAsync(Guard));
        Assert.False(channel.VoiceEnabled);
        Assert.Contains(channel.Diagnostics.Snapshot().Events, e => e.Fault == VoiceFault.Timeout);
    }

    [Fact]
    public async Task MicrophoneExceptionIsNotReportedAsAnAsrSuccess()
    {
        using var channel = new VoiceTransport();
        var g = channel.Recover();
        Assert.False(await channel.ListenAsync(g, new Microphone(fail: true), new Recognition(), new(),
            _ => throw new Exception(), CancellationToken.None).WaitAsync(Guard));
        Assert.False(channel.VoiceEnabled);
        Assert.Contains(channel.Diagnostics.Snapshot().Events, e =>
            e.Stage == VoiceStage.Capture && e.Fault == VoiceFault.Device);
    }

    [Fact]
    public async Task EmergencyCanAbortMicrophoneWithoutDisablingOutput()
    {
        using var channel = new VoiceTransport();
        var g = channel.Recover();
        var recognizer = new Recognition();
        using var abort = new CancellationTokenSource();
        var listen = channel.ListenAsync(g, new Microphone(), recognizer, new(),
            _ => throw new Exception(), CancellationToken.None, abort.Token);
        await recognizer.Ready.Task.WaitAsync(Guard);
        await abort.CancelAsync();
        Assert.False(await listen.WaitAsync(Guard));
        Assert.True(await channel.RunAsync(g, VoiceStage.Playback, _ => Task.CompletedTask));
    }

    // Explicit test clock for the single watchdog used by a single operation.
    private sealed class ManualDeadline : TimeProvider
    {
        private Action? _fire;
        public void Fire() => _fire!();
        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            _fire = () => callback(state);
            return new TimerHandle();
        }

        private sealed class TimerHandle : ITimer
        {
            public bool Change(TimeSpan dueTime, TimeSpan period) => true;
            public void Dispose() { }
            public ValueTask DisposeAsync() => ValueTask.CompletedTask;
        }
    }

    private sealed class Microphone(bool fail = false, bool stall = false) : IAudioInput
    {
        public TaskCompletionSource Opened { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public async IAsyncEnumerable<AudioChunk> CaptureAsync(AudioCaptureOptions? options = null,
            [EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            Opened.TrySetResult();
            if (fail) throw new IOException();
            if (!stall) yield return new AudioChunk(new byte[] { 1, 2 }, "audio/pcm", 16000, 1, DateTimeOffset.UnixEpoch);
            await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
        }
    }

    private sealed class Recognition(bool stallAfterStop = false) : IAsrProvider
    {
        public string Name => "Synthetic PTT";
        public TaskCompletionSource Ready { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Flushing { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public async IAsyncEnumerable<AsrProviderUpdate> RecognizeAsync(IAsyncEnumerable<AudioChunk> audio,
            AsrRequestOptions options, [EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            await using var source = audio.GetAsyncEnumerator(cancellationToken);
            if (!await source.MoveNextAsync()) yield break;
            yield return new AsrProviderUpdate("partial", "en-US", 1, false);
            Ready.TrySetResult();
            try { while (await source.MoveNextAsync()) { } }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested) { }
            Flushing.TrySetResult();
            if (stallAfterStop) await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
            yield return new AsrProviderUpdate("final", "en-US", .98, true);
        }
    }
}
