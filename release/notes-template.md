# ATCX {version}

Source: {source}
Previous: {previous}

## Changes

Review build of the unified per-user installer and release inventory. Not a production release. Replace this paragraph with the reviewed changes before external signing.

## Compatibility

Windows x64, .NET 8 self-contained. Simulator and SimConnect are not bundled. Document the tested client versions and data licences separately. Simulation only.

## Verification

Record the exact workflow and test evidence, payload hashes, clean-client checks, authorized signer and timestamp. Leave unverified checks marked pending.

## Rollback

Back up user data and verify schema compatibility first. Verify the previous installer and its separate manifest using an independent trusted certificate fingerprint. Only the recorded previous policy-aware build can be reinstalled with /ROLLBACKFROM={version}.

## Outstanding gates

Not approved for publication. Signing, validation of the approved publisher identity, clean-machine tests, MSFS 2020/2024 and API/device acceptance remain separate requirements.
