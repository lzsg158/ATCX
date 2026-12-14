using System.Diagnostics;
using ATCX.Speech.VoicePro;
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
        CancellationToken token, TimeSpan? timeout = null, VoiceDiagnostics? diagnostics = null,
        long generation = 0)
    {
        if (token.IsCancellationRequested) return VoiceResult.Cancelled;
        var start = Stopwatch.GetTimestamp();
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
            await Task.Run(() => PlayAsync(request, ct, superseded, diagnostics, generation), ct).WaitAsync(ct).ConfigureAwait(false);
            superseded.ThrowIfCancellationRequested();
            ct.ThrowIfCancellationRequested();
            return VoiceResult.Played;
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested || turn.IsCancellationRequested)
        { return VoiceResult.Cancelled; }
        catch (OperationCanceledException)
        {
            diagnostics?.Record(generation, VoiceStage.Session, Stopwatch.GetElapsedTime(start), VoiceFault.Timeout);
            return VoiceResult.Unavailable;
        }
        catch (Exception) { return VoiceResult.Unavailable; }
        finally
        {
            lock (gate) if (active == turn) active = null;
        }
    }

    private async Task PlayAsync(SpeechRequest request, CancellationToken token, CancellationToken superseded,
        VoiceDiagnostics? diagnostics, long generation)
    {
        token.ThrowIfCancellationRequested();
        var synthesisStart = Stopwatch.GetTimestamp();
        SpeechAudio audio;
        try
        {
            audio = await provider.SynthesizeAsync(request, token).ConfigureAwait(false);
            diagnostics?.Record(generation, VoiceStage.Synthesis, Stopwatch.GetElapsedTime(synthesisStart));
        }
        catch (Exception error)
        {
            diagnostics?.Record(generation, VoiceStage.Synthesis, Stopwatch.GetElapsedTime(synthesisStart),
                VoiceDiagnostics.Classify(error));
            throw;
        }
        using var content = audio.Content;
        token.ThrowIfCancellationRequested();
        superseded.ThrowIfCancellationRequested();
        var playbackStart = Stopwatch.GetTimestamp();
        try
        {
            await output.PlayAsync(content, audio.ContentType, token).ConfigureAwait(false);
            diagnostics?.Record(generation, VoiceStage.Playback, Stopwatch.GetElapsedTime(playbackStart));
        }
        catch (Exception error)
        {
            diagnostics?.Record(generation, VoiceStage.Playback, Stopwatch.GetElapsedTime(playbackStart),
                VoiceDiagnostics.Classify(error));
            throw;
        }
    }
}
