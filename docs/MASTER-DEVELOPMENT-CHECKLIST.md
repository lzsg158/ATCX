# ATCX Master Development Checklist

> Single source of truth for project scope and acceptance. Maintained by the ATCX lead developer.
> Base for this work branch: `parallel/i-integration`. This roadmap does not merge or modify `main`.
> A checked item means code exists in the integration baseline or a reviewed feature branch as explicitly stated below. It does **not** imply MSFS real-flight acceptance unless the item says so.

## Status definitions

- [x] **Code baseline exists**: source/tests are present in a known branch or integration baseline.
- [ ] **Not complete**: missing implementation, integration, evidence, or acceptance.
- [ ] **Real-world acceptance**: requires live provider/device/MSFS validation and must remain unchecked until performed.
- Draft PRs and unmerged branches are retained; no item is considered part of a released product solely because its PR CI passed.

## 1. Core flight and ATC platform

### Flight lifecycle and operational state
- [x] Flight lifecycle and phase-state foundations — `parallel/i-integration`.
- [x] Six controller-position framework (Clearance, Ground, Tower, Departure, Approach, ACC) — `parallel/i-integration`.
- [x] Basic bilingual phrase/dialogue foundations — `parallel/i-integration`.
- [x] Recovery, pause/resume and continuity foundations — `parallel/i-integration`.
- [ ] Complete deterministic clearance lifecycle across all six positions.
- [ ] Complete controller handoff rules and ownership transfer across all six positions.
- [ ] End-to-end handling for missed calls, delayed readbacks, rejected instructions and communication loss.
- [ ] Complete runway occupancy, runway crossing, takeoff and landing authorization safety gates.
- [ ] End-to-end unattended flight management with no deadlocks or silent controller stalls.

### ACC / Approach / Departure
- [x] Traffic conflict prediction foundations (CPA/TCPA and vertical-separation checks) — `parallel/i-integration`.
- [x] Basic target handoff/state foundations — `parallel/i-integration`.
- [ ] Complete sector ownership and boundary-crossing handoff.
- [ ] Complete arrival sequencing, approach spacing and runway sequencing.
- [ ] Complete missed approach / go-around re-sequencing.
- [ ] Complete Departure-to-ACC and ACC-to-Approach coordination.
- [ ] Live traffic-driven conflict resolution and controller advisory validation.

## 2. Vertical Management Engine (owned by total-development window)

- [x] Vertical phase enum and advisory model — `parallel/i-integration`.
- [x] Climb estimate constrained by explicit cleared altitude — `parallel/i-integration`.
- [x] Three-to-one TOD planning estimate — `parallel/i-integration`.
- [x] Stale route/position/traffic/weather guards in baseline vertical engine — `parallel/i-integration`.
- [x] Cruise altitude deviation monitor implemented with 8 regression tests on the controlled feature branch (CI passed).
- [ ] Integrate the reviewed cruise altitude monitor into the canonical integration branch through an approved PR.
- [x] Explicit cleared-altitude lifecycle manager implemented on the controlled feature branch: issue, amend, revoke, expiry, revision conflict protection and audit history (17 focused test cases; CI passed).
- [ ] Integrate the clearance lifecycle manager with ATC Core / Vertical Management and persistent storage through an approved integration change.
- [x] Aircraft-aware climb/descent performance estimator implemented with altitude/weight performance-grid interpolation, wind-adjusted groundspeed, explicit clearance matching and stale-data guards (12 focused tests; CI passed). Uses supplied aircraft profiles; no validated real-aircraft profile dataset is included yet.
- [ ] Populate and validate aircraft-specific performance profiles from traceable aircraft data sources; confirm values against aircraft documentation and simulator telemetry.
- [ ] TOD recomputation on route, wind, speed, altitude or destination changes.
- [ ] Published STAR/approach altitude and speed constraints.
- [ ] Descent clearance limits and restriction compliance monitor.
- [ ] Vertical conflict prediction integrated with traffic picture.
- [ ] Go-around vertical profile reset and rejoin logic.
- [ ] ACC / Approach vertical ownership handoff.
- [ ] Full-flight vertical-profile regression from climb through landing.

