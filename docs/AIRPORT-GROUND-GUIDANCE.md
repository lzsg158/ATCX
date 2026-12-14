# Airport Ground Guidance Pro

## Scope

Independent simulator-ground-guidance subsystem. It does not implement ATC Ground/Tower decision logic and does not issue taxi, runway-crossing, line-up, or takeoff clearances. It consumes an airport ground dataset, an explicit route, and timestamped aircraft telemetry.

## Initial core

- Typed airport features: runway, taxiway, apron, terminal, stand, hold-short point, restricted area.
- Dataset provenance: version, source name/URI, publication/import timestamps, expiry, trust level.
- Fail-closed checks for airport mismatch, dataset-version mismatch, expired data, invalid geometry, invalid/stale aircraft telemetry.
- Stepwise turn instruction with target, distance, bearing, left/right/continue action, bilingual text, route progress.
- Hold-short proximity and route-end hold-short advisories; restricted polygon occupancy alert.
- Explicit unverified-data warning. Synthetic or imported-but-unverified data is never represented as official airport geometry.

## Data trust policy

1. `SyntheticTraining`: test fixtures and explicitly synthetic maps only.
2. `ImportedUnverified`: imported data awaiting source/geometry review.
3. `VerifiedOfficial`: only after an operator records a traceable official AIP/airport source and validation. Expiry is mandatory for operational trust.
4. Missing, expired, mismatched, or stale data disables guidance rather than silently falling back to invented geometry.

The first version deliberately provides the data model and deterministic guidance engine, not a claim of complete airport coverage or a finished WPF map. A real map renderer and validated airport-data ingestion are subsequent modules.

## Integration contract

- SimConnect telemetry source: existing ATCX aircraft telemetry adapter; ground speed and on-ground state must be forwarded with UTC observation time.
- Ground/Tower: publish guidance and safety advisories as read-only UI events. Controller-issued route/hold-short state remains authoritative; the guidance module cannot originate clearances.
- Regions: dataset metadata can identify mainland China, Hong Kong, Macau, and Taiwan through the existing airport directory. Each airport needs its own verified ground geometry.

## Validation

Unit tests cover route guidance, expiry, version mismatch, stale telemetry, trust warnings, hold-short advisories, and restricted-area detection. MSFS live integration and official AIP dataset validation remain outstanding.
