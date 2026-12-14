using ATCX.Core.Continuity;
using ATCX.Core.Domain;
using ATCX.Speech.Audio;
using ATCX.Speech.Doubao;

namespace ATCX.Speech.VoicePro;

/// <summary>Session-local route. Center is the ACC seat. Never borrow a different seat or language.</summary>
public sealed class VoiceRadio : IDisposable
{
    private readonly object gate = new();
    private readonly ControllerVoiceAssignments snapshot = new();
    private readonly RadioScheduler scheduler;
    private ControllerPosition seat;
    private long generation;

    public VoiceRadio(ControllerVoiceAssignments voices, TimeProvider? timeProvider = null)
    {
        ArgumentNullException.ThrowIfNull(voices);
        foreach (var selection in voices.Selections) snapshot.SetSelection(selection);
        scheduler = new(timeProvider);
    }

    public bool IsBusy => scheduler.IsBusy;

    public bool Bind(long generation, ControllerPosition seat)
    {
        lock (gate)
        {
            if (!Enum.IsDefined(seat) || (generation == this.generation && seat != this.seat)
                || !scheduler.Bind(generation)) return false;
            this.generation = generation;
            this.seat = seat;
            return true;
        }
    }

    public Task<RadioStatus> EnqueueAsync(long generation, string messageId, FlightContact contact,
        Func<FlightContact, ControllerVoiceAssignments, CancellationToken, Task<VoiceResult>> play,
        string? emergencyKey = null, CancellationToken token = default, Func<bool>? stillValid = null)
    {
        ArgumentNullException.ThrowIfNull(contact);
        ArgumentNullException.ThrowIfNull(play);
        lock (gate)
        {
            if (generation <= 0 || generation != this.generation || contact.Seat != seat)
                return Task.FromResult(RadioStatus.Stale);
            if (!Enum.IsDefined(contact.Language)) return Task.FromResult(RadioStatus.Unassigned);
            var language = contact.Language == Language.ChineseMandarin
                ? SpeechLanguage.ChineseMandarin : SpeechLanguage.InternationalEnglish;
            string id;
            try { id = snapshot.GetVoice(seat, language).Trim(); }
            catch (InvalidOperationException) { return Task.FromResult(RadioStatus.Unassigned); }

            // A player's temporary changes cannot leak across turns or affect the user's settings.
            var route = new ControllerVoiceAssignments();
            route.SetSelection(language == SpeechLanguage.ChineseMandarin
                ? new(seat, id, null) : new(seat, null, id));
            return scheduler.EnqueueAsync(generation, messageId, ct =>
            {
                if (stillValid != null && !stillValid()) return Task.FromResult(VoiceResult.Cancelled);
                ct.ThrowIfCancellationRequested();
                return play(contact, route, ct);
            }, emergencyKey, token);
        }
    }

    /// <summary>Only a higher generation can resume audio after text takeover.</summary>
    public void Suspend() => scheduler.Suspend();

    public void Dispose() => scheduler.Dispose();
}
