# Doubao TTS 2.0 integration

ATCX uses the Volcano Engine Doubao Speech V3 unidirectional WebSocket TTS API for one-shot text input with streamed audio output.

## Official API

- WSS endpoint: `wss://openspeech.bytedance.com/api/v3/tts/unidirectional/stream`
- Required headers: `X-Api-Key`, `X-Api-Resource-Id`, `X-Api-Request-Id`
- Resource ID for Doubao Speech 2.0 voices: `seed-tts-2.0`
- Audio format default: MP3, 24 kHz
- Request body: `req_params.text`, `req_params.speaker`, `req_params.audio_params`

Official documentation:
- https://docs.volcengine.com/docs/doubao-voice/unidirectional-streaming-text-to-speech-websocket?lang=zh

## Runtime configuration

Set these environment variables on the trusted machine running ATCX:

- `ATCX_SPEECH_DOUBAO_API_KEY` — required API Key
- `ATCX_SPEECH_DOUBAO_RESOURCE_ID` — optional; defaults to `seed-tts-2.0`
- `ATCX_SPEECH_DOUBAO_MANDARIN_VOICE_ID` — optional override for Mandarin female/default voice (default: `zh_female_tianmeitaozi_uranus_bigtts`)
- `ATCX_SPEECH_DOUBAO_MANDARIN_MALE_VOICE_ID` — optional override for Mandarin male voice (default: `zh_male_dayi_uranus_bigtts`)
- `ATCX_SPEECH_DOUBAO_ENGLISH_VOICE_ID` — your enabled English voice ID

Example PowerShell configuration for the current user (replace values locally; never commit them):

```powershell
[Environment]::SetEnvironmentVariable("ATCX_SPEECH_DOUBAO_API_KEY", "YOUR_API_KEY", "User")
[Environment]::SetEnvironmentVariable("ATCX_SPEECH_DOUBAO_RESOURCE_ID", "seed-tts-2.0", "User")
[Environment]::SetEnvironmentVariable("ATCX_SPEECH_DOUBAO_MANDARIN_VOICE_ID", "YOUR_MANDARIN_VOICE_ID", "User")
[Environment]::SetEnvironmentVariable("ATCX_SPEECH_DOUBAO_ENGLISH_VOICE_ID", "YOUR_ENGLISH_VOICE_ID", "User")
```

Restart the application after setting variables. Voice IDs must be enabled in the Volcano Engine console and compatible with the selected resource. Do not paste API keys into GitHub source, issue comments, or chat.

## Current code

- `ITtsProvider`: provider-neutral TTS contract.
- `DoubaoTtsProvider`: V3 unidirectional WebSocket client that sends a text request and collects returned audio chunks into an MP3 stream.
- `DoubaoTtsOptions.FromEnvironment()`: reads the API key, resource ID and bilingual voice IDs from runtime environment variables.
- `DoubaoVoiceProfile`: selects Mandarin female/default, Mandarin male, or English voice.
- Tests verify language-to-voice mapping, both supplied Mandarin voice profiles and fail-closed behavior when a voice ID is missing.

## Validation status and limitations

The code is compile/test validated by GitHub Actions, but it has **not yet been live-tested with the user's API account or voice IDs**. The current provider buffers the returned audio into memory; Windows audio playback, interruption, streaming playback, retry/timeout policy and live API verification remain future work. CI must not call the paid API or contain the user's API key.

For ATC safety, generated speech is output only after the ATCX deterministic rules engine has produced the relevant simulation response. The application is for flight simulation, not real aviation operations.


## Per-seat voice selection policy

ATCX does not assign a default voice to any controller position. The user selects voices independently for each position:
- Clearance
- Ground
- Tower
- Approach
- Departure
- Center

Each position has separate Chinese Mandarin and English voice selections. If either selection is missing, ATCX reports that the user must choose a voice; it does not silently fall back to another seat or a global default.

The current core API is `ControllerVoiceAssignments.SetSelection(...)` and `GetVoice(position, language)`. Persistence and the settings UI are planned next.
