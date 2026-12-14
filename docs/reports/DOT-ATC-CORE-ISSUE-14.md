# ATCX Issue #14 — ATC Core review handoff

**Scope:** MSFS simulator training only. The development branch starts at integrated PR #9 head `211939545ea26460f90489cf534e50602d6fa33c`. This work neither updates `main` nor merges a pull request or writes to the master-roadmap branch. See [Issue #14](https://github.com/lzsg158/ATCX/issues/14) for per-item commit and CI evidence; only the project lead marks the master checklist.

## Boundaries

- Text, speech, flight plans and hypothetical traffic cannot authorize a clearance. The desktop training window retains non-operational responses. Structured controller inputs and verified synthetic inputs drive the offline lifecycle.
- Simulator telemetry loss is not automatically a radio/text outage. Preserve aircraft-source isolation and continue prompting for pilot reports if observation data are missing.
- Runway occupancy, runway identity, weather and traffic evidence are explicit simulation inputs. Do not infer a clear runway from the absence of targets or treat a sequencing advisory as permission to cross, take off, or land.
- ACC reviews and arrival order are not instructions. Only consume newly checked observations in the appropriate phase; preserve controller ownership until the structured transfer commits.
- No MSFS 2020/2024 session, real traffic feed, real aircraft navigation database, live radio, or operational runway data was validated by these tests. Windows smoke refers to control events run offline on GitHub Actions.

## Local reproduction

Run `dotnet restore ATCX.sln`, `dotnet build ATCX.sln -c Release --no-restore`, and `dotnet test ATCX.sln -c Release --no-build` using .NET 8. On Windows, run `dotnet run --project tests/ATCX.Desktop.Smoke -c Release` for the offline WPF smoke test. Nothing here requires installing MSFS or supplying a credential.

## Inputs to connect before simulator acceptance

| Boundary | What the host must supply |
| --- | --- |
| Flight and communications | A verified ownship frame, explicit simulator milestones tied to that exact frame, and communication-link state independent from telemetry. For reports without those inputs, continue the training transcript and periodic check-ins. |
| Clearance | A trusted simulation controller must issue typed instructions, confirm exact structured readbacks, and complete or cancel the same instruction. A displayed heading, queue slot, intent, matched AIRAC label, or AI transcript is not an authority. |
| Tower | A shared `RunwaySafetyGate` backed by a verified and recent airport/runway-specific occupancy, traffic and weather snapshot. Withdraw data on failure. Nonreciprocal intersecting strips need provider conflict evidence. |
| ACC | A configured simulated sector directory and an explicitly paired simulator ownship track. Sector receiver acceptance and transfer completion are separate actions. Missing or ambiguous coverage keeps the existing contact, without assigning a new sector. |
| Approach | Complete airport-scoped arrivals with a stable track ID, approach stream and threshold ETA, and verified runway evidence. No straight-line ETA or assigned runway is inferred from nearby objects. |
| Conflict advice | The result is a geometric training review, not a heading clearance. Independently check route, terrain, aircraft performance, traffic coverage, controller authority and readback. |

These interfaces do not redevelop or silently depend on the feature branches for Vertical, Voice, Ground, or Traffic. An offline scenario uses explicitly supplied synthetic inputs rather than simulating real traffic coverage or navigator compatibility. CCA1234 (ZBAD–ZSJN, A320) exercises 12 phases and six seats with matching old labels, mixed cycle labels, malformed or absent plans, telemetry dropout/recovery and a missed approach.

## Per-item evidence

