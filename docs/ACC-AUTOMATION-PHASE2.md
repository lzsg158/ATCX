# ACC Automation Phase 2

## Scope
This phase adds persistent conflict lifecycle handling, four-level training alerts, smoothed turn-rate estimation, controller-reviewed handoff workflow, and non-executing control review prompts to the ACC radar.

## Implemented
- Conflict identity is based on a normalized callsign pair so the same encounter can be tracked across snapshots.
- Conflict events expose New, Active, Escalated, Deescalated and Cleared phases.
- A conflict is cleared only after two consecutive snapshots without that pair, reducing flicker from a single missed traffic update.
- Alert levels are Information, Caution, Warning and Emergency. Caution/Warning use the configured CPA thresholds; Information uses an outer envelope up to 1.5x the configured horizontal and vertical thresholds. Emergency is a stricter high-severity subset based on CPA/TCPA. These are training heuristics, not certified minima.
- Conflict lifecycle state retains first-seen and last-seen UTC timestamps and elapsed duration.
- Turn-rate estimation is per TrackId, wraps correctly across north, uses exponential smoothing, ignores out-of-order samples, resets after long data gaps and rejects implausible heading jumps.
- Handoff workflow tracks Pending -> Accepted -> Completed, with Pending -> Rejected as an alternative. Completion cannot occur before acceptance; terminal transitions cannot be repeated.
- Radar UI displays counts for the four alert severities, pending handoff targets, review prompts and buttons for accept/complete/reject. Handoff action requires entering the aircraft callsign.
- Control advice presents review categories (speed, heading/vector, altitude, continue monitoring). It is deliberately advisory and requires controller approval; no aircraft control or radio transmission is issued.

## Safety and operational limitations
- Alert thresholds are configurable training thresholds, not published separation minima or certified safety criteria.
- The alert classifier is a training heuristic based on CPA/TCPA estimates and does not include uncertainty bounds, surveillance quality, wake turbulence, airspace rules, pilot response or all operational constraints.
- Turn-rate extrapolation assumes a short-term constant smoothed turn rate; it is not a flight-dynamics model and does not model wind, bank limits or aircraft performance.
- Handoff status is a local workflow record only. It does not transfer control between real ATC units, tune COM radios, send voice calls or issue clearances.
- Online multiplayer traffic is not integrated by this phase.
- MSFS 2024 native SimConnect behaviour and WPF runtime interaction still require Windows x64 simulator acceptance testing.

## Tests
AccAutomationLifecycleTests covers conflict identity and clear hysteresis, escalation/de-escalation, controller review options, handoff transition rules, radar integration, heading wraparound, smoothing, timestamp ordering, long gaps and outlier cleanup.
