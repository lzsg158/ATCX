using System.Diagnostics;
using System.Runtime.CompilerServices;
using ATCX.Speech.Asr;
using ATCX.Speech.Audio;

namespace ATCX.Speech.VoicePro;

/// <summary>
/// Explicit, isolated half-duplex diagnostic: capture to first final, then play only a fixed test
/// prompt. No ATC state, transcript output, inferred confidence or claim of human audibility.
/// </summary>
public static class VoiceDeviceProbe
{
    public static async Task<VoiceDiagnosticSnapshot> RunAsync(IAudioInput input, IAsrProvider asr,
        ITtsProvider tts, IAudioOutput output, SpeechLanguage language, string voiceId, TimeSpan deadline,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(voiceId);
        if (deadline <= TimeSpan.Zero || deadline > TimeSpan.FromMinutes(2))
            throw new ArgumentOutOfRangeException(nameof(deadline));
        var log = new VoiceDiagnostics();
        var start = Stopwatch.GetTimestamp();
        using var window = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        window.CancelAfter(deadline);
        var token = window.Token;
        try
        {
            await Task.Run(async () =>
            {
                var microphone = new FirstFrame(input, log);
                await using var session = new ContinuousSpeechSession(asr);
                var listener = new LiveVoiceRecognitionService(microphone, session);
                var final = false;
                var listening = Stopwatch.GetTimestamp();
                try
                {
                    await foreach (var update in listener.RecognizeMicrophoneAsync(
                        new AudioCaptureOptions(), new AsrRequestOptions(CallsignHint: "CCA1234"), token))
                    {
                        if (update.IsFinal && !final)
                        {
                            final = true;
                            log.Record(1, VoiceStage.Recognition, Stopwatch.GetElapsedTime(listening));
                            await listener.StopAsync();
                        }
                    }
                    if (!final || !microphone.Read) throw new InvalidDataException();
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    log.Record(1, VoiceStage.Recognition, Stopwatch.GetElapsedTime(listening),
                        VoiceDiagnostics.Classify(ex));
                    throw;
                }
                token.ThrowIfCancellationRequested();
                var prompt = language == SpeechLanguage.ChineseMandarin
                    ? "模拟通话，国航幺两三四，无线电检查。" : "Simulation, Air China one two three four, radio check.";
                await using var player = new SpeechPlaybackService(new TimedTts(tts, log), new TimedSpeaker(output, log));
                if (!await player.SpeakAsync(new SpeechRequest(prompt, language, voiceId), token))
                    throw new OperationCanceledException(token);
            }, token).WaitAsync(token);
            log.Record(1, VoiceStage.Session, Stopwatch.GetElapsedTime(start));
        }
        catch (Exception ex)
        {
            var fault = cancellationToken.IsCancellationRequested ? VoiceFault.Cancelled :
                token.IsCancellationRequested ? VoiceFault.Timeout : VoiceDiagnostics.Classify(ex);
            log.Record(1, VoiceStage.Session, Stopwatch.GetElapsedTime(start), fault);
        }
        return log.Snapshot();
    }

    private sealed class FirstFrame(IAudioInput input, VoiceDiagnostics log) : IAudioInput
    {
        public bool Read { get; private set; }

        public async IAsyncEnumerable<AudioChunk> CaptureAsync(AudioCaptureOptions? options = null,
            [EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            var started = Stopwatch.GetTimestamp();
            await using var frames = input.CaptureAsync(options, cancellationToken).GetAsyncEnumerator(cancellationToken);
            while (true)
            {
                bool more;
                try { more = await frames.MoveNextAsync(); }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    log.Record(1, VoiceStage.Capture, Stopwatch.GetElapsedTime(started), VoiceFault.Device);
                    throw;
                }
                if (!more) yield break;
                if (!Read)
                {
                    Read = true;
                    log.Record(1, VoiceStage.Capture, Stopwatch.GetElapsedTime(started));
                }
                yield return frames.Current;
            }
        }
    }

    private sealed class TimedTts(ITtsProvider provider, VoiceDiagnostics log) : ITtsProvider
    {
        public string Name => provider.Name;

        public async Task<SpeechAudio> SynthesizeAsync(SpeechRequest request, CancellationToken cancellationToken)
        {
            var start = Stopwatch.GetTimestamp();
            try
            {
                var audio = await provider.SynthesizeAsync(request, cancellationToken);
                log.Record(1, VoiceStage.Synthesis, Stopwatch.GetElapsedTime(start));
                return audio;
            }
            catch (Exception ex)
            {
                log.Record(1, VoiceStage.Synthesis, Stopwatch.GetElapsedTime(start), VoiceDiagnostics.Classify(ex));
                throw;
            }
        }
    }

    private sealed class TimedSpeaker(IAudioOutput output, VoiceDiagnostics log) : IAudioOutput
    {
        public Task StopAsync(CancellationToken cancellationToken) => output.StopAsync(cancellationToken);

        public async Task PlayAsync(Stream audio, string contentType, CancellationToken cancellationToken)
        {
            var start = Stopwatch.GetTimestamp();
            try
            {
                await output.PlayAsync(audio, contentType, cancellationToken);
                log.Record(1, VoiceStage.Playback, Stopwatch.GetElapsedTime(start));
            }
            catch (Exception ex)
            {
                log.Record(1, VoiceStage.Playback, Stopwatch.GetElapsedTime(start),
                    ex is OperationCanceledException ? VoiceFault.Cancelled : VoiceFault.Device);
                throw;
            }
        }
    }
}
