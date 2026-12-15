# ATCX {version}

Source: {source}
Previous: {previous}

## Changes

This candidate combines the ATCX joint-acceptance baseline with the Desktop Doubao API configuration work:
- Six-seat bilingual controller voice assignments and the existing ATC readback/continuity safeguards.
- Separate Doubao TTS and Realtime ASR API Key settings in the Windows Desktop client.
- Windows DPAPI CurrentUser encrypted credential storage, with no plaintext key in ordinary profile JSON or application diagnostics.
- Explicit TTS synthesis preview and a bounded ASR microphone test with stop control.
- Versioned per-user Windows x64 installer candidate and deterministic SHA-256 package inventory.

This is an unsigned review candidate, not a production release.

## Compatibility

- Target platform: Windows x64, .NET 8 self-contained Desktop application.
- Intended simulator acceptance target: Microsoft Flight Simulator 2024.
- MSFS 2024 end-to-end compatibility has not yet been verified on a user's simulator installation.
- Simulator and SimConnect runtime files are not bundled. Install/use the simulator's supported SimConnect runtime separately.
- ATCX is for simulation and training only, not real-world aviation operations.

## Verification

- Release build and repository automated tests: record the exact successful GitHub Actions run for this source commit.
- Windows DPAPI offline smoke: verifies CurrentUser round-trip, encrypted-at-rest content, tamper rejection and clearing.
- Windows installer lifecycle and candidate inventory checks: record the exact successful packaging workflow before distribution.
- Real Volcengine account authorization, TTS playback, Mandarin/English microphone recognition, recognition quality, Windows device behavior and MSFS 2024 full-flight testing remain pending until performed on an authorized Windows test machine.
- CI and synthetic replay results do not establish live account, audio-device or simulator acceptance.

## Rollback

The previous version value {previous} is the installer policy baseline used for this candidate. It is not, by itself, proof that a signed and independently verified previous installer is available. Do not use rollback until the previous installer and its signed manifest have been independently verified and the user's data compatibility has been checked.

## Outstanding gates

- This package is unsigned and is not approved for public production release.
- A trusted, timestamped Authenticode signature from the approved publisher and a pinned publisher SHA-256 fingerprint are required.
- The detached release-manifest signature and publisher identity must pass the independent release verifier.
- A clean Windows machine must pass install, upgrade, repair, blocked-downgrade, rollback and uninstall checks without damaging user data.
- Authorized Doubao TTS and Realtime ASR account tests, Mandarin and English device tests, and the MSFS 2024 complete-flight acceptance remain required.
- Keep the release in candidate status until every applicable gate is recorded as passed by the release owner.
