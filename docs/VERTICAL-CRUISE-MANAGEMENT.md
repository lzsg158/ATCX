# Vertical Cruise Management · Phase 1

## Scope

Adds a cruise-altitude deviation monitor to the existing vertical management engine area. It compares fresh observed altitude only with an explicit current controller-cleared altitude.

## Safety and semantics

- Planned cruise altitude is not an ATC clearance and is never used as a substitute.
- Missing or invalid clearance produces `HoldCurrentClearance`.
- Stale or invalid position/altitude/tolerance produces `NeedsData`.
- Deviation is signed: positive means above the cleared altitude; negative means below.
- The default monitoring tolerance is 300 ft and can be configured up to 2,000 ft.
- This component is advisory only. It does not issue clearances, control aircraft, or advance the flight phase state machine.

## Validation

Unit tests cover on-target tolerance, above/below deviations, absent clearance, stale/invalid data and custom tolerance. CI results must be recorded against the exact submitted commit.

## Remaining work

This phase does not claim automatic climb/cruise/descent phase transitions, aircraft-specific vertical profiles, real-weather integration or MSFS 2024 flight validation.
