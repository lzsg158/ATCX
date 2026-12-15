# ATCX AI Voice Pro

Desktop credential setup and operator acceptance steps: [DOUBAO-API-SETUP.md](DOUBAO-API-SETUP.md).

## Baseline and reuse

This branch is based on `parallel/i-integration` at `211939545ea26460f90489cf534e50602d6fa33c`, which already contains the E-speech work from PR #5. Do not merge PR #5 separately; it is already represented in the integration branch.

The following existing components remain the single TTS/voice implementation:
- `ITtsProvider` and `DoubaoTtsProvider`
- `IAudioOutput` and `WindowsAudioOutput`
- `DoubaoVoiceProfile` / `ControllerVoiceAssignments`
- `VoicePreviewService`
- `FlightVoice` and `RadioAudioEffects`

## Streaming input and ASR

- `IAudioInput`: platform-neutral live audio capture contract.
- `LiveVoiceRecognitionService`: composes microphone capture, continuous session ownership and ASR provider into one live recognition entry point.
- `AudioCaptureOptions`: validates PCM capture format and bounded buffer settings.
- `WindowsMicrophoneCapture`: NAudio microphone capture for Windows. Defaults to mono 16 kHz, 16-bit PCM and exposes actual device enumeration.
- `IAsrProvider`: provider-neutral streaming ASR contract. It accepts timestamped audio chunks and yields provider-native partial/final updates.
- `DoubaoRealtimeAsrProvider`: real Volcengine Realtime ASR 2.0 WebSocket adapter. It uses the documented `session.create`, `input_audio_buffer.append`, and `session.close` events and yields only provider-returned partial/final transcripts.
- `AsrResultNormalizer`: canonicalizes Mandarin/English locale tags, trims empty transcripts, validates confidence, and never guesses an unknown language.
- `ContinuousSpeechSession`: single-session ownership, session identity, monotonic event sequence and chunk validation. `StopAsync` ends microphone input gracefully and lets the ASR provider flush the final utterance; disposal or caller cancellation aborts the session.

The ASR endpoint is `wss://openspeech.bytedance.com/api/v3/speech-to-text/realtime`. It requires an account with the Realtime ASR 2.0 service enabled and an API Key. The Windows Desktop settings screen now accepts separate TTS and ASR API keys and stores them with Windows DPAPI (CurrentUser); keys are not included in ordinary profile JSON, source control, diagnostics, or logs. Existing environment variables remain supported as a fallback for command-line probes and legacy deployments. Never commit API keys. The adapter requests mono 16 kHz PCM, high-accuracy delay by default, server VAD and optional callsign/domain keyword hints (up to 100 unique terms). Microphone buffering is bounded; if capture falls behind, the stream fails explicitly instead of silently dropping speech. The service's documented supported recognition languages include Mandarin and English; it does not promise that every aviation callsign or clearance will be transcribed correctly.

## Playback

- `SpeechPlaybackService`: reuses the current `ITtsProvider` and `IAudioOutput`; supports cancellation and explicit stop.
- Existing Doubao TTS remains the only synthesis provider in this branch; do not duplicate its API or seat voice profile.

## Integration contract

- Register `WindowsMicrophoneCapture` as `IAudioInput`.
- Register `DoubaoRealtimeAsrProvider` as `IAsrProvider`.
- Construct `ContinuousSpeechSession(asrProvider)` and `LiveVoiceRecognitionService(audioInput, session)`; consume `RecognizeMicrophoneAsync(new AudioCaptureOptions(), new AsrRequestOptions(CallsignHint: "CCA1234"), ct)`.
- Consume `SpeechRecognitionResult` events. Partial events are provisional; only final events should enter downstream phrase/readback validation. Call `StopAsync` to stop microphone capture while preserving the final ASR flush; use the caller cancellation token or dispose the session for a hard abort.
- Use `SpeechPlaybackService.SpeakAsync` for synthesized output and `StopAsync` for urgent interruption or user cancellation.
- Language and confidence remain nullable if the provider does not return them. Do not infer them from transcript text.
- The ASR provider must not be used as a source of ATC clearance authority. A downstream ATC state machine must validate callsign, phrase, readback and operational context before taking action.

## Deliberate limitations

The provider and microphone capture code are implemented. The Desktop settings screen includes an explicit ASR microphone test (up to 15 seconds) and a TTS synthesis preview; these actions make real billable service calls only after the user clicks the corresponding test button. ASR test audio is sent to the provider and is not saved by ATCX. Real account/device validation still requires a configured Volcengine account and a Windows machine with a working microphone and speaker. CI tests do not claim to measure recognition accuracy, radio performance, or real device capture. A provider API response is not an ATC clearance. No API key, audio payload, or authorization header is written to logs.
