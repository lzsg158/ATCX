# ATCX AI Voice Pro — Phase 1

## Baseline and reuse

This branch is based on `parallel/i-integration` at `211939545ea26460f90489cf534e50602d6fa33c`, which already contains the E-speech work from PR #5. Do not merge PR #5 separately; it is already represented in the integration branch.

The following existing components remain the single TTS/voice implementation:
- `ITtsProvider` and `DoubaoTtsProvider`
- `IAudioOutput`
- `DoubaoVoiceProfile` / `ControllerVoiceAssignments`
- `VoicePreviewService`
- `FlightVoice` and `RadioAudioEffects`

## Phase 1 additions

- `IAsrProvider`: provider-neutral streaming ASR contract. It accepts timestamped audio chunks and yields provider-native partial/final updates.
- `AsrResultNormalizer`: canonicalizes Mandarin/English locale tags, trims empty transcripts, validates confidence, and never guesses an unknown language.
- `ContinuousSpeechSession`: single-session ownership, session identity, monotonic event sequence, chunk validation, cancellation and stop/dispose handling.
- `SpeechPlaybackService`: reuses the current TTS provider and audio output; last-request-wins cancellation and explicit stop.

## Deliberate non-claims

No ASR vendor adapter is included in Phase 1. The interface and session lifecycle are real code, but no microphone capture adapter or production streaming ASR provider is wired yet. Tests use explicitly named in-memory fakes and do not represent speech recognition accuracy or a live voice service. The existing Doubao TTS adapter is the production provider path; real credentials/service/device validation remains environment-dependent.

## Integration contract

- Desktop/audio host supplies an `IAsyncEnumerable<AudioChunk>` from the microphone.
- Register a production `IAsrProvider` implementation and pass it to `ContinuousSpeechSession`.
- Consume `SpeechRecognitionResult` events; partial events are provisional and only final events should be passed to downstream phrase/clearance validation.
- Use `SpeechPlaybackService.SpeakAsync` for synthesized output and `StopAsync` for urgent interruption or user cancellation.
- Language is nullable when provider language is missing/unsupported. Confidence is nullable when absent or invalid. Consumers must not treat missing confidence/language as verified.

## Safety

ASR transcripts are untrusted input, not clearances. A downstream ATC state machine must validate callsign, phrase, readback and operational context before taking action. Do not log audio payloads, credentials, or authorization headers. No API key is stored in source or tests.