## 3. Flight plans, navigation and aircraft compatibility

- [x] SimBrief OFP JSON/XML parsing foundations — `parallel/i-integration`.
- [x] Flight-plan storage/history snapshot foundations — `parallel/i-integration`.
- [x] AIRAC cycle and route compatibility diagnostics foundations — `parallel/i-integration`.
- [x] SimConnect telemetry abstraction foundations — `parallel/i-integration`.
- [ ] Live SimBrief account/service integration and refresh failure handling.
- [ ] Real aircraft FMC/navigation database extraction where supported.
- [ ] Verified SID/STAR/approach procedure data and route-leg matching.
- [ ] Explicit compatibility matrix for old/new AIRAC and aircraft-specific navigation.
- [ ] Aircraft-specific adapters (e.g. FBW/Fenix/PMDG) with capability detection and safe fallback.
- [ ] Prove legacy aircraft/navigation data can complete a full flight without silent ATC stalls.
- [ ] Live MSFS 2020 and MSFS 2024 telemetry validation.

## 4. AI Voice Pro (code base on feature/ai-voice-pro, PR #11 Draft)

- [x] Provider-neutral streaming ASR contract and normalized partial/final results.
- [x] Windows microphone capture implementation.
- [x] Volcengine/Doubao Realtime ASR WebSocket adapter implementation.
- [x] Mandarin and English locale handling in provider result normalization.
- [x] Existing TTS provider, seat voice profiles and Windows audio output reused.
- [x] Cancellable recognition/playback and lifecycle regression coverage.
- [ ] Voice diagnostics: session lifecycle, latency, provider errors and health status.
- [ ] Safe text-communications fallback on ASR/TTS/provider failure.
- [ ] Recovery from text fallback without duplicating or losing pending instructions.
- [ ] Continuous pilot/controller dialogue orchestration connected to ATC Core.
- [ ] Aviation phrase/callsign/number/altitude/frequency normalization and confidence handling.
- [ ] Readback comparison against the exact issued clearance, including parameter-level mismatch.
- [ ] Incorrect/incomplete readback prompts repeat; no action before valid readback and ATC Core approval.
- [ ] Emergency message priority and safe interruption of non-emergency playback.
- [ ] Multi-seat independent voice routing and concurrency.
- [ ] Live Volcengine credentials + Windows microphone/speaker validation.
- [ ] Mandarin and international aviation English real-session accuracy/latency acceptance.

## 5. Traffic Pro (code base on feature/traffic-pro, PR #13 Draft)

- [x] Unified traffic target model and snapshot service.
- [x] SimConnect and external-provider feed separation.
- [x] Stale target/source expiry and source trust foundations.
- [x] Per-session SimConnect feed revocation and late-session protection.
- [x] Snapshot-level regression tests for source isolation, reconnect and global reset.
- [ ] Validate actual MSFS AI traffic identification and aircraft identity.
- [ ] Validate actual online multiplayer identity and visibility.
- [ ] Object-ID reuse and dense-traffic/reconnect stress testing.
- [ ] Formal consumers in ACC, Departure, Approach and Tower.
- [ ] Live conflict prediction and alert behavior with mixed AI/multiplayer traffic.
- [ ] Long-duration MSFS 2020/2024 stability acceptance.

## 6. Airport Ground Guidance Pro (code base on feature/airport-ground-guidance-pro, PR #10 Draft)

