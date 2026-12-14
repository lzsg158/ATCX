# Route compatibility diagnostics

## Purpose

Compare an imported flight-plan navlog with a read-only aircraft/FMS route snapshot. The result is diagnostic evidence only. It does not edit the FMS, synthesize missing fixes, validate navigation coordinates, authorize a SID/STAR, or issue an ATC clearance.

## Result states

- `Unavailable`: either input is absent/empty or the imported plan is invalid.
- `Matching`: normalized ordered fix sequences are identical.
- `PartialMatch`: at least one fix is shared but there are missing/unexpected fixes, or the same fix set is in a different order.
- `Mismatch`: both lists exist but share no fix identifiers.

Fix identifiers are trimmed, upper-cased and stripped of punctuation/whitespace for comparison. Sequence order and duplicate occurrences are retained; duplicates are not silently collapsed. Missing/unexpected diagnostic lists contain distinct identifiers.

## Integration

Call `RouteCompatibility.Compare(importResult, aircraftFixes)` after importing a plan and obtaining a read-only aircraft route snapshot. The importer must be valid. An empty navlog or missing aircraft route yields `Unavailable`, never a false match.

## Safety and limitations

Identifier equality is not proof of geographic identity: identical identifiers can be reused in different regions or refer to different navigation database records. This first stage does not compare coordinates, region, facility type, procedure leg semantics, discontinuities, airway constraints, runway assignments, or AIRAC dataset content. Do not auto-correct or clear a route from this result. A human/validated navigation database must resolve ambiguous or mismatched routes.

## Tests

`RouteCompatibilityTests` covers normalized exact matches, missing and unexpected fixes, order differences, no shared fixes, unavailable evidence and duplicate preservation. CI result is recorded in `DEVELOPMENT_STATUS.md` after the run completes.
