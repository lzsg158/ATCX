# ATCX Audio Pipeline

## Current components

- `ITtsProvider`: provider-neutral text-to-speech interface.
- `DoubaoTtsProvider`: initial Doubao 2.0 WebSocket TTS implementation.
- `IAudioOutput`: cancellable output contract for Windows playback and voice preview.
- `RadioAudioEffects`: optional mono PCM16 radio-band/noise/gain processing.

## Radio effect input format

`RadioAudioEffects.ProcessPcm16` accepts decoded mono signed 16-bit PCM samples and a sample rate. It does not decode MP3. The caller must decode the TTS audio to PCM first, then optionally process it before playback. The effect is an approximation for simulation ambience, not a radio codec or operational communications system.

## Playback status

A platform-specific Windows audio output implementation and MP3 decoder are not yet included. Voice preview and live playback are therefore not yet end-to-end functional. The interface is provided so the desktop client can implement playback without coupling the speech core to a specific audio device library.

## Safety

This is a flight-simulation audio feature only. It does not connect to or transmit on real aviation radio frequencies.
