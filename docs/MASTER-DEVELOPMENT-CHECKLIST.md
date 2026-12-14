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

## 4. AI Voice Pro (Issue #21; code on `feature/dot-ai-voice-pro`, Draft PR #22)

> Status snapshot 2026-12-15. PR #22 head: `31a772e4155d511a4b92e6bbe7e29a658174af66`; base recorded by GitHub: `1d970c61ca01514bc0f71c38eaf54baaad154264`. Current integration branch has advanced to `53201cca5bf3137407d3370c5e059a1d75f63f2c`; PR #22 must be synchronized before joint acceptance. PR #22 remains Draft and is not merged. A checked code item below means code/tests exist on PR #22, not that the feature is integrated or live-accepted.

### Code and offline verification on Draft PR #22

- [x] Bounded voice-session diagnostics, monotonic event sequence, health/fault classification and stage timing; no raw audio, transcript or credentials in diagnostic events — 6 focused tests; commit `ee68cbc9`.
- [x] ASR, microphone, TTS and playback failure fallback to text; asynchronous timeout/cancellation and training heartbeat independent of voice — 11 focused tests; commit `adc984f6`.
- [x] Session generation and unique recognition-session IDs; stale-final isolation; distinguish sent, played, heard and formally read back; recovery does not replay/revive expired clearances — 5 focused tests; commit `be9ccf96`.
- [x] Mandarin / international aviation English half-duplex PTT, existing streaming ASR, per-seat TTS and text coordination in the training window — 14 synthetic joint-replay groups; commit `a5442d24`. Production trusted-controller wiring remains an integration blocker below.
- [x] Aviation closed grammar for callsign, digits, feet, flight levels, frequency, runway and waypoint; partial/low/unknown-confidence input cannot drive the core — 75 focused cases; commit `772c9d05`.
- [x] Parameter-level readback bound to the current displayed clearance, session, flight, seat, revision and validity; trusted host revalidation via `IVoiceReadbackController` — 33 focused cases; commit `35095a61`.
- [x] Incorrect/incomplete readback produces a targeted repeat prompt; expired clearance only coordinates reissue and remains subject to Core validation — 12 focused cases; commit `294d64d4`.
- [x] Emergency priority, interruption, deduplication and rate limiting; preserve pending readback state — 6 focused cases; commit `e5774aa3`.
- [x] Six independent seat voices (Clearance, Ground, Tower, Departure, ACC, Approach), single radio-output arbitration and stale-generation cancellation on handoff — 9 focused cases; commit `0502f9d9`.
- [x] Opt-in Windows/Doubao device probe and manual test instructions — 7 offline tests; Windows cross-compilation only; commit `7a765060`.
- [x] Bilingual evaluation plan and fixed 360-trial corpus/scoring utility — 3 synthetic scorer self-tests; commit `d27e2f5d`. **Scorer safety defect remains open:** a positive trial with `final=0` or required parameter mismatch can still have `accepted=1` without being counted as a false accept. Do not use its safety metrics for acceptance until `unsafe_accept` handling and regression tests are added.

### Reported offline / independent cloud results (not GitHub Actions)

- [x] Dot Linux .NET 8.0.408 Release build on the fixed baseline: 0 warnings, 0 errors.
- [x] Fixed-baseline full suite: 1025/1025 passed, 0 skipped; voice-specific suite: 178/178 passed. These are reported Dot cloud results, not evidence that GitHub Actions ran.
- [x] CCA1234 / A320 / ZBAD→ZSJN bilingual synthetic full-flight replay: 14/14 across six-seat handoffs and seven navigation conditions; includes readback faults, emergency interruption and simulated text fallback/recovery.
- [x] Windows WPF smoke and device-probe projects cross-compiled.
- [ ] Windows WPF smoke actually executed on Windows — not completed. Linux attempt exited 150 because Microsoft.WindowsDesktop.App was unavailable.
- [ ] Real Doubao account + Windows microphone/speaker live session — not completed; no authorized live account/device evidence.
- [ ] Real Mandarin and international aviation-English accuracy/latency acceptance — not completed; human voice corpus is 0/360.
- [ ] MSFS 2020/2024 live-flight validation — not completed.

### Integration blockers / review actions

