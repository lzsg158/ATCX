# Doubao TTS integration

ATCX will use Volcano Engine Doubao Speech as its primary TTS provider, behind the provider-neutral `ITtsProvider` interface.

## Recommended API

For conversational ATC playback, evaluate the V3 bidirectional WebSocket streaming API:

- Endpoint: `wss://openspeech.bytedance.com/api/v3/tts/bidirection`
- Authentication header: `X-Api-Key`
- Resource header: `X-Api-Resource-Id`
- Recommended resource documented by Volcano Engine: `seed-tts-2.0`

Official documentation:
- https://docs.volcengine.com/docs/doubao-voice/bidirectional-streaming-text-to-speech-websocket?lang=zh
- https://docs.volcengine.com/docs/doubao-voice/unidirectional-streaming-text-to-speech-websocket?lang=zh

The V3 WebSocket protocol is event/binary framed. Implement it against the current official protocol specification and validate server event parsing before enabling it in the desktop client. Do not replace it with an invented JSON-only WebSocket implementation.

## Configuration

Set secrets locally or in the deployment secret store. Never commit credentials.

Example environment variable names:
- `ATCX_SPEECH_DOUBAO_API_KEY`
- `ATCX_SPEECH_DOUBAO_RESOURCE_ID`
- `ATCX_SPEECH_DOUBAO_MANDARIN_VOICE_ID`
- `ATCX_SPEECH_DOUBAO_ENGLISH_VOICE_ID`

Voice IDs must be selected from the voices enabled in the user's Volcano Engine console. Availability, language support, account region and pricing depend on the account/model entitlement.

## ATCX voice behavior

- Chinese controller output: Mandarin voice profile.
- English controller output: International English voice profile.
- Keep callsign, runway designators, frequencies, headings, altitudes and flight levels in a pronunciation dictionary.
- Queue audio by controller position and priority.
- Allow interruption for urgent safety advisories.
- Do not synthesize a clearance until the deterministic ATC safety engine has produced an allowed simulation decision.
- Online network integration remains read-only unless the network explicitly authorizes an integration.

## Current implementation status

This commit adds the provider contract, settings model and bilingual voice selection. It does **not** yet make a live Doubao API call or play audio. The next task is implementing and testing the official V3 WebSocket framing/event lifecycle, then wiring decoded audio to the Windows audio output layer.
