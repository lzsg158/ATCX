using ATCX.Core.Continuity;
using ATCX.Core.Domain;
using ATCX.Speech;
using ATCX.Speech.Audio;
using ATCX.Speech.Doubao;
using ATCX.Speech.VoicePro;
using Xunit;

namespace ATCX.Core.Tests;

public class VoiceRadioTests
{
    private static readonly FlightContact Contact = new(FlightPhase.Takeoff, ControllerPosition.Tower,
        Language.InternationalEnglish, TrackingMode.Simulator, NavigationMode.Unavailable, "CCA1234");
    private static readonly TimeSpan Budget = TimeSpan.FromSeconds(5);
    private static ControllerVoiceAssignments Voices()
    {
        var voices = new ControllerVoiceAssignments();
        foreach (var seat in Enum.GetValues<ControllerPosition>())
            voices.SetSelection(new(seat, $"zh-{seat}", $"en-{seat}"));
        return voices;
    }

    [Theory]
    [InlineData(ControllerPosition.Clearance)]
    [InlineData(ControllerPosition.Ground)]
    [InlineData(ControllerPosition.Tower)]
    [InlineData(ControllerPosition.Departure)]
    [InlineData(ControllerPosition.Center)]
    [InlineData(ControllerPosition.Approach)]
    public async Task EachSeatHasTwoIndependentExplicitVoiceRoutes(ControllerPosition seat)
    {
        var settings = Voices();
        using var radio = new VoiceRadio(settings);
        Assert.True(radio.Bind(1, seat));
        settings.RemoveSelection(seat); // session snapshot is independent
        foreach (var language in Enum.GetValues<Language>())
        {
            var contact = Contact with { Seat = seat, Language = language };
            string? actual = null;
            var result = await radio.EnqueueAsync(1, language.ToString(), contact, (c, route, ct) =>
            {
                var voice = Assert.Single(route.Selections);
                Assert.Equal(c.Seat, voice.Position);
                actual = route.GetVoice(c.Seat, c.Language == Language.ChineseMandarin
                    ? SpeechLanguage.ChineseMandarin : SpeechLanguage.InternationalEnglish);
                route.RemoveSelection(seat);
                return Task.FromResult(VoiceResult.Played);
            });
            Assert.Equal(RadioStatus.Played, result);
            Assert.Equal(language == Language.ChineseMandarin ? $"zh-{seat}" : $"en-{seat}", actual);
        }
    }

    [Fact]
    public async Task HandoffInvalidatesActiveAndQueuedAudioEvenOnDelayedPlayerCompletion()
    {
        using var radio = new VoiceRadio(Voices());
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var stopped = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Assert.True(radio.Bind(7, Contact.Seat));
        var old = radio.EnqueueAsync(7, "1", Contact, async (_, _, ct) =>
        {
            using var registration = ct.Register(() => stopped.TrySetResult());
            started.TrySetResult();
            await stopped.Task;
            return VoiceResult.Played;
        });
        await started.Task.WaitAsync(Budget);
        var queued = radio.EnqueueAsync(7, "2", Contact, (_, _, _) => throw new InvalidOperationException());
        Assert.False(radio.Bind(7, ControllerPosition.Departure));
        Assert.True(radio.Bind(8, ControllerPosition.Departure));
        await stopped.Task.WaitAsync(Budget);
        Assert.Equal(RadioStatus.Stale, await old.WaitAsync(Budget));
        Assert.Equal(RadioStatus.Stale, await queued.WaitAsync(Budget));
        Assert.False(radio.Bind(6, Contact.Seat));
        Assert.Equal(RadioStatus.Stale, await radio.EnqueueAsync(7, "3", Contact, Play));
        Assert.Equal(RadioStatus.Stale, await radio.EnqueueAsync(8, "4", Contact, Play));
        Assert.Equal(RadioStatus.Played, await radio.EnqueueAsync(8, "5",
            Contact with { Seat = ControllerPosition.Departure }, Play).WaitAsync(Budget));
    }

    [Fact]
    public async Task UnsupportedLanguageMissingAssignmentAndExpiredTurnsNeverPlay()
    {
        var settings = Voices();
        settings.SetSelection(new(Contact.Seat, "zh", null));
        using var radio = new VoiceRadio(settings);
        Assert.False(radio.Bind(1, (ControllerPosition)999));
        Assert.True(radio.Bind(1, Contact.Seat));
        Assert.Equal(RadioStatus.Unassigned, await radio.EnqueueAsync(1, "1", Contact, Play));
        Assert.Equal(RadioStatus.Unassigned, await radio.EnqueueAsync(1, "2", Contact with { Language = (Language)99 }, Play));
        Assert.Equal(RadioStatus.Cancelled, await radio.EnqueueAsync(1, "3",
            Contact with { Language = Language.ChineseMandarin }, Play, stillValid: () => false));
    }

    [Fact]
    public async Task TextTakeoverSilencesRadioAndCannotResumeTheSameGeneration()
    {
        using var radio = new VoiceRadio(Voices());
        Assert.True(radio.Bind(1, Contact.Seat));
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var active = radio.EnqueueAsync(1, "1", Contact, async (_, _, ct) =>
        {
            started.TrySetResult();
            await Task.Delay(Timeout.Infinite, ct);
            return VoiceResult.Played;
        }, "emergency");
        await started.Task.WaitAsync(Budget);
        var pending = radio.EnqueueAsync(1, "2", Contact, Play);
        radio.Suspend();
        Assert.Equal(RadioStatus.Stale, await active.WaitAsync(Budget));
        Assert.Equal(RadioStatus.Stale, await pending.WaitAsync(Budget));
        Assert.False(radio.Bind(1, Contact.Seat));
        Assert.Equal(RadioStatus.Stale, await radio.EnqueueAsync(1, "3", Contact, Play));
        Assert.True(radio.Bind(2, Contact.Seat));
        Assert.Equal(RadioStatus.Played, await radio.EnqueueAsync(2, "4", Contact, Play).WaitAsync(Budget));
    }

    private static Task<VoiceResult> Play(FlightContact c, ControllerVoiceAssignments v, CancellationToken ct)
        => Task.FromResult(VoiceResult.Played);
}
