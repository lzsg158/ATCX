# ATCX Master Development Checklist

> Single source of truth for project scope and acceptance. Maintained by the ATCX lead developer.
> Base for this work branch: `parallel/i-integration`. This roadmap does not merge or modify `main`.
> A checked item means code exists in the integration baseline or a reviewed feature branch as explicitly stated below. It does **not** imply MSFS real-flight acceptance unless the item says so.

> 中文总览（面向项目负责人）：[MASTER-DEVELOPMENT-CHECKLIST.zh-CN.md](MASTER-DEVELOPMENT-CHECKLIST.zh-CN.md)。

## Status definitions

- [x] **Code baseline exists**: source/tests are present in a known branch or integration baseline.
- [ ] **Not complete**: missing implementation, integration, evidence, or acceptance.
- [ ] **Real-world acceptance**: requires live provider/device/MSFS validation and must remain unchecked until performed.
- Draft PRs and unmerged branches are retained; no item is considered part of a released product solely because its PR CI passed.

> **Current acceptance scope (2026-12-14 Pacific): MSFS 2024 only.** MSFS 2020 references in historical records are retained; they are not current acceptance gates. Cabin remains paused. Work's existing authorized PR #13 delivery is recorded; this maintenance does not authorize new work.

## Ownership and current task allocation — 2026-12-15

- **Dot:** Item 4 AI Voice Pro review fixes; item 6 Airport Ground Guidance Pro; item 7 other product systems; item 8 aviation data governance; item 9 joint integration and final acceptance. Each module remains in its own Draft PR/branch where possible.
- **Work:** Item 5 Traffic Pro only. Do not duplicate Dot's modules.
- **Total-development window:** independent code/CI review, cross-branch trust-boundary review, integration oversight, master checklist maintenance and final merge approval. Do not duplicate feature implementation owned by Dot or Work.
- **Cabin Pro:** PR #23 is a requirements proposal only. No implementation until the user approves its product decisions.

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
- [x] Integrate the clearance lifecycle manager with ATC Core / Vertical Management and persistent storage — PR #32 added Windows CurrentUser DPAPI per-run atomic audit persistence, audit-only explicit restore and fail-closed storage faults; PR #32 merged into PR #31, then PR #31 merged into the joint candidate `integration/dot-joint-acceptance@5e63b946`. Post-merge CI #49442495803 passed Release/full 1279/1279, Windows offline smoke and installer lifecycle; package candidate job was skipped. PR #30 itself remains Draft pending broader integration review.
- [x] Aircraft-aware climb/descent performance estimator implemented with altitude/weight performance-grid interpolation, wind-adjusted groundspeed, explicit clearance matching and stale-data guards (12 focused tests; CI passed). Uses supplied aircraft profiles; no validated real-aircraft profile dataset is included yet.
- [ ] Populate and validate aircraft-specific performance profiles from traceable aircraft data sources; confirm values against aircraft documentation and simulator telemetry.
- [x] TOD recomputation on route, wind, speed, altitude or destination changes — recalculated from each fresh route/telemetry snapshot; 6 focused tests / 14 cases cover route revision, equal-distance reroute, destination diversion, current/forecast wind, groundspeed, altitude, data revision, invalidation and recovery; present in `integration/core-vertical-navigation@53201cca`; full joint CI #49425323675 passed 1276/1276 at `ccf02fe3`.
- [ ] Register and wire a production `IVerticalSimulationSource` in the Desktop host. Current `FlightWindow.verticalEvidenceSource` remains null unless an external caller manually registers one; MainWindow publishes ownship telemetry/GPS and radar traffic but does not bind a production vertical evidence provider. Must join verified active route/airport data, current weather, procedure crossings, trusted traffic coverage and the exact aircraft profile; synthetic tests alone do not activate live vertical monitoring.
- [ ] Published STAR/approach altitude and speed constraints.
- [x] Descent clearance limits and restriction compliance monitor — verified procedure-crossing altitude/IAS bounds, stale/cycle/route invalidation and fail-closed behavior; `VerticalCrossingTests` covers 31 cases; present in `integration/core-vertical-navigation@53201cca`; joint CI #49425323675 passed 1276/1276. Synthetic procedure evidence only; live MSFS procedure source remains separate.
- [x] Vertical conflict prediction integrated with traffic picture — CPA vertical-overlap prediction, complete/trusted coverage requirements, stale/unknown vertical motion and manual-review-only advisories; `AccVerticalConflictTests` and full-flight replay cover synthetic traffic; joint CI #49425323675 passed 1276/1276. Live multiplayer/AI traffic acceptance remains separate.
- [x] Go-around vertical profile reset and rejoin logic — old descent targets and observations are invalidated; fresh post-go-around evidence, ownership, review and readback are required; `VerticalReentryTests` covers reconnect/restart and repeated missed approaches; joint CI #49425323675 passed 1276/1276.
- [x] ACC / Approach vertical ownership handoff — accepted transfer does not grant ownership; completion, live paired sector evidence and new signer identity are required; `VerticalTransferTests` covers stale-owner rejection and paired-sector continuity; joint CI #49425323675 passed 1276/1276.
- [x] Full-flight vertical-profile regression from climb through landing — CCA1234 A320 ZBAD→ZSJN synthetic climb/cruise/descent/approach/go-around/final/touchdown replay, six navigation-review variants; `VerticalFlightReplayTests`; joint CI #49425323675 passed 1276/1276. This is synthetic replay, not MSFS 2024 real flight.

## 3. Flight plans, navigation and aircraft compatibility

