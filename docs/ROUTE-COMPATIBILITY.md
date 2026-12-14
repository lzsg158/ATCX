# Route compatibility diagnostics

## Purpose

Compare an imported flight-plan navlog with a read-only aircraft/FMS route snapshot. The result is diagnostic evidence only. It does not edit the FMS, synthesize missing fixes, validate navigation coordinates, authorize a SID/STAR, or issue an ATC clearance.

## Result states

- `Unavailable`: either input is absent/empty or the imported plan is invalid.
- `Matching`: normalized ordered fix sequences are identical.
- `PartialMatch`: at least one fix is shared but there are missing/unexpected fixes, or the same fix set is in a different order.
- `Mismatch`: both lists exist but share no fix identifiers.

Fix identifiers are trimmed and upper-cased. Hyphens remain significant. Unsupported characters or gaps prevent a full comparison. Sequence order and duplicate occurrences are retained; duplicates are not silently collapsed. Missing/unexpected diagnostic lists contain distinct identifiers.

## Integration

Call `RouteCompatibility.Compare(importResult, aircraftFixes)` after importing a plan and obtaining a read-only aircraft route snapshot. The importer must be valid. An empty navlog or missing aircraft route yields `Unavailable`, never a false match.

## Safety and limitations

Identifier equality is not proof of geographic identity: identical identifiers can be reused in different regions or refer to different navigation database records. Use NavigationReview for coordinate, region, facility, discontinuity, runway and procedure label checks. Procedure leg semantics, airway constraints and database content still need independent validation. Do not auto-correct or clear a route from this result. A human/validated navigation database must resolve ambiguous or mismatched routes.

## Tests

`RouteCompatibilityTests` covers normalized exact matches, missing and unexpected fixes, order differences, no shared fixes, unavailable evidence and duplicate preservation. CI result is recorded in `DEVELOPMENT_STATUS.md` after the run completes.

## Structured coordinate evidence (phase 13 continuation)

The SimBrief importer now additionally exposes optional `FixEvidence` records from JSON/XML navlog entries. It recognizes `pos_lat` / `pos_long` and common `lat` / `lon` aliases, plus optional `region`, `country_code`, `type`, and `facility_type`. Coordinates are parsed invariant-culture; invalid or absent values remain null and are never coerced to zero. Existing `FixIdents` and importer behavior remain available for legacy consumers.

`RouteIdentityCompatibility.Compare(importedPlan, aircraftFixes)` compares ordered structured fix snapshots using identifier and coordinate distance, with optional region/facility-type conflict checks. A full match is only reported when both lists have equal length and every corresponding pair is verified within the configured coordinate tolerance. Missing coordinates yield Unavailable/ambiguous evidence, and differing coordinates yield a non-match. The comparison is diagnostic only.

The aircraft-side `RouteFixEvidence` must come from a real, documented adapter or a trusted navigation database. The current generic adapter framework does not itself provide PMDG/Fenix/FBW coordinates. No live FMS or AIRAC dataset has been connected by this change.