| Item | Scope | Targeted tests | Commit | GitHub Actions | Issue evidence |
| --- | --- | --- | --- | --- | --- |
| P0.1 | 六席位许可生命周期 | 24/24 | [74a92e6](https://github.com/lzsg158/ATCX/commit/74a92e6731738393cdf7dc99083cd7022dde6ef2) | [Passed](https://github.com/lzsg158/ATCX/actions/runs/49310544854) | [Details](https://github.com/lzsg158/ATCX/issues/14#issuecomment-7702590617) |
| P0.2 | 移交规则与管制权转移 | 6/6 | [8d73d4c](https://github.com/lzsg158/ATCX/commit/8d73d4cabbae28915c1db8dd9c505fa7a5258da8) | [Passed](https://github.com/lzsg158/ATCX/actions/runs/49310657231) | [Details](https://github.com/lzsg158/ATCX/issues/14#issuecomment-7702603244) |
| P0.3 | 漏听、迟到复诵、拒绝与通信恢复 | 9/9 | [e01d54b](https://github.com/lzsg158/ATCX/commit/e01d54bbdd00216d61f3d96f2a3aed497b7ab788) | [Passed](https://github.com/lzsg158/ATCX/actions/runs/49311064451) | [Details](https://github.com/lzsg158/ATCX/issues/14#issuecomment-7702654640) |
| P0.4 | 跑道占用／穿越／起飞／落地门控 | 24/24，另有 7/7 席位移交回归 | [bb9bcea](https://github.com/lzsg158/ATCX/commit/bb9bcea8a04eb7c50e47bb7bb47050292b5f09d0) | [Passed](https://github.com/lzsg158/ATCX/actions/runs/49311092226) | [Details](https://github.com/lzsg158/ATCX/issues/14#issuecomment-7702670904) |
| P0.5 | CCA1234 全航班连续性 | 15/15（12 项连续性、2 项跑道联调、1 项迟到回归） | [9f63046](https://github.com/lzsg158/ATCX/commit/9f63046a3dc833350d4fe01d260fdb43687c5db0) | [Passed](https://github.com/lzsg158/ATCX/actions/runs/49311450304) | [Details](https://github.com/lzsg158/ATCX/issues/14#issuecomment-7702719109) |
| P1.1 | 扇区归属、边界及跨扇区移交 | 9/9 | [6281045](https://github.com/lzsg158/ATCX/commit/6281045fb6f43a951f67434994e5fe13b8b9e5f8) | [Passed](https://github.com/lzsg158/ATCX/actions/runs/49311460857) | [Details](https://github.com/lzsg158/ATCX/issues/14#issuecomment-7702720547) |
| P1.2 | 进近、间隔与跑道排序 | 7/7 | [79990d1](https://github.com/lzsg158/ATCX/commit/79990d1e19e331cd3f26d93d5fecefadeb50efd3) | [Passed](https://github.com/lzsg158/ATCX/actions/runs/49311469222) | [Details](https://github.com/lzsg158/ATCX/issues/14#issuecomment-7702725897) |
| P1.3 | 复飞重新排序 | 7/7 | [3bc60e6](https://github.com/lzsg158/ATCX/commit/3bc60e6f2e091438f4309b898c9895be2ee8f730) | [Failed before test evidence](https://github.com/lzsg158/ATCX/actions/runs/49311690279) | [Details](https://github.com/lzsg158/ATCX/issues/14#issuecomment-7702794294) |
| P1.4 | Departure→ACC→Approach 联动 | 7/7 | [6c6914a](https://github.com/lzsg158/ATCX/commit/6c6914abd7dd23846df92233847bb037ed8e355c) | [Failed before test evidence](https://github.com/lzsg158/ATCX/actions/runs/49311979768) | [Details](https://github.com/lzsg158/ATCX/issues/14#issuecomment-7702794798) |
| P1.5 | 交通冲突建议与验证 | 13/13 | [96e0cee](https://github.com/lzsg158/ATCX/commit/96e0ceefdac102a7d83294e488dfc5e741f78a12) | [Failed before test evidence](https://github.com/lzsg158/ATCX/actions/runs/49311989497) | [Details](https://github.com/lzsg158/ATCX/issues/14#issuecomment-7702795337) |

The later GitHub Actions runs reported failure without runner steps or persisted test logs, including a retry for P1.3. A green build/test in the Dot cloud is local evidence for the staged source, not a substitute for a completed Actions run or a Windows WPF runtime test.

## Final cloud regression

- .NET 8 Release: **437 passed, 0 failed, 0 skipped; 0 compiler warnings and errors.**
- The Windows WPF smoke project cross-compiles. It was not executed on Windows at final head in this environment.
- The final integration hardening adds 3 reconnect regressions: reset the milestone sequence only for a bound source generation, reject delayed observations after source A→B→A and reject observations from another cockpit session. A milestone provider must pass the snapshot captured through the current flight mailbox, not reconstruct a flight sample from a string or stale replay.
- The desktop session stops the combined flight communication workflow on close and does not play a lost-communications text notice as audio.
