using ATCX.Core.Continuity;
using ATCX.Core.Domain;
using ATCX.Speech;
using ATCX.Speech.Audio;
using ATCX.Speech.Doubao;
using Xunit;

namespace ATCX.Core.Tests;

public class FlightVoiceChannelTests
{
    private static readonly FlightContact Contact = new(FlightPhase.Takeoff, ControllerPosition.Tower,
        Language.InternationalEnglish, TrackingMode.Simulator, NavigationMode.Unavailable, "old");

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task SupersededAudioCannotPlayLateEvenWhenNextVoiceMissing(bool assigned)
    {
        var fake = new DelayedAudio();
        var channel = new FlightVoice(fake, fake);
        var selections = new ControllerVoiceAssignments();
        selections.SetSelection(new(ControllerPosition.Tower, "zh", "en"));
        var first = channel.SpeakAsync(Contact, selections, default);
        await fake.Started.Task.WaitAsync(TimeSpan.FromSeconds(5));
        if (assigned) selections.SetSelection(new(ControllerPosition.Ground, " ground-zh ", null));
        var next = Contact with { Seat = ControllerPosition.Ground, Language = Language.ChineseMandarin, Message = "新" };
        var result = await channel.SpeakAsync(next, selections, default);
        Assert.Equal(assigned ? VoiceResult.Played : VoiceResult.Unassigned, result);
        Assert.Equal(VoiceResult.Cancelled, await first.WaitAsync(TimeSpan.FromSeconds(5)));
        fake.Release.TrySetResult();
        await fake.Disposed.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(assigned ? 1 : 0, fake.PlayCount);
        if (assigned) Assert.Equal("ground-zh", fake.LastVoice);
    }

    [Fact]
    public async Task InvalidLanguageCannotFallBackToEnglish()
    {
        var fake = new DelayedAudio();
        var channel = new FlightVoice(fake, fake);
        var selections = new ControllerVoiceAssignments();
        selections.SetSelection(new(ControllerPosition.Tower, "zh", "en"));
        Assert.Equal(VoiceResult.Unassigned, await channel.SpeakAsync(
            Contact with { Language = (Language)77 }, selections, default));
        Assert.Null(fake.LastVoice);
    }

    private sealed class DelayedAudio : ITtsProvider, IAudioOutput
    {
        public TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Disposed { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public string Name => "memory";
        public string? LastVoice { get; private set; }
        public int PlayCount { get; private set; }
        public async Task<SpeechAudio> SynthesizeAsync(SpeechRequest request, CancellationToken cancellationToken = default)
        {
            LastVoice = request.VoiceId;
            if (request.Text == "old")
            {
                Started.TrySetResult();
                await Release.Task; // This test source ignores cancellation.
                return new(new ObservedStream(Disposed), "test", Name, "old");
            }
            return new(new MemoryStream(), "test", Name, "next");
        }
        public Task PlayAsync(Stream audio, string contentType, CancellationToken cancellationToken = default)
        {
            PlayCount++;
            return Task.CompletedTask;
        }
        public Task StopAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
    }

    private sealed class ObservedStream(TaskCompletionSource signal) : MemoryStream
    {
        protected override void Dispose(bool disposing)
        {
            base.Dispose(disposing);
            if (disposing) signal.TrySetResult();
        }
    }
}
