using ATCX.Core.Continuity;
using ATCX.Core.Domain;
using ATCX.Speech.Doubao;

namespace ATCX.Speech.Audio;

public enum VoiceResult { Played, Unassigned, Unavailable, Cancelled }

/// <summary>Optional output after text delivery. Never retries with another seat or language.</summary>
public sealed class FlightVoice(ITtsProvider provider, IAudioOutput output)
{
    public async Task<VoiceResult> SpeakAsync(FlightContact contact, ControllerVoiceAssignments voices,
        CancellationToken token, TimeSpan? timeout = null)
    {
        var language = contact.Language == Language.ChineseMandarin
            ? SpeechLanguage.ChineseMandarin : SpeechLanguage.InternationalEnglish;
        string voice;
        try { voice = voices.GetVoice(contact.Seat, language); }
        catch (InvalidOperationException) { return VoiceResult.Unassigned; }

        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
        deadline.CancelAfter(timeout ?? TimeSpan.FromSeconds(25));
        try
        {
            await PlayAsync(new SpeechRequest(contact.Message, language, voice), deadline.Token)
                .WaitAsync(deadline.Token).ConfigureAwait(false);
            return VoiceResult.Played;
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { return VoiceResult.Cancelled; }
        catch (Exception) { return VoiceResult.Unavailable; }
    }

    private async Task PlayAsync(SpeechRequest request, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var audio = await provider.SynthesizeAsync(request, token).ConfigureAwait(false);
        using var content = audio.Content;
        token.ThrowIfCancellationRequested();
        await output.PlayAsync(content, audio.ContentType, token).ConfigureAwait(false);
    }
}