- [ ] Sync PR #22 with current `integration/core-vertical-navigation` head `53201cca5bf3137407d3370c5e059a1d75f63f2c`; do not modify PR #20, the integration branch, or `main` from the voice branch.
- [ ] Implement and register a trusted production controller in the Desktop host. Current `MainWindow.OpenFlight` creates `new FlightWindow(rows)` without registering `ISimulationController` / `IVoiceReadbackController`; with a null reviewer, the voice bridge cannot authorize a readback. The offline `ReadbackScenario` is a test fixture, not proof of production host wiring.
- [ ] Fix scorer false-accept accounting: accepted without a final result must be unsafe; accepted with any required parameter mismatch must be unsafe. Add regression tests for both cases and ensure denominator/reporting includes these trials.
- [ ] Run PR #22 GitHub Actions after runner/budget availability is confirmed. PR run `49336305954` completed as failure with no assigned runner/steps; it did not execute build/tests.
- [ ] Run combined ATC Core + Voice + Vertical + Navigation regression after base synchronization and trusted-host integration.
- [ ] Preserve explicit unknown-confidence behavior: current Doubao ASR final does not expose confidence; UI displays unverified transcript for human review/manual text confirmation. It must not count as automatic voice readback.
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

- [x] Canonical integration candidate branch `integration/core-vertical-navigation` exists; current head `53201cca5bf3137407d3370c5e059a1d75f63f2c`; PR #20 remains Draft and unmerged.
- [x] PR #20 candidate at `53201cca`: GitHub Actions run `49348564973` passed Linux Release build and 816/816 tests (including four IntegratedVerticalGenerationTests); Windows runner WPF smoke passed. This result applies to that PR #20 candidate only.
- [ ] Reconcile PR #22 base: it still targets recorded base `1d970c61`, while integration head is `53201cca`; synchronize only the voice feature branch and review resulting conflicts.
- [ ] Reconcile PR #9/#10/#11/#13 and subsequent feature branches without duplicate cherry-picks or merging the same base work twice.
- [ ] Wire a trusted production `ISimulationController` / `IVoiceReadbackController` into the Desktop host before claiming end-to-end clearance/readback operation.
- [ ] Fix and regression-test voice scorer unsafe-accept accounting before relying on voice safety metrics.
- [ ] Obtain actual GitHub Actions execution for PR #22; run `49336305954` had no runner/steps and is not a test result.
- [ ] Cross-module tests: ATC Core + Voice + Traffic + Ground + Vertical + Navigation.
- [x] CCA1234 ZBAD–ZSJN bilingual synthetic full-flight replay 14/14 reported on PR #22; this is synthetic automation only, not MSFS live-flight acceptance.
- [ ] CCA1234 full integrated scenario on the current synchronized integration candidate, including taxi, departure, climb, cruise, TOD, descent, approach, landing and taxi-in.
- [ ] Fault injection: stale nav, stale telemetry, ASR outage, TTS outage, traffic loss, reconnect and app restart.
- [ ] MSFS 2020 full-flight acceptance.
- [ ] MSFS 2024 full-flight acceptance.
- [ ] Real Windows voice-device and authorized Doubao service acceptance.
- [ ] Release candidate passes clean install, upgrade and rollback tests.

## Current execution focus

1. PR #20 candidate `53201cca` has a successful GitHub Actions Linux Release run (816/816) and Windows WPF smoke run; PR #20 remains Draft and is not merged.
2. Issue #21 code is delivered on Draft PR #22; Dot reports Linux Release 1025/1025, voice-specific 178/178, CCA1234 synthetic replay 14/14, 0 warnings and 0 errors. These are independent cloud/offline results, not GitHub Actions execution or real-device acceptance.
3. First review actions for PR #22: synchronize to integration head `53201cca`, fix voice evaluation scorer unsafe-accept accounting, and wire a trusted controller into the Desktop host.
4. PR #22 GitHub Actions run `49336305954` had no runner/steps; re-run only after confirming Actions runner availability. Do not count it as passed or failed code tests.
5. Real Doubao/Windows microphone-speaker tests, 360-trial human voice evaluation, Windows actual smoke, and MSFS 2020/2024 flight acceptance remain open.
6. Continue integration of Traffic Pro, Ground Guidance and navigation compatibility only through reviewed Draft PRs; do not modify `main` or merge without approval.

## Verified repository snapshot — 2026-12-14 (Pacific time)

