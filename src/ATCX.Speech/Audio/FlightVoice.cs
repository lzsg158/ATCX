using ATCX.Core.Continuity;
using ATCX.Core.Domain;
using ATCX.Speech.Doubao;

namespace ATCX.Speech.Audio;

public enum VoiceResult { Played, Unassigned, Unavailable, Cancelled }

/// <summary>One playback channel per session. A more recent turn supersedes pending audio.</summary>
public sealed class FlightVoice(ITtsProvider provider, IAudioOutput output)
{
    private readonly object gate = new();
    private CancellationTokenSource? active;

    public async Task<VoiceResult> SpeakAsync(FlightContact contact, ControllerVoiceAssignments voices,
        CancellationToken token, TimeSpan? timeout = null)
    {
        if (token.IsCancellationRequested) return VoiceResult.Cancelled;
        using var turn = new CancellationTokenSource();
        lock (gate)
        {
            // CancelAsync marks the token now but runs provider callbacks off the dispatcher.
            if (active is not null) _ = active.CancelAsync();
            active = turn;
        }
        try
        {
            if (!Enum.IsDefined(contact.Language) || !Enum.IsDefined(contact.Seat)) return VoiceResult.Unassigned;
            var language = contact.Language == Language.ChineseMandarin
                ? SpeechLanguage.ChineseMandarin : SpeechLanguage.InternationalEnglish;
            string voice;
            try { voice = voices.GetVoice(contact.Seat, language); }
            catch (InvalidOperationException) { return VoiceResult.Unassigned; }

            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token, turn.Token);
            var budget = timeout ?? TimeSpan.FromSeconds(25);
            if (budget <= TimeSpan.Zero) return VoiceResult.Unavailable;
            deadline.CancelAfter(budget);
            var ct = deadline.Token;
            var request = new SpeechRequest(contact.Message, language, voice.Trim());
            // Include synchronous provider setup in the deadline; never run it on the UI thread.
            var superseded = turn.Token;
            await Task.Run(() => PlayAsync(request, ct, superseded), ct).WaitAsync(ct).ConfigureAwait(false);
            superseded.ThrowIfCancellationRequested();
            ct.ThrowIfCancellationRequested();
            return VoiceResult.Played;
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested || turn.IsCancellationRequested)
        { return VoiceResult.Cancelled; }
        catch (Exception) { return VoiceResult.Unavailable; }
        finally
        {
            lock (gate) if (active == turn) active = null;
        }
    }

    private async Task PlayAsync(SpeechRequest request, CancellationToken token, CancellationToken superseded)
    {
        token.ThrowIfCancellationRequested();
        var audio = await provider.SynthesizeAsync(request, token).ConfigureAwait(false);
        using var content = audio.Content;
        token.ThrowIfCancellationRequested();
        superseded.ThrowIfCancellationRequested();
        await output.PlayAsync(content, audio.ContentType, token).ConfigureAwait(false);
    }
}