- [x] Airport ground graph/data model and route planning foundations.
- [x] 2D ground-map and aircraft-position presentation foundations.
- [x] Turn-by-turn taxi guidance foundations.
- [x] Runway hold-short STOP/HOLD SHORT advisory and offline tests.
- [x] GeoJSON import foundation and airport data metadata/validation foundation.
- [ ] Complete real airport geometry dataset with traceable authoritative sources.
- [ ] Airport data review, activation, version rollback and expiry workflow.
- [ ] Ground controller taxi-clearance route assignment and amendment.
- [ ] Tower runway occupancy / crossing / takeoff integration.
- [ ] Stand/gate assignment, pushback and taxi-in/taxi-out workflow.
- [ ] Real airport route validation in MSFS 2020/2024.

## 7. Other product systems

- [ ] Cabin Pro scope, requirements and implementation.
- [ ] Full flight event recorder (ATC events, clearances, readbacks, traffic and timeline).
- [ ] Flight replay and diagnostic export.
- [ ] Complete user settings, profiles and operational configuration.
- [ ] Installer, upgrade, rollback and clean-machine installation validation.
- [ ] Release packaging, versioning, signing and release notes.

## 8. Data coverage and governance

- [x] Airport/navigation data import and metadata foundations exist.
- [ ] Verified mainland China airport coverage.
- [ ] Verified Hong Kong, Macau and Taiwan airport coverage.
- [ ] Verified runway, taxiway, stand, hold-short and restricted-area datasets.
- [ ] Verified airway, SID, STAR, approach and sector datasets.
- [ ] Provenance, license, AIRAC/effective date, expiry and update policy for every dataset.
- [ ] Missing, stale or conflicting data must cause explicit degraded mode, never fabricated clearances.

## 9. Integration and acceptance gates

- [ ] One canonical integration branch and documented PR dependency order.
- [ ] Reconcile PR #9/#10/#11/#13 without duplicate cherry-picks or merging the same base work twice.
- [ ] Cross-module tests: ATC Core + Voice + Traffic + Ground + Vertical.
- [ ] CCA1234 ZBAD–ZSJN full-flight scenario, including taxi, departure, climb, cruise, TOD, descent, approach, landing and taxi-in.
- [ ] Fault injection: stale nav, stale telemetry, ASR outage, TTS outage, traffic loss, reconnect and app restart.
- [ ] MSFS 2020 full-flight acceptance.
- [ ] MSFS 2024 full-flight acceptance.
- [ ] Release candidate passes clean install, upgrade and rollback tests.

## Current execution focus

1. Cruise altitude monitor implemented and CI-verified on the controlled feature branch; canonical integration remains pending review.
2. Clearance lifecycle manager implemented and CI-verified; ATC Core integration and durable persistence remain pending.
3. Aircraft performance estimator code is implemented and CI-verified; validated aircraft profile data and live telemetry calibration remain pending.
4. Next: integrate active clearance lookup with Vertical Management and add clearance-to-advisory safety tests.
5. Then: voice diagnostics and text fallback; subsequently traffic/ground integration and full-flight acceptance.

## Change log

- 2026-12-14: Initial consolidated checklist based on repository/branch/PR/CI inspection. Completed marks indicate code foundations only unless explicitly stated; all live MSFS/provider acceptance remains open.

- 2026-12-14: CruiseAltitudeMonitor implemented on `feature/atcx-master-roadmap-vertical`; 8 focused tests added; GitHub Actions run #49295781161 succeeded. Not yet merged into canonical integration.

- 2026-12-14: AltitudeClearanceManager implemented with issue/amend/revoke/expiry, revision-based stale-write protection, concurrency lock and immutable revision history. Added 17 focused test cases. GitHub Actions run #49299462777 succeeded; 341 total tests passed. Two initial xUnit analyzer warnings were fixed and the final run completed without build/test warnings.

- 2026-12-14: AircraftVerticalPerformanceModel added with altitude/weight bilinear performance-grid interpolation, wind-adjusted along-track speed, clearance-target consistency checks, and stale/invalid telemetry guards. Added 12 focused tests. GitHub Actions run #49304212708 succeeded; 353 total tests passed. No real aircraft performance dataset or MSFS calibration has been claimed.