- Checklist scope expanded from 104 to 119 tracked module checkboxes (excluding status-definition examples): 46 checked, 73 open. Section 4 now 15/25 and section 9 now 3/15; the other sections retain their previous counts. These include offline evidence and integration sub-gates, not 46 released features.
- PR #20 head `53201cca`: latest commit adjusts Windows smoke telemetry timestamps after the session barrier. Verified assigned runners and successful actual build/test and Windows smoke steps in [integration push](https://github.com/lzsg158/ATCX/actions/runs/49348564973), [regression](https://github.com/lzsg158/ATCX/actions/runs/49348586008), and [integration PR](https://github.com/lzsg158/ATCX/actions/runs/49348586158). The 816/816 count is from the preceding checklist record; job-step verification does not independently recount test logs. Roadmap head `a381412e` also has actual Restore/Build/Test success in [CI](https://github.com/lzsg158/ATCX/actions/runs/49355433203).
- PR #22 head `31a772e4` is 2 commits behind current integration head and 14 ahead by GitHub comparison. [Dot handover](https://github.com/lzsg158/ATCX/issues/21#issuecomment-7706256621): additional 1029/1029 reported against the earlier target, not the current synchronized head. [Voice CI](https://github.com/lzsg158/ATCX/actions/runs/49336305954) remains unexecuted (runner 0, no steps). No formal GitHub reviews returned for #20 or #22. Trusted host wiring, scorer unsafe-accept accounting, synchronization and live voice constraints remain open.
- All 17 PRs are open Draft; none merged. Main remains `6b53e416`. Inventory (head → target): #1 `a8cd968a`, #2 `82b21eed`, #3 `87d88dcb`, #4 `5e3e358a`, #5 `6221eef0`, #6 `30883ce3`, #7 `10b8da1f`, #8 `5af8f65c` → main (already represented by #9, duplicate dependencies); #9 `21193954` → main; #10 `4fd1e0c2` → feature/flight-continuity; #11 `f9e76caf` → parallel/i-integration (18 non-workflow files reused in #22); #13 `48496af4` → parallel/i-integration; #15 `35430794` → parallel/i-integration; #18 `ea7e710f` and #19 `f88c0722` → feature/dot-atc-core (all three represented in #20); #20 `53201cca` → parallel/i-integration; #22 `31a772e4` → integration/core-vertical-navigation. [PR inventory](https://github.com/lzsg158/ATCX/pulls).
- No-PR development branches: roadmap `a381412e` (documentation and prior vertical foundations), early cruise `46f32088` (unique functional content not yet verified). Do not merge wholesale. [Branches](https://github.com/lzsg158/ATCX/branches). Issues #14/#16/#17/#21 remain open; no newer non-PR issue returned.
- Next owners: lead developer reviews integration and voice safety evidence; Dot remains the voice feature owner pending authorized work; Work remains disabled until explicit user authorization. No new development instructions or merge approval issued.

## Change log

- 2026-12-15: Updated AI Voice Pro status from Issue #21 handover and PR #22 (`31a772e4`). Recorded Dot-reported independent Release 1025/1025, voice suite 178/178, CCA1234 synthetic replay 14/14, Windows cross-compilation only, real voice 0/360; clarified PR #22 GitHub Actions had no runner/steps and must not be counted as executed. Added review blockers: synchronize PR #22 to integration head `53201cca`, production trusted-controller registration, and voice scorer unsafe-accept regression coverage. Recorded PR #20 candidate `53201cca` GitHub CI 816/816 plus Windows WPF smoke success. No code PR merged; main unchanged.

- 2026-12-14: Initial consolidated checklist based on repository/branch/PR/CI inspection. Completed marks indicate code foundations only unless explicitly stated; all live MSFS/provider acceptance remains open.

- 2026-12-14: CruiseAltitudeMonitor implemented on `feature/atcx-master-roadmap-vertical`; 8 focused tests added; GitHub Actions run #49295781161 succeeded. Not yet merged into canonical integration.

- 2026-12-14: AltitudeClearanceManager implemented with issue/amend/revoke/expiry, revision-based stale-write protection, concurrency lock and immutable revision history. Added 17 focused test cases. GitHub Actions run #49299462777 succeeded; 341 total tests passed. Two initial xUnit analyzer warnings were fixed and the final run completed without build/test warnings.

- 2026-12-14: AircraftVerticalPerformanceModel added with altitude/weight bilinear performance-grid interpolation, wind-adjusted along-track speed, clearance-target consistency checks, and stale/invalid telemetry guards. Added 12 focused tests. GitHub Actions run #49304212708 succeeded; 353 total tests passed. No real aircraft performance dataset or MSFS calibration has been claimed.

- 2026-12-14 (Pacific time): Verified actual runner execution for three PR #20 workflows and roadmap CI, recorded current PR/branch inventory and #22 divergence, linked evidence and clarified expanded checklist counts and Work suspension. No checkbox changes in this verification update; no feature code or PR modified.
