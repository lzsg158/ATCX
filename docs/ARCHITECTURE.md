# ATCX Architecture v0.1

## Principles
- Simulator integration is isolated behind adapters; the core domain remains testable without MSFS.
- Safety decisions are deterministic and fail closed.
- Language models may classify or phrase requests but may not independently authorize clearances.
- Online-network adapters begin read-only and must respect each network's rules and authority model.
- Missing, stale, contradictory or unverified data blocks clearance workflows.

## Components
- ATCX.Core: domain models, intent parser, phrasebook, safety gate and ATC orchestration.
- ATCX.Desktop (planned): Windows UI, push-to-talk and radar presentation.
- ATCX.SimConnect (planned): MSFS 2020/2024 telemetry and traffic adapter.
- ATCX.Speech (planned): speech-to-text and text-to-speech provider abstractions.
- ATCX.Networks (planned): separately permissioned, initially read-only online traffic integrations.

## Initial scope
The first milestone implements only a bilingual request parser, phrase responses and conservative safety checks. It does not connect to MSFS or issue operational clearances.
