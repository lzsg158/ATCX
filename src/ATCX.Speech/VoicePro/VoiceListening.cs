using System.Runtime.CompilerServices;
using ATCX.Speech.Asr;
using ATCX.Speech.Audio;

namespace ATCX.Speech.VoicePro;

public sealed partial class VoiceTransport
{
    private readonly Guid _flight = Guid.NewGuid();
    public string SessionId(long generation) =>
        FormattableString.Invariant($"atcx-{_flight:N}-{generation}");

    /// <summary>
    /// One half-duplex PTT stream per generation. Open only while the radio is idle;
    /// release stops capture and allows a finite final flush. On handoff/preemption,
    /// invalidate the generation instead. The callback must re-check IsCurrent on the
    /// dispatcher before consuming a queued result. Never send untrusted text to Core.
    /// </summary>
    public async Task<bool> ListenAsync(long generation, IAudioInput microphone, IAsrProvider provider,
        AsrRequestOptions options, Func<SpeechRecognitionResult, Task> onFinal,
        CancellationToken release, CancellationToken cancel = default)
    {
        lock (_gate)
        {
            if (_session == null || _generation != generation || _listening ||
                release.IsCancellationRequested || cancel.IsCancellationRequested) return false;
            _listening = true;
        }

        return await ExecuteAsync(generation, VoiceStage.Recognition, async (token, heartbeat) =>
        {
            if (release.IsCancellationRequested) return;
            await using var session = new ContinuousSpeechSession(provider);
            var capture = new ObservedInput(this, microphone, generation, release, heartbeat);
            var live = new LiveVoiceRecognitionService(capture, session);
            var request = options with { SessionId = SessionId(generation) };
            await using var events = live.RecognizeMicrophoneAsync(null, request, token).GetAsyncEnumerator(token);
            // MoveNext creates the PR #11 session before StopAsync can be requested.
            var next = events.MoveNextAsync();
            using var stop = release.Register(() =>
            {
                heartbeat();
                _ = Task.Run(async () =>
                {
                    try { await live.StopAsync().ConfigureAwait(false); }
                    catch (Exception error)
                    {
                        Fallback(generation, VoiceStage.Capture, VoiceDiagnostics.Classify(error));
                    }
                });
            });
            var recordedFinal = false;
            while (await next.ConfigureAwait(false))
            {
                var result = events.Current;
                if (!token.IsCancellationRequested && !cancel.IsCancellationRequested &&
                    result.SessionId == request.SessionId &&
                    AcceptFinal(generation, result.Sequence, result.IsFinal, capture.HasAudio))
                {
                    if (!recordedFinal)
                    {
                        recordedFinal = true;
                        Diagnostics.Record(generation, VoiceStage.Recognition, _clock.GetElapsedTime(capture.FirstAudioAt));
                    }
                    await onFinal(result).ConfigureAwait(false);
                }
                token.ThrowIfCancellationRequested();
                next = events.MoveNextAsync();
            }
            if (!release.IsCancellationRequested) throw new EndOfStreamException();
        }, cancel, recordSuccess: false).ConfigureAwait(false);
    }

    // A silent radio is normal during PTT: watchdog on actual microphone progress,
    // not on text (ASR can legitimately produce nothing until release). No audio is stored.
    private sealed class ObservedInput(VoiceTransport owner, IAudioInput source, long generation,
        CancellationToken release, Action heartbeat) : IAudioInput
    {
        private volatile bool _hasAudio;
        public bool HasAudio => _hasAudio;
        public long FirstAudioAt { get; private set; }

        public async IAsyncEnumerable<AudioChunk> CaptureAsync(AudioCaptureOptions? options = null,
            [EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            var start = owner._clock.GetTimestamp();
            await using var capture = source.CaptureAsync(options, cancellationToken)
                .GetAsyncEnumerator(cancellationToken);
            while (!release.IsCancellationRequested)
            {
                try
                {
                    if (!await capture.MoveNextAsync().ConfigureAwait(false))
                    {
                        if (release.IsCancellationRequested) break;
                        throw new EndOfStreamException();
                    }
                    cancellationToken.ThrowIfCancellationRequested();
                    capture.Current.Validate();
                }
                catch (Exception error) when (!cancellationToken.IsCancellationRequested)
                {
                    owner.Fail(generation, VoiceStage.Capture,
                        VoiceDiagnostics.Classify(error), owner._clock.GetElapsedTime(start));
                    throw;
                }
                if (release.IsCancellationRequested || !owner.IsCurrent(generation)) break;
                heartbeat();
                if (!_hasAudio)
                {
                    FirstAudioAt = owner._clock.GetTimestamp();
                    _hasAudio = true;
                    owner.Diagnostics.Record(generation, VoiceStage.Capture, owner._clock.GetElapsedTime(start));
                }
                yield return capture.Current;
            }
        }
    }
}