> 2026-12-15 (UTC+8): [Draft PR #34](https://github.com/lzsg158/ATCX/pull/34), `feature/dot-runtime-nav@82e81f7b5bd6700924a24a781e89764e76cda758` → `integration/dot-joint-acceptance`, branch delivery only. PR author reports SID/STAR/approach ordering, shared waypoint, mixed-data and runway-label conflict rejection; contradictory evidence withdrawn, manual report retained. Reported offline 142/142 focused, 1287/1287 full, 8 added cases, 7 pre-fix failures, Release cross-build zero warnings/errors; not independently recounted. [Push CI](https://github.com/lzsg158/ATCX/actions/runs/49461953971) and [PR CI](https://github.com/lzsg158/ATCX/actions/runs/49461957807) in progress; push Release build succeeded, full regression and Windows smoke not yet concluded. Independent lead review and live FMC/SimBrief/MSFS acceptance remain open.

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

## 4. AI Voice Pro (Dot owner; Issue #21; Draft PR #22)

> Latest: PR #32 and PR #31 are merged into PR #30's joint candidate; current head `integration/dot-joint-acceptance@5e63b946`. Post-merge Actions #49442495803 passed Release/full 1279/1279, Windows offline smoke and installer lifecycle; automatic package-check was skipped. PR #30 remains Draft and unmerged to `integration/core-vertical-navigation`; real Doubao account/device tests and MSFS 2024 acceptance remain open.

> Snapshot 2026-12-15. PR #22 head `a59b815e2e514ccbbde2340a9d45b5c0e26b939f`, target `integration/core-vertical-navigation@53201cca`; 18 commits / 65 files. Draft, not merged.

### Code delivered on the feature branch

- [x] Bounded voice-session diagnostics, monotonic event sequence, health/fault classification and stage timing; no raw audio, transcript or credentials in diagnostic events — 6 focused tests; commit `ee68cbc9`.
- [x] ASR, microphone, TTS and playback failure fallback to text; asynchronous timeout/cancellation and training heartbeat independent of voice — 11 focused tests; commit `adc984f6`.
- [x] Session generation and unique recognition-session IDs; stale-final isolation; distinguish sent, played, heard and formally read back; recovery does not replay/revive expired clearances — 5 focused tests; commit `be9ccf96`.
- [x] Mandarin / international aviation English half-duplex PTT, streaming ASR, per-seat TTS and text coordination — 14 synthetic joint-replay groups; commit `a5442d24`.
- [x] Closed aviation grammar for callsign, digits, feet, flight levels, frequency, runway and waypoint; partial/low/unknown-confidence input cannot drive Core — 75 focused cases; commit `772c9d05`.
- [x] Parameter-level readback bound to current clearance, session, flight, seat, revision and validity; host revalidation via `IVoiceReadbackController` — 33 focused cases; commit `35095a61`.
- [x] Incorrect/incomplete readback prompts targeted repeat; expired clearance only coordinates reissue and remains subject to Core validation — 12 focused cases; commit `294d64d4`.
- [x] Emergency priority, interruption, deduplication and rate limiting — 6 focused cases; commit `e5774aa3`.
- [x] Six independent seat voices, one radio-output arbiter and stale-generation cancellation on handoff — 9 focused cases; commit `0502f9d9`.
- [x] Windows/Doubao device probe and manual instructions — 7 offline tests; no real audio device evidence; commit `7a765060`.
- [x] Fixed scorer unsafe-accept accounting: accepted without final or with any required parameter mismatch is unsafe; regressions added — Python scorer 6/6; commit `992ee124`.
- [x] Desktop **supervised-training** host registers `InstructorSimulationController` and `IVoiceReadbackController` when `ATCX_SUPERVISED_TRAINING=1`; default launch remains advisory. Instructor station independently rechecks evidence and Core validates exact readback — 13 focused tests; commit `e5f8ced6`.
- [x] PR #22 synchronized to current integration base `53201cca` via `3aa5e7a4`; PR base now points to `integration/core-vertical-navigation`.
- [x] PR #31 and child PR #32 merged into the PR #30 joint candidate at `5e63b946`: Doubao TTS/ASR credentials, Windows DPAPI CurrentUser storage, key redaction, explicit TTS/ASR tests, Chinese setup guide, per-run altitude audit persistence, history-only restore and fail-closed storage behavior. Post-merge Actions #49442495803 passed Release/full 1279/1279, Windows offline smoke and installer lifecycle; package-check skipped. Real Doubao service/device and MSFS 2024 acceptance remain open.

### Actual GitHub Actions evidence

- [x] Actions run `49360363138` executed on assigned Linux and Windows runners: Release 1042/1042, 0 warnings / 0 errors; Python scorer 6/6; Windows WPF instructor/voice smoke passed.
- [x] Dot-reported earlier full suite 1025/1025, voice 178/178 and CCA1234 synthetic replay 14/14 retained as historical independent evidence, not added to GitHub CI counts.
- [ ] Real Doubao account + Windows microphone/speaker live session.
- [ ] Real Mandarin / international aviation-English accuracy and latency evaluation; human voice corpus remains 0/360.
- [ ] MSFS 2020/2024 live-flight validation.

### Remaining authority and acceptance boundaries

Current facility authority must use validated active MSFS 2024 scenery, never CSV geometry/fallback. The older combined-data wording below is superseded for active airport operations.

- [ ] Automatic simulator ATC controller backed by the reviewed combined aviation database (existing imported CSV base plus ATCX-authored SIMULATION_ONLY missing layers) and trusted simulator runtime runway, weather and traffic observations. Current implementation is supervised training only; the environment variable is not authentication and deployment requires physical instructor/pilot separation.
- [ ] Real voice/device and live ASR/TTS evidence. Current Doubao final may not expose confidence; unverified transcript remains manual-review-only and must not count as automatic readback.
- [ ] Full integrated CCA1234 flight with real MSFS 2020/2024 and real voice devices.


## 5. Traffic Pro (Work owner; Draft PR #13)

> Snapshot 2026-12-15. PR #13 head `f6af4de8e48f7cebbd0b73b800c4c51b63539ff2`, branch `feature/traffic-pro`, target still `parallel/i-integration`; Draft, not merged; latest source-authentication delivery pending independent review.

### Code and synthetic verification delivered

- [x] Unified traffic target model, immutable snapshots, SimConnect / external-provider feed separation, source-local expiry and reset.
- [x] Native SimConnect AI-state evidence is sweep-bound; known state filtering, object reuse and stale identity protections added.
- [x] Opt-in private shared-directory peer transport with explicit peers, per-peer frame identity, delayed-session rejection, missing-peer degradation and independent send-share choice — focused file-exchange tests. This is a cooperative file-sharing prototype, **not** MSFS public multiplayer or an authenticated online multiplayer service.
- [x] On reconnect/object-ID or model reuse, detach stale external links to provider-local IDs; stale evidence is filtered across the new SimConnect session. Two additional regression cases added on `1450d027`.
- [x] Synthetic density/reconnect stress: 8 sources / 4,096 targets, 100 reconnect races and 14,400 simulated-time update cycles (simulated 8 hours, not 8 hours of real runtime).
- [x] Six-seat traffic observation wired through FlightContinuityEngine, FlightDialogue, AtcEngine / existing SafetyGate and WPF flight window. Traffic can only tighten trusted conditions; it cannot issue clearances or bypass readback.
- [x] Mixed-source CPA/proximity alerts, motion-jump quarantine, bounded 96-track prediction and explicit degraded state when coverage is incomplete; radar conflict lines bounded to 32.
- [x] Opt-in `ATCX_TRAFFIC_LOG` endurance counters; incomplete scans and request failures cannot masquerade as complete coverage. No identity or coordinates logged.

- [x] Registered-provider capability, observation/session binding and rejection of forged/replayed/late evidence and reused native object IDs delivered on `f6af4de8`; [Work handover](https://github.com/lzsg158/ATCX/pull/13#issuecomment-7716719928). Independent source review and joint-host wiring remain open.

### Actual GitHub Actions evidence

- [x] [Actions 49413995640](https://github.com/lzsg158/ATCX/actions/runs/49413995640) actually executed Release build, source authentication, Traffic/Radar, full regression and WPF smoke successfully. Work reports 19/19 authentication, 91/91 Traffic/Radar, 378/378 full suite, zero warnings/errors; counts not independently recounted or added. Earlier run 49413822742 failed build/smoke; later fixed SHA passed.
- [x] Actions run `49362411465` executed on Linux/Windows: Traffic Release suite 357/357, traffic-specialized 52/52, 0 warnings / 0 errors; Windows WPF offline smoke passed.
- [x] Latest PR #13 Actions run `49362873953` on `1450d027`: Traffic Release 359/359, specialized 54/54; Linux/Windows traffic and radar jobs passed.
- [x] Fixed-baseline independent joint branch `test/traffic-pro-53201cca@485c121d`: Actions `49362899916` succeeded, joint Release 863/863, traffic/radar jobs passed.
- [ ] Validate actual MSFS AI traffic identification and aircraft identity in MSFS 2020 and 2024.
- [ ] Validate actual online multiplayer identity/visibility and cross-machine transport. Public MSFS lobby enumeration and player-account verification are not implemented.
- [ ] Real high-density traffic, real 8-hour endurance, actual memory/frame-time profiling and disconnect/reconnect acceptance in both simulator versions.
- [ ] Sync `feature/traffic-pro` to current `integration/core-vertical-navigation@53201cca` before final joint acceptance; do not modify PR #20 or `main`.
- [ ] Independently review latest `f6af4de8` Work delivery wiring in PR #30: Dot reports incorporation at `7fb11a38`, actual joint CI passed; final source review pending (historical candidate `34aa1d49` superseded).


## 6. Airport Ground Guidance Pro (Dot owner; Draft PR #10)

> 2026-12-15 (UTC+8): [Draft PR #35](https://github.com/lzsg158/ATCX/pull/35), `feature/dot-runtime-ground@85968b89e9383a5ff7f9f7a88c8bbaa8d9197117` → `integration/dot-joint-acceptance`, branch delivery only. PR author reports rejection of routes/snapping crossing hold points or restricted areas, same-source runway association, holding-point and parking connectivity diagnostics, no CSV fallback or clearance authority; 159/159 focused, 29 added cases, not independently recounted. [Push CI](https://github.com/lzsg158/ATCX/actions/runs/49462016794) and [PR CI](https://github.com/lzsg158/ATCX/actions/runs/49462019648) in progress, setup executed, build/test/smoke conclusions pending. Default/third-party active scenery accuracy and live clearance chain remain open; lead independent review pending.

> Snapshot 2026-12-15. PR #10 head `a12c50d267ba2924c178e51efc544f72f8973577`, target `integration/core-vertical-navigation@53201cca`; 32 commits / 20 files. Draft, not merged.

### Code delivered

- [x] Airport ground graph/data model, route planning, 2D map and aircraft-position presentation foundations.
- [x] Turn-by-turn taxi guidance and explicit STOP/HOLD SHORT at runway holding points.
- [x] GeoJSON import, topology validation, provenance metadata and fail-closed geometry boundary checks.
- [x] `GroundDeployment` package lifecycle code: digest binding, expiry, independent review callback, activation, version conflict handling and re-reviewed in-process rollback.
- [x] `GroundOperations.Assign/Revoke/Observe` code: Core-bound route assignment, cancel/reissue amendment path, source-generation checks and route withdrawal on stale/changed evidence — Ground focused tests reported 52/52.
- [x] Pushback, taxi-out, hold-short and taxi-in route-guidance foundations. Route preview does not grant clearance.
- [x] Read-only Tower display tied to existing Core runway state and shared `RunwaySafetyGate`; this is not a live runway occupancy data source.

### Actual GitHub Actions evidence and remaining gaps

Current requirement supersedes older authored/CSV geometry proposals below: Ground/Tower must consume validated active-scene facilities only; no CSV override, merge or fallback. PR #27 diagnostic reader wiring is reported in PR #30 at `7fb11a38`; independent review and real active-scene authority remain pending.

- [x] Actions run `49360563470` executed: Release 868/868, 0 warnings / 0 errors.
- [ ] Reuse existing CSV airport/runway base records; author only missing MSFS-scene-compatible taxiway/stand/hold-short/restricted-area geometry. Keep imported and authored provenance distinct.
- [ ] Implement and register the internal review/approval workflow for the combined imported-CSV and ATCX-authored dataset. `RegisterGroundDeployment` is currently only a composition seam; the combined reviewed dataset is not yet registered.
- [ ] Full Tower runway occupancy/crossing/takeoff evidence integration from trusted MSFS runtime observations, combined with existing imported runway records and authored missing ground geometry.
- [ ] Stand/gate allocation and complete simulator-scene-compatible pushback/taxi-in/taxi-out workflows using imported airport/runway base data plus authored missing taxiway/stand geometry.
- [ ] MSFS 2020/2024 scenery compatibility validation, including runway boundaries, holding points, crossing, takeoff, arrival and taxi-in.


## 7. Other product systems (Dot owner; independent Draft PRs)

- [ ] **Cabin Pro:** PR #23 contains a detailed requirements proposal only; awaiting user approval of D1–D7, content review, languages and acceptance limits. No Cabin implementation is authorized or included in the joint candidate.
- [x] **Flight Recorder:** PR #26 `26499a24`; bounded event/clearance/readback/traffic timeline, explicit export, privacy minimization, no raw audio or call transcript; focused 17/17, full CI 833/833.
- [x] **Flight Replay:** PR #29 `02f39a99`; offline timeline, seek/step and anonymous diagnostic export; cannot restore or issue live authority; focused 6/6, full CI 839/839.
- [x] **User Settings:** PR #28 `ee1baaaa`; local versioned profiles, atomic save, backup and stale-write protection; focused 25/25, full CI 841/841.
- [x] **Installer:** PR #24 `d95c1e82`; versioned per-user install/repair/upgrade/rollback/uninstall lifecycle; Windows runner lifecycle workflow passed, Release 816/816 and Python 5/5. Clean Windows 10/11 client acceptance remains open.
- [x] **Release Packaging:** PR #25 `8a94d062`; versioned manifest, SHA-256 inventory and unsigned candidate verification; Release 816/816, packaging 8/8, install 5/5. No production signing, certificate issuance or public release.

All PRs remain Draft and unmerged. PR #25 is stacked on PR #24; PR #29 is stacked on PR #26. Keep dependencies explicit; do not duplicate commits or merge stacked PRs independently without reviewing their base.


## 8. ATCX Aviation Data Center — active MSFS scenery is runtime authority (Dot owner; Draft PR #27)

> 2026-12-15 (UTC+8): [Draft PR #35](https://github.com/lzsg158/ATCX/pull/35), `feature/dot-runtime-ground@85968b89e9383a5ff7f9f7a88c8bbaa8d9197117` → `integration/dot-joint-acceptance`, branch delivery only. PR author reports rejection of routes/snapping crossing hold points or restricted areas, same-source runway association, holding-point and parking connectivity diagnostics, no CSV fallback or clearance authority; 159/159 focused, 29 added cases, not independently recounted. [Push CI](https://github.com/lzsg158/ATCX/actions/runs/49462016794) and [PR CI](https://github.com/lzsg158/ATCX/actions/runs/49462019648) in progress, setup executed, build/test/smoke conclusions pending. Default/third-party active scenery accuracy and live clearance chain remain open; lead independent review pending.

**Current branch delivery:** PR #27 `a630d752b4623ff967e20c482a956648da9b11e7`, target `integration/core-vertical-navigation`, Draft/unmerged. [Dot handover](https://github.com/lzsg158/ATCX/pull/27#issuecomment-7716615386); [Actions 49413211187](https://github.com/lzsg158/ATCX/actions/runs/49413211187) actually executed Release build/full tests and Windows build/facility tests successfully. Dot reports 858/858 and 17/17 respectively. Diagnostic export only; no clearance authority, no live scenery validation or Ground/Tower wiring.

**Final data-source decision:** The user's priority is accuracy against the airport scenery actually loaded in MSFS 2020/2024. The legacy OurAirports CSV must never conflict with or influence active-scene Ground/Tower facility decisions.

### Legacy CSV handling — strict isolation
- [x] Existing CSV importer and historical airport/runway/frequency/navaid dataset identified.
- [ ] Remove legacy CSV from all runtime authority paths for active airport geometry and operational facility decisions.
- [ ] If files are retained temporarily, mark them `LEGACY_REFERENCE_ONLY`; they may support non-operational airport name/ICAO search hints only. They must not write to or be converted into the active-scene facility snapshot.
- [ ] CSV must never supply/fallback/merge active-scene runway geometry, taxiway paths, taxi points, parking stands, hold-short points, runway crossings or Ground route topology.
- [ ] Do not combine CSV and SimConnect fields into one synthetic "complete" airport layout.
- [ ] Physical deletion of the CSV files is a separate user-approved cleanup; first prove logical isolation so existing airport-directory/ACC/route code is not accidentally removed.

### Single authority for current airport scenery
- [ ] Implement a typed `ActiveSceneryAirportSnapshot` that can only be produced by the SimConnect active-scenery adapter after validation.
- [x] Diagnostic reader delivered on PR #27 (branch only): query active MSFS airport facilities and correlate `RUNWAY`, `TAXI_NAME`, `TAXI_PATH`, `TAXI_POINT`, `TAXI_PARKING`, plus available `FREQUENCY`, `ARRIVAL`, `DEPARTURE`, `APPROACH` structures.
- [ ] Ground, Tower and airport map consumers accept only a validated `ActiveSceneryAirportSnapshot` for current-scene facility/geometry decisions.
- [ ] Bind cache to simulator version, airport ICAO, scenery/package identity where available, facility-data fingerprint and session/generation; invalidate on airport/scenery/session change.
- [ ] If SimConnect fails, times out, omits critical fields or cannot verify a third-party scenery, set Unsupported/Incomplete and disable dependent taxi/runway-crossing guidance. Never fallback to CSV, default-scene geometry or manual estimates.
- [ ] Clearly label simulated ATCX frequencies/programs as `ATCX_SIMULATED`; never misrepresent imported CSV frequencies/procedures as verified active-scene values.

### Accuracy and no-regression tests
- [ ] Inject deliberately different CSV and SimConnect values for the same airport; verify all Ground/Tower runtime outputs are determined only by the validated SimConnect snapshot.
- [ ] SimConnect failure/partial/timeout test proves there is no CSV fallback and no invented taxi route/clearance.
- [ ] Architecture test proves CSV importer/dataset cannot write into the active-scene snapshot or Ground/Tower facility interfaces.
- [ ] Test airport switch, scenery switch, reconnect, stale cache, and same ICAO with different scenery packages.
- [ ] Compare facility exports against in-game layouts for MSFS 2020 and 2024, default and third-party airports; report field coverage and discrepancies.
- [ ] Only scenery packages with successful in-game comparison may be labeled verified.

### First target
- [ ] Validate ZBAD and ZSJN against active scenery at runtime; test default and third-party scenery separately.
- [ ] Deliver the reader, typed snapshot boundary, provenance, cache invalidation, validation, architecture tests, facility exports and fixed-SHA Release/Windows/MSFS evidence.
- [ ] Keep PR #27 Draft until independently reviewed; no merge without total-development approval.

**Acceptance rule:** Legacy CSV has no write or fallback authority over current-scene airport facilities. The goal is exact correspondence with the active simulator scenery, not merely suppressing conflict warnings.

## 9. Integration and acceptance gates (Dot owner for delivery; total-development window for independent review)

> Latest joint candidate `5e63b946`: PR #31/#32 changes integrated; post-merge CI #49442495803 passed 1279/1279, Windows offline smoke and installer lifecycle. Final product NOT ACCEPTED; PR #30 still open to canonical integration base; real MSFS 2024 flight remains unperformed.

- [x] Canonical integration candidate `integration/core-vertical-navigation@53201cca` exists; PR #20 remains Draft and unmerged.
- [x] PR #20 candidate: GitHub Actions run `49348564973` passed Linux Release 816/816 and Windows WPF smoke.
- [x] PR #22 synchronized to the canonical integration base; scorer unsafe-accept fix and supervised instructor host delivered. Actions `49360363138`: Release 1042/1042, scorer 6/6, Windows WPF smoke passed. Supervised training only; no real voice/device acceptance.
- [x] PR #10 Ground candidate Actions `49360563470`: Release 868/868. External reviewer and real airport payload remain absent.
- [x] PR #13 Work Traffic latest head `1450d027`: Actions `49362873953` passed Release 359/359 and traffic 54/54; Windows WPF smoke passed. PR #13 itself still targets old `parallel/i-integration`; final synchronization remains open.
- [x] Work's fixed-baseline traffic joint candidate `485c121d` passed Actions `49362899916`: joint Release 863/863, traffic/radar jobs passed.
- [x] PRs #23–#29 created as independent Draft module candidates/proposal: Cabin proposal, Recorder, Replay, Settings, Installer, Release Packaging and Aviation Data Governance. All remain unmerged.
- [x] Joint candidate PR #30 `integration/dot-joint-acceptance@cff862b3`: 74 commits / 148 files. Actions `49362762158`: Release 1215/1215, 0 warnings / 0 errors; Python scorer 6/6, installer policy 5/5, packaging 8/8; Windows WPF offline smoke passed.
- [x] PR #30 separate Actions run `49362739797` Windows installer lifecycle job completed successfully. This is a hosted runner lifecycle test, not a clean Windows 10/11 client installation.
- [ ] Review/fix external traffic evidence trust boundary: `JointTrafficIntake` strips `LinkedSimObjectId` from external samples, and Work `1450d027` filters stale evidence across session changes; however `MainWindow.UpdateTrafficEvidence` / `TrafficPicture.ReplaceEvidence` still lacks a registered-provider capability binding. Add a regression for fresh evidence submitted by an untrusted external caller targeting a reused native `SIM-{objectId}`.
- [ ] Reconcile PR #13 base and all remaining feature branches with `integration/core-vertical-navigation@53201cca` without duplicate cherry-picks or modifying PR #20.
- [ ] Update PR #30 candidate from Work `34aa1d49` to include reviewed Work `f6af4de8` and wire registered-provider capability; historical joint candidate `485c121d` does not validate this new SHA.
- [ ] Full simulator authority composition: automatic controller plus internally reviewed combined CSV-base/ATCX-authored airport, navigation and procedure data and trusted MSFS runtime runway, weather and traffic observations. Current instructor host is supervised training only; the internal authored-data review/catalog workflow is not deployed.
- [ ] True online multiplayer service and authenticated player identity; current shared-directory peer transport is only a private cooperative prototype.
- [x] CCA1234 / A320 / ZBAD→ZSJN bilingual synthetic full-flight replay 14/14 reported on PR #22; PR #30 joint candidate reports 16/16 integrated synthetic scenarios. Neither is an MSFS real-flight acceptance.
- [ ] Full integrated CCA1234 scenario on the synchronized candidate, including taxi, departure, climb, cruise, TOD, descent, approach, landing and taxi-in against the selected MSFS scenery and combined imported CSV base plus ATCX-authored missing layers.
- [ ] Fault injection: stale navigation, stale telemetry, ASR/TTS outage, traffic loss, reconnect and app restart across all integrated modules.
- [ ] MSFS 2020 full-flight acceptance (historical scope, excluded from current final acceptance; not performed).
- [ ] MSFS 2024 full-flight acceptance.
- [ ] Real Windows microphone/speaker and authorized Doubao service acceptance; human voice corpus 0/360.
- [ ] Clean Windows 10/11 client install, upgrade, rollback and uninstall acceptance; Windows Server Runner tests are not clean-client acceptance.
- [ ] Production code signing, release approval and public release.


## Independent final audit — 2026-12-15 (UTC+8)

**Final product acceptance: NOT ACCEPTED.** Audit comment: [PR #30 final review #7710466858](https://github.com/lzsg158/ATCX/pull/30#issuecomment-7710466858). Fixed candidate: `integration/dot-joint-acceptance@cff862b3f595e6a8d5ae5bf34dcaa091ce2df7f7`.

### Repository and CI state verified

- `main` remains `6b53e416df8b9ed7e6619d12256af4f1998a7760`; PR #30 candidate is 224 commits ahead of main. No code from the joint candidate has been merged into main.
- GitHub currently lists 27 PRs: 25 open Draft and 2 merged (#31, #32); PR #30 remains open Draft.
- Current sections 1–9: 78 checklist items have code/CI evidence, 69 remain open (147 total). This is not a product-completion percentage.
- PR #30 CI passed: Release 1215/1215, 0 warnings / 0 errors; voice scorer 6/6, installer policy 5/5, packaging 8/8; Windows WPF smoke and Windows Runner installer lifecycle passed.
- PR #13 latest head is `1450d027`, but PR #30/report still pins Work Traffic `34aa1d49`; the latest Work commit is not in the joint candidate.
- Main branch API currently reports branch protection disabled.

### Blocking final findings

- **P0 — No complete production ATC controller.** Desktop registers `InstructorSimulationController` only when `ATCX_SUPERVISED_TRAINING=1`; default flight window is advisory-only. The instructor adapter is a manual instructor surface, only allows HoldPosition/Climb/Maintain/Descend, and `VerifyReference` returns false. It does not implement a complete six-seat route/runway/taxi/takeoff/approach/landing controller.
- **P1 — Traffic evidence provenance gap.** Public `MainWindow.UpdateTrafficEvidence` calls `TrafficPicture.ReplaceEvidence`; evidence is filtered for freshness but not authenticated against a registered provider capability or SimConnect generation. `TrafficAttribution.Resolve` trusts a nonempty provider string plus matching TrackId/Callsign. Existing tests cover external sample-link stripping, not fresh forged evidence. Require capability/generation binding and forged/replay/reused-object regression tests.
- **P1 — Stale traffic dependency.** PR #30 includes Work `34aa1d49`, not latest PR #13 `1450d027`; integrate latest Work fix and rerun joint CI.
- **P1 — Existing CSV base is not yet fully packaged/integrated, and missing simulation layers remain.** The initial OurAirports CSV snapshot and importer already exist; do not rebuild those airport/runway/frequency/navaid records. PR #27 must package and auto-load the existing snapshot, verify ZBAD/ZSJN coverage, author only missing ground/procedure/sector layers, and integrate the combined dataset. New external procurement is out of scope by user decision.
- **P1 — Voice not proven for automatic readback.** Doubao ASR path has no usable confidence; UI treats it as unverified text and requires manual confirmation. Real Doubao account and Windows audio device testing are absent; human voice corpus is 0/360.
- **P1 — No real simulator or true online multiplayer acceptance.** CCA1234 14/14 is synthetic, not an MSFS 2020/2024 flight. Shared-folder traffic is a cooperative file-exchange prototype, not an authenticated public multiplayer service.
- **P2 — Release incomplete.** Package is unsigned; Windows Runner lifecycle is not clean Windows 10/11 client acceptance; main branch protection is disabled.

### Final decision

- Offline engineering/CI candidate: **conditionally passed**.
- Full ATCX product acceptance: **failed / not accepted**.
- PR #30: changes required; keep Draft. No PR merged and main unchanged.
- Reopen final acceptance only after the P0/P1 fixes, synchronized joint candidate and new CI, followed by real Windows/Doubao/MSFS 2020/2024 simulator acceptance, ATCX-authored dataset validation and multiplayer evidence.

## Current execution focus

### 2026-12-15 (UTC+8) · Runtime-readiness delivery #34–#39

All six PRs are independent drafts based on joint candidate `5e63b946`. The linked CI jobs ran on allocated runners and passed. None is merged; the joint candidate, canonical integration branch and `main` are unchanged. No installer was packaged or signed.

| Module | Draft and commit | Executed CI | Verified code or offline evidence | Gate still open |
|---|---|---|---|---|
| 3 · Navigation | [#34](https://github.com/lzsg158/ATCX/pull/34) · [`82e81f7b`](https://github.com/lzsg158/ATCX/commit/82e81f7b5bd6700924a24a781e89764e76cda758) | [Release 1287/1287 + Windows offline smoke](https://github.com/lzsg158/ATCX/actions/runs/49461953971) | Rejects contradictory SID/STAR/approach order, shared-fix evidence, mixed inputs and runway labels. | Live SimBrief/FMC, verified procedures and old/new data in MSFS 2024. |
| 6/8 · Ground & scenery | [#35](https://github.com/lzsg158/ATCX/pull/35) · [`85968b89`](https://github.com/lzsg158/ATCX/commit/85968b89e9383a5ff7f9f7a88c8bbaa8d9197117) | [Release 1308/1308 + Windows offline smoke](https://github.com/lzsg158/ATCX/actions/runs/49462016794) | Blocks taxi routes across hold points and restricted areas; same-capture diagnostics only, no legacy CSV geometry fallback. | Verified in-simulator ground geometry, runway/stand evidence and real taxi-out/taxi-in. |
| 2 · Vertical | [#36](https://github.com/lzsg158/ATCX/pull/36) · [`a913e4e6`](https://github.com/lzsg158/ATCX/commit/a913e4e63a21f60ec7a7317c3754a76bb3b386d5) | [Release 1291/1291 + Windows offline smoke](https://github.com/lzsg158/ATCX/actions/runs/49462068417) | Desktop registers same-sample SimConnect altitude/IAS/vertical speed; missing verified planning data keeps it advisory. | Live trusted route/profile/weather/traffic provider and verified climb, descent and go-around. |
| 1 · Six-seat ATC | [#37](https://github.com/lzsg158/ATCX/pull/37) · [`e9903393`](https://github.com/lzsg158/ATCX/commit/e990339331b4c2135f135521028f1dad5711287f) | [Release 1308/1308 + Windows offline smoke](https://github.com/lzsg158/ATCX/actions/runs/49462277844) | CCA1234 synthetic replay exercised six seats and seven handoffs; independent receiver and stale/reconnect guards. | No default production controller or active evidence providers; full unattended flight remains open. |
| 5/9 · Traffic | [#38](https://github.com/lzsg158/ATCX/pull/38) · [`894a1417`](https://github.com/lzsg158/ATCX/commit/894a14178ae492ae8092bf98b8cc54e15574497c) | [Release 1284/1284 + Windows offline smoke](https://github.com/lzsg158/ATCX/actions/runs/49462415206) | Added disconnect, revocation and recycled simulator object-ID regressions; did not change Work PR #13. | Actual AI/multiplayer identity, cross-machine and endurance acceptance. |
| 4 · Voice | [#39](https://github.com/lzsg158/ATCX/pull/39) · [`7550391a`](https://github.com/lzsg158/ATCX/commit/7550391a38734304b868f76edd3bf10407a103cf) | [Release 1292/1292 + Windows offline smoke](https://github.com/lzsg158/ATCX/actions/runs/49462623131) | Rejects stale readbacks on channel changes and re-entrant replacements; 13 new offline regression cases. | Real Doubao ASR/TTS, Windows audio devices and bilingual human corpus. |

The combined overlays also passed **1,375/1,375** in a separate local Release regression. This is not a merged GitHub build or a live MSFS 2024 acceptance result. See the [69-item evidence and dependency matrix](https://github.com/lzsg158/ATCX/blob/7550391a38734304b868f76edd3bf10407a103cf/docs/reports/runtime-readiness-matrix.md).

**Checklist remains: 78 checked, 69 open (147 total).** Do not mark the release gates complete until the relevant PRs are reviewed and integrated, trusted runtime sources are in place, real Doubao/traffic and the MSFS 2024 gate-to-gate flight pass, and clean Windows install/upgrade/rollback and signing are verified. MSFS 2020 is historical and not a current acceptance target. [PR #33](https://github.com/lzsg158/ATCX/pull/33) is still a separate simulation-only directory, not automatic city entry announcements or handoff.

> New #34/#35 are open Drafts targeting the joint candidate, not merged; #30 remains `5e63b946`, #31/#32 confirmed merged only into candidate chain. Search returned 28 open Draft PRs and 2 merged, 34 branch names (pagination cursor returned, completeness not confirmed); Issues #12/#14/#16/#17/#21 open, no later non-PR issue in search. No new checkbox marks; production vertical source, automatic six-seat authority, PR #33 non-virtual frequency requirement, PR #22 supervised-only host and real voice remain blocking. Dot branch delivery; total-development lead independent review and CI follow-up; no new dispatch or merge approval. Historical PR heads and repository-wide latest Actions inventory not fully reverified.

**2026-12-15 (UTC+8) latest delta — PR #33:** [national simulated channel directory](https://github.com/lzsg158/ATCX/pull/33), `feature/dot-national-sim-channels@400b34800fcdd9e5f47558529c9e722e52c75329` → `integration/dot-joint-acceptance@5e63b946`, open Draft, not merged. Dot reports 720 cities / 2,160 virtual channels and 289 airports / 1,445 five-position channels; Release Core 1304/1304 including focused 25/25, not independently recounted. [Push CI 49444740141](https://github.com/lzsg158/ATCX/actions/runs/49444740141) actually executed Release build, full Core regression, focused channel tests and Windows Desktop offline smoke successfully; [PR CI 49444750953](https://github.com/lzsg158/ATCX/actions/runs/49444750953) actually executed full suite, policy tests and Windows offline smoke successfully; installer candidate skipped. This is a read-only virtual directory, not verified frequencies, geographic ACC sectors, automatic city handoff or COM tuning. User's latest requirement rejects virtual channels; do not accept as fulfilling that requirement. Dot delivery pending lead review and scope reconciliation; no new development instruction or merge approval. Production controller, verified frequency/sector evidence and real MSFS/device acceptance remain open. PR #30 unchanged at `5e63b946`, #31/#32 merged only into candidate chain; [post-merge CI](https://github.com/lzsg158/ATCX/actions/runs/49442495803) actual Release/full tests, Windows offline smoke and installer lifecycle verified; package-check skipped. Main `6b53e416` unchanged. PR inventory: 26 open, 2 merged; #1–#8 duplicate dependencies of #9. No new non-PR issue identified. Existing PR #22 scorer fix and supervised host status unchanged; production host and live voice remain open.

**Latest 2026-12-15 update (supersedes older snapshots below):** PR #32 merged into PR #31; PR #31 merged into PR #30's joint candidate `integration/dot-joint-acceptance@5e63b946`. Post-merge Actions `49442495803` passed Release/full tests 1279/1279, Windows offline smoke and installer lifecycle; automatic package-check was skipped. The candidate remains unmerged to `integration/core-vertical-navigation`; no formal release is approved. Real Doubao account/device tests, production six-seat authority, live traffic/scenery and MSFS 2024 full-flight acceptance remain open. Main unchanged at `6b53e416`.

1. **Ownership:** Dot owns items 4, 6, 7, 8 and 9; Work owns item 5. The total-development window performs independent review, trust-boundary checks, integration oversight and final approval.
2. PR #22: scorer fix and supervised instructor host are delivered; Actions `49360363138` passed 1042/1042 plus scorer 6/6 and Windows WPF smoke. Real voice/device/MSFS remains open.
3. PR #10: Ground code and Actions 868/868 delivered; reuse existing airport/runway CSV base and author missing simulator-scene taxiway/stand geometry; combined dataset review/catalog integration remains.
4. PR #13: Work delivered six code stages plus stale-link and missing-peer hardening; latest Actions `49362873953` passed 359/359 and traffic 54/54 plus Windows WPF smoke. Fixed-baseline joint branch `485c121d` passed 863/863. Private shared-folder transport is not public online multiplayer; PR base still needs canonical synchronization.
5. PR #23–#29 contain separate product/system candidates. Cabin proposal awaits user approval; PR #27 is assigned packaging/integration of existing CSV aviation data plus authoring missing SIMULATION_ONLY layers. The earlier 348-check external real-data gap is historical, not a request to discard existing CSV materials.
6. PR #30: cross-module candidate `cff862b3`, Release 1215/1215, Windows WPF smoke, and Windows installer lifecycle job all passed on hosted runners. Candidate still pins Work `34aa1d49`, not latest `1450d027`; review external evidence-channel trust binding before any approval.
7. Keep all feature PRs Draft. Do not modify `main`, do not merge, and do not count CI/synthetic tests as real MSFS, live online multiplayer or real voice acceptance.

## Verified repository snapshot — 2026-12-15 (UTC+8)

- Current module sections 1–9 contain **147 tracked checklist items: 78 with code/CI evidence and 69 still open**. This is an implementation-evidence ratio, not a released-feature percentage; real MSFS/device/online-provider acceptance remains separately unchecked.

- PR #10: `a12c50d2` → integration/core-vertical-navigation; Draft; CI 868/868.
- PR #13: `1450d027` → parallel/i-integration; Draft; CI 359/359, traffic 54/54, Windows WPF passed; still needs sync. Fixed-base joint branch `485c121d` CI 863/863.
- PR #20: `53201cca` → parallel/i-integration; Draft; canonical integration candidate.
- PR #22: `a59b815e` → integration/core-vertical-navigation; Draft; CI 1042/1042, Python scorer 6/6, Windows WPF smoke.
- PR #23: `da35c561` → integration/core-vertical-navigation; Cabin requirements only, awaiting user approval.
- PR #24: `d95c1e82` Installer; PR #25: `8a94d062` Release Packaging; PR #26: `26499a24` Flight Recorder; PR #27: `dabd3557` Aviation Data Governance; PR #28: `ee1baaaa` User Settings; PR #29: `02f39a99` Flight Replay. All Draft, not merged.
- PR #30: `cff862b3` → integration/core-vertical-navigation; 74 commits / 148 files; Release 1215/1215, Windows WPF smoke and Windows installer lifecycle job passed. It still pins Work `34aa1d49`, so latest `1450d027` remains to be incorporated.
- PR #31: merged into `integration/dot-joint-acceptance` via candidate merge `5e63b946`; PR #32 was merged into PR #31 first. Post-merge Actions 49442495803 passed 1279/1279, Windows offline smoke and installer lifecycle; package-check skipped. Real Doubao/MSFS acceptance remains open.
- PRs #1–#30 remain Draft/open unless individually stated otherwise; none merged in this review. `main` unchanged. Historical snapshots below are retained for audit and are not current status.
 
## Historical repository snapshot — 2026-12-14 (Pacific time)

- Checklist scope expanded from 104 to 119 tracked module checkboxes (excluding status-definition examples): 46 checked, 73 open. Section 4 now 15/25 and section 9 now 3/15; the other sections retain their previous counts. These include offline evidence and integration sub-gates, not 46 released features.
- PR #20 head `53201cca`: latest commit adjusts Windows smoke telemetry timestamps after the session barrier. Verified assigned runners and successful actual build/test and Windows smoke steps in [integration push](https://github.com/lzsg158/ATCX/actions/runs/49348564973), [regression](https://github.com/lzsg158/ATCX/actions/runs/49348586008), and [integration PR](https://github.com/lzsg158/ATCX/actions/runs/49348586158). The 816/816 count is from the preceding checklist record; job-step verification does not independently recount test logs. Roadmap head `a381412e` also has actual Restore/Build/Test success in [CI](https://github.com/lzsg158/ATCX/actions/runs/49355433203).
- PR #22 head `31a772e4` is 2 commits behind current integration head and 14 ahead by GitHub comparison. [Dot handover](https://github.com/lzsg158/ATCX/issues/21#issuecomment-7706256621): additional 1029/1029 reported against the earlier target, not the current synchronized head. [Voice CI](https://github.com/lzsg158/ATCX/actions/runs/49336305954) remains unexecuted (runner 0, no steps). No formal GitHub reviews returned for #20 or #22. Trusted host wiring, scorer unsafe-accept accounting, synchronization and live voice constraints remain open.
- All 17 PRs are open Draft; none merged. Main remains `6b53e416`. Inventory (head → target): #1 `a8cd968a`, #2 `82b21eed`, #3 `87d88dcb`, #4 `5e3e358a`, #5 `6221eef0`, #6 `30883ce3`, #7 `10b8da1f`, #8 `5af8f65c` → main (already represented by #9, duplicate dependencies); #9 `21193954` → main; #10 `4fd1e0c2` → feature/flight-continuity; #11 `f9e76caf` → parallel/i-integration (18 non-workflow files reused in #22); #13 `48496af4` → parallel/i-integration; #15 `35430794` → parallel/i-integration; #18 `ea7e710f` and #19 `f88c0722` → feature/dot-atc-core (all three represented in #20); #20 `53201cca` → parallel/i-integration; #22 `31a772e4` → integration/core-vertical-navigation. [PR inventory](https://github.com/lzsg158/ATCX/pulls).
- No-PR development branches: roadmap `a381412e` (documentation and prior vertical foundations), early cruise `46f32088` (unique functional content not yet verified). Do not merge wholesale. [Branches](https://github.com/lzsg158/ATCX/branches). Issues #14/#16/#17/#21 remain open; no newer non-PR issue returned.
- Next owners: lead developer reviews integration and voice safety evidence; Dot remains the voice feature owner pending authorized work; Work remains disabled until explicit user authorization. No new development instructions or merge approval issued.

## Change log

- **2026-12-15 (UTC+8) latest delta — PR #33:** [national simulated channel directory](https://github.com/lzsg158/ATCX/pull/33), `feature/dot-national-sim-channels@400b34800fcdd9e5f47558529c9e722e52c75329` → `integration/dot-joint-acceptance@5e63b946`, open Draft, not merged. Dot reports 720 cities / 2,160 virtual channels and 289 airports / 1,445 five-position channels; Release Core 1304/1304 including focused 25/25, not independently recounted. [Push CI 49444740141](https://github.com/lzsg158/ATCX/actions/runs/49444740141) actually executed Release build, full Core regression, focused channel tests and Windows Desktop offline smoke successfully; [PR CI 49444750953](https://github.com/lzsg158/ATCX/actions/runs/49444750953) actually executed full suite, policy tests and Windows offline smoke successfully; installer candidate skipped. This is a read-only virtual directory, not verified frequencies, geographic ACC sectors, automatic city handoff or COM tuning. User's latest requirement rejects virtual channels; do not accept as fulfilling that requirement. Dot delivery pending lead review and scope reconciliation; no new development instruction or merge approval. Production controller, verified frequency/sector evidence and real MSFS/device acceptance remain open. PR #30 unchanged at `5e63b946`, #31/#32 merged only into candidate chain; [post-merge CI](https://github.com/lzsg158/ATCX/actions/runs/49442495803) actual Release/full tests, Windows offline smoke and installer lifecycle verified; package-check skipped. Main `6b53e416` unchanged. PR inventory: 26 open, 2 merged; #1–#8 duplicate dependencies of #9. No new non-PR issue identified. Existing PR #22 scorer fix and supervised host status unchanged; production host and live voice remain open.

- 2026-12-14 (Pacific): PR #30 advanced to `ccf02fe351add13dd318a7d0d507ad9cfc079a9b` (target `integration/core-vertical-navigation`), Draft/open, not merged. Dot [joint wiring handover](https://github.com/lzsg158/ATCX/pull/30#issuecomment-7717748353) at `7fb11a38` reports integration of Work `f6af4de8` and facility diagnostic `a630d752`, traffic capability/session binding and rejection of historical/unverified scenery previews. [CI 49421304243](https://github.com/lzsg158/ATCX/actions/runs/49421304243) and [CI 49425323675](https://github.com/lzsg158/ATCX/actions/runs/49425323675) both independently verified actual successful Release build/test, focused tests, Windows WPF, installer lifecycle and disposable package steps. Dot reports 1265/1265 and 121/121 at the earlier SHA; [latest handover](https://github.com/lzsg158/ATCX/pull/30#issuecomment-7718211519) reports independent cloud 1276/1276 and ground/Driver 72/72 at current SHA, not independently recounted or summed. Six-seat positive synthetic clearance/readback/handoff and ground completion binding delivered; default host remains advisory, production automatic authority and real active scenery validation remain open. New [PR #31](https://github.com/lzsg158/ATCX/pull/31) `feature/doubao-api-settings@d738704a9171c972ab01e144df45c62447962e50` targets `integration/dot-joint-acceptance@ccf02fe3`, Draft/open, 16 files, 16 commits ahead of its base. It adds DPAPI-backed TTS/ASR credentials, key-redacted diagnostics, service-test UI, Chinese operator guide and 0.2.0 candidate packaging. [Actions 49432450980](https://github.com/lzsg158/ATCX/actions/runs/49432450980) passed Release/full tests, Windows offline DPAPI smoke, disposable Windows install/upgrade/repair/blocked-downgrade/rollback/uninstall lifecycle, candidate build and inventory verification. Artifact `ATCX-0.2.0-unsigned-candidate` (ID `16830212919`) was produced; installer SHA-256 `7ca11f1205e80d06c74fa1dfbc86506868ec7db423c396006a0ca0476d1d8f90`. It remains unsigned and not approved for production. Real Doubao account/device tests, MSFS 2024 acceptance, trusted publisher signing and independent source review remain open. PR #30/#31 remain Draft; no PR merged and main unchanged.

- 2026-12-14 (Pacific): Verified 25 open Draft PRs, zero merged, 29 branches, main `6b53e416`, Issues #14/#16/#17/#21 open and no later non-PR issue. PR #13 `f6af4de8` source authentication delivered; actual CI 49413995640 passed, Work reports 378/378, 91/91, 19/19; prior 49413822742 build/smoke failed. PR #27 `a630d752` diagnostic reader delivered; actual CI 49413211187 passed, Dot reports 858/858 and Windows facility 17/17. Both pending independent review and joint wiring. PR #30 unchanged, older traffic dependency and production authority remain blocking. Roadmap CI 49410001929 actually executed Restore/Build/Test successfully. Final simulator scope MSFS 2024 only, no real flight performed. Current sections 1–9 recount: 70 checked, 75 unchecked (145 total, includes historical MSFS 2020 unchecked gate); older totals are historical. No feature code, PR, Issue or other file changed by this maintenance.

- 2026-12-15: Updated ownership to Dot items 4/6/7/8/9 and Work item 5. Recorded PR #13 latest `1450d027`, its 359/359 Release and 54/54 traffic tests, and fixed-base joint branch `485c121d` 863/863; documented stale-link and missing-peer hardening while keeping true online multiplayer and MSFS live acceptance open. Updated PR #30 `cff862b3`: Release 1215/1215, Windows WPF smoke and Windows installer lifecycle job all passed; noted it still pins Work `34aa1d49` and must incorporate latest `1450d027`. Added evidence-channel trust-binding review. No PR merged; main unchanged.

- 2026-12-15: Updated AI Voice Pro status from Issue #21 handover and PR #22 (`31a772e4`). Recorded Dot-reported independent Release 1025/1025, voice suite 178/178, CCA1234 synthetic replay 14/14, Windows cross-compilation only, real voice 0/360; clarified PR #22 GitHub Actions had no runner/steps and must not be counted as executed. Added review blockers: synchronize PR #22 to integration head `53201cca`, production trusted-controller registration, and voice scorer unsafe-accept regression coverage. Recorded PR #20 candidate `53201cca` GitHub CI 816/816 plus Windows WPF smoke success. No code PR merged; main unchanged.

- 2026-12-14: Initial consolidated checklist based on repository/branch/PR/CI inspection. Completed marks indicate code foundations only unless explicitly stated; all live MSFS/provider acceptance remains open.

- 2026-12-14: CruiseAltitudeMonitor implemented on `feature/atcx-master-roadmap-vertical`; 8 focused tests added; GitHub Actions run #49295781161 succeeded. Not yet merged into canonical integration.

- 2026-12-14: AltitudeClearanceManager implemented with issue/amend/revoke/expiry, revision-based stale-write protection, concurrency lock and immutable revision history. Added 17 focused test cases. GitHub Actions run #49299462777 succeeded; 341 total tests passed. Two initial xUnit analyzer warnings were fixed and the final run completed without build/test warnings.

- 2026-12-14: AircraftVerticalPerformanceModel added with altitude/weight bilinear performance-grid interpolation, wind-adjusted along-track speed, clearance-target consistency checks, and stale/invalid telemetry guards. Added 12 focused tests. GitHub Actions run #49304212708 succeeded; 353 total tests passed. No real aircraft performance dataset or MSFS calibration has been claimed.

- 2026-12-14 (Pacific time): Verified actual runner execution for three PR #20 workflows and roadmap CI, recorded current PR/branch inventory and #22 divergence, linked evidence and clarified expanded checklist counts and Work suspension. No checkbox changes in this verification update; no feature code or PR modified.

## Total-development follow-up dispatch — 2026-12-15 (UTC+8)

**Dispatch status:** formal follow-up instructions posted; implementation and independent re-review are pending. No existing checklist completion mark was changed by this dispatch.

1. **P0 — Complete six-seat simulator ATC controller (Dot / Issue #14).** Follow-up instruction: [Issue #14 comment #7714991547](https://github.com/lzsg158/ATCX/issues/14#issuecomment-7714991547). The final audit verified that `MainWindow.OpenFlight` only registers the manual `InstructorSimulationController` when `ATCX_SUPERVISED_TRAINING=1`; the default host has no controller, and the instructor adapter is not a production automatic controller. Implement a deterministic controller through the existing Core authority and safety gates; fail closed on missing/untrusted data. Existing Issue #14 offline items are not to be re-counted as a completed automatic controller.

2. **P1 — Traffic evidence provenance (Work / PR #13).** Follow-up instruction: [PR #13 comment #7714992473](https://github.com/lzsg158/ATCX/pull/13#issuecomment-7714992473). Require registered-provider capability and SimConnect session/generation binding, plus forged-current-evidence, replay, late-callback and object-reuse regression coverage. Work must only modify its Traffic Pro branch and hand off the API contract.

3. **P1 — Joint-host integration and latest Traffic synchronization (Dot / PR #30).** Follow-up instruction: [PR #30 comment #7714993318](https://github.com/lzsg158/ATCX/pull/30#issuecomment-7714993318). GitHub compare verified that Work commit `1450d0270eb9bbf70fa20b5112587b0c914a3657` is exactly one commit ahead of the Traffic revision `34aa1d49bd61b82a774fc0ca4f00b9e7c17648be` currently pinned by PR #30. Cherry-pick only that commit into the joint candidate, wire the capability API after Work delivers it, and rerun fixed-SHA Release/Traffic/Radar/Windows WPF/CCA1234 CI. Do not modify the Work branch.

4. **External acceptance gates remain open:** packaging and startup integration of the existing CSV base, missing ATCX-authored SIMULATION_ONLY ground/procedure/sector layers and internal review workflow are still pending; new external official aviation data procurement and third-party review service are out of scope by user decision; real Doubao + Windows microphone/speaker testing and 360 human-voice samples, MSFS 2020/2024 full-flight tests, authenticated true online multiplayer, clean Windows 10/11 client lifecycle, production signing and release approval remain unverified. No synthetic test, cross-compile or hosted runner result may be substituted for these.

**Control:** all feature PRs remain Draft; do not modify `main`, do not merge any PR, and do not mark these gates complete until fixed-SHA code review, actual CI, combined CSV-base and authored-missing-layer validation and relevant Windows/Doubao/MSFS simulator acceptance have been independently verified.

## Change log — 2026-12-15 (UTC+8), PR #34/#35

- 2026-12-15 (UTC+8): [Draft PR #34](https://github.com/lzsg158/ATCX/pull/34), `feature/dot-runtime-nav@82e81f7b5bd6700924a24a781e89764e76cda758` → `integration/dot-joint-acceptance`, branch delivery only. PR author reports SID/STAR/approach ordering, shared waypoint, mixed-data and runway-label conflict rejection; contradictory evidence withdrawn, manual report retained. Reported offline 142/142 focused, 1287/1287 full, 8 added cases, 7 pre-fix failures, Release cross-build zero warnings/errors; not independently recounted. [Push CI](https://github.com/lzsg158/ATCX/actions/runs/49461953971) and [PR CI](https://github.com/lzsg158/ATCX/actions/runs/49461957807) in progress; push Release build succeeded, full regression and Windows smoke not yet concluded. Independent lead review and live FMC/SimBrief/MSFS acceptance remain open.
- 2026-12-15 (UTC+8): [Draft PR #35](https://github.com/lzsg158/ATCX/pull/35), `feature/dot-runtime-ground@85968b89e9383a5ff7f9f7a88c8bbaa8d9197117` → `integration/dot-joint-acceptance`, branch delivery only. PR author reports rejection of routes/snapping crossing hold points or restricted areas, same-source runway association, holding-point and parking connectivity diagnostics, no CSV fallback or clearance authority; 159/159 focused, 29 added cases, not independently recounted. [Push CI](https://github.com/lzsg158/ATCX/actions/runs/49462016794) and [PR CI](https://github.com/lzsg158/ATCX/actions/runs/49462019648) in progress, setup executed, build/test/smoke conclusions pending. Default/third-party active scenery accuracy and live clearance chain remain open; lead independent review pending.
- New #34/#35 are open Drafts targeting the joint candidate, not merged; #30 remains `5e63b946`, #31/#32 confirmed merged only into candidate chain. Search returned 28 open Draft PRs and 2 merged, 34 branch names (pagination cursor returned, completeness not confirmed); Issues #12/#14/#16/#17/#21 open, no later non-PR issue in search. No new checkbox marks; production vertical source, automatic six-seat authority, PR #33 non-virtual frequency requirement, PR #22 supervised-only host and real voice remain blocking. Dot branch delivery; total-development lead independent review and CI follow-up; no new dispatch or merge approval. Historical PR heads and repository-wide latest Actions inventory not fully reverified.

## Current verification and Change log — 2026-12-15 (UTC+8), unified review candidate

- [PR #48](https://github.com/lzsg158/ATCX/pull/48), `feature/dot-unified-review@15a3d25dff6331d101f08eab0310fd46340d1eb2` → `integration/dot-joint-acceptance@5e63b946`, open Draft, not merged. Author reports reuse of non-workflow changes from #33–#47, stale telemetry/readback/instructor/runway-crossing invalidation, read-only source diagnostics, city-boundary importer and acceptance-record checker. Original PRs remain open; do not double-count or treat as merged. [Independent review](https://github.com/lzsg158/ATCX/pull/48#pullrequestreview-6345290006) at prior SHA cd18e889 records 1625/1625 full and 458/458 focused actual CI, but withholds approval. [Follow-up review](https://github.com/lzsg158/ATCX/pull/48#pullrequestreview-6345365121) retains runtime wiring blockers.
- Latest fixed SHA actual [push CI 49474883251](https://github.com/lzsg158/ATCX/actions/runs/49474883251): Release, full/focused regression, result validation, Python, city importer and Windows WPF offline smoke steps succeeded. [PR CI 49474889716](https://github.com/lzsg158/ATCX/actions/runs/49474889716): Restore, Release, full suite, installer policy and Windows DPAPI offline smoke succeeded; installer candidate skipped. Latest counts not independently recounted. No signed package or live acceptance. Roadmap [CI 49463201294](https://github.com/lzsg158/ATCX/actions/runs/49463201294) at c54a7ef9 actually built successfully but Test failed; cause not yet verified, not an unexecuted run.
- Repository inventory: 41 open Draft PRs, two merged (#31/#32 candidate chain only), 47 branches; main 6b53e416, canonical integration 53201cca, joint baseline 5e63b946 unchanged. Issues #12/#14/#16/#17/#21 open; no later non-PR issue returned. #1–#8 remain historical duplicate dependencies of #9. #40–#47 heads respectively 251b555f, 71baf639, 3d941832, ab82bac5, f07e4d48, f768bb45, 6e499e34, 0fd5bb22; their latest listed Actions runs 49464084441, 49464200404, 49464326641, 49465346945, 49465385431, 49465396610, 49465546585, 49465653944 report success, individual job steps not independently checked this round.
- Modules 1/2/3/4/5/6/8/9: unified candidate delivery only; no new checkboxes. Current priority is independent review of latest candidate and trusted runtime sources. Production six-seat authority remains absent (optional instructor host only); vertical telemetry registration exists but verticalPlanning defaults null, verified planning/procedure/aircraft/traffic sources remain missing. City boundaries shipped 0/720 per review; importer is not verified geography or real frequencies. Ground/scenery, navigation, traffic, real Doubao/Windows audio and MSFS 2024 gate-to-gate acceptance remain open. PR #22 scorer fix and supervised host historical evidence retained; production trusted host, canonical synchronization and live voice remain unverified. 78/147 checked, 69 open; no release approval. Lead owns independent review and evidence reconciliation; Dot existing delivery owner, Work existing traffic delivery only; no new dispatch or merge authorization. Historical entries above retained.
