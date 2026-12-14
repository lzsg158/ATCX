# Airport Ground Guidance Pro — Phase Handoff Report

**Report date:** 2026-12-14  
**Repository:** https://github.com/lzsg158/ATCX  
**Working branch:** `feature/airport-ground-guidance-pro`  
**PR:** #10, base `feature/flight-continuity` (Draft; not merged)

## Executive status

The independent ground-guidance foundation is implemented and its Windows CI has passed on the previous baseline (223/223 tests). This phase now also adds an explicit STOP / HOLD SHORT instruction when the aircraft reaches a route holding-point node. The latest CI for that final safety change is being checked.

This is **not yet a complete operational airport ground-navigation release**. The current code provides the core model, renderer, route planner, telemetry feed and an unverified GeoJSON ingestion API. It does not yet have a complete operator data-management workflow, verified airport datasets, or the Ground/Tower event contract needed to consume controller-assigned routes and live runway occupancy.

## Implemented

1. **Ground data model**
   - Runway, taxiway, apron, terminal, stand, hold-short point and restricted-area features.
   - Provenance fields for version, source, publication/import time, expiry and trust level.
   - Operational trust requires VerifiedOfficial trust and a non-expired explicit expiry time.

2. **GeoJSON import API**
   - Imports explicit FeatureCollection Point, LineString and Polygon geometries.
   - Validates ICAO, required provenance, unique feature IDs, coordinate ranges and expiry ordering.
   - Rejects unsupported geometry rather than silently flattening it.
   - Every import is forced to ImportedUnverified; it cannot self-certify official status.

3. **Taxiway graph planner**
   - Dijkstra shortest path over explicitly supplied nodes and edges.
   - Checks airport and dataset version, node IDs/coordinates, known taxiway identifiers, connectivity and maximum snap distance.
   - Preserves hold-short node metadata.
   - Does not invent taxiway geometry or graph connectivity.

4. **Guidance and safety advisories**
   - Bilingual turn-by-turn instructions, distance/bearing and route progress.
   - Stale telemetry, expired data, airport/version mismatch and invalid route checks fail closed.
   - Hold-short proximity advisory.
   - At the route hold-short node (within 25 m), explicit bilingual STOP / HOLD SHORT replaces the continue instruction; stationary aircraft is marked Holding.
   - Restricted-area occupancy alert.
   - This is simulator guidance only; it does not issue taxi or runway clearances.

5. **Desktop and SimConnect**
   - WPF map renders only explicitly supplied airport geometry, route arrows, own-aircraft symbol and a bounded ground track.
   - MainWindow reuses the existing SimConnectNativeClient and forwards own-aircraft latitude/longitude, true heading, ground speed, on-ground state and UTC timestamp.
   - When airport geometry is absent, only live position/track is shown; no synthetic airport basemap is drawn.

6. **Quality controls**
   - Dedicated Windows .NET 8 CI workflow.
   - Unit coverage for guidance, trust/expiry, GeoJSON validation, taxiway shortest-path planning and rejection cases, plus hold-short stop behavior.

## Explicitly not complete / blockers

- No verified AIP or airport-operator ground geometry has been imported for mainland China, Hong Kong, Macau or Taiwan.
- No operator-facing WPF import/review/version activation/rollback/expiry-management workflow yet; only the core GeoJSON importer API exists.
- The GeoJSON importer does not itself create or validate a taxiway graph. The graph currently has to be supplied separately as explicit source-derived nodes and edges.
- No formal interface/event subscription to ATCX Ground for controller-assigned taxi routes or to Tower for runway occupancy/hold-short state.
- The map's public scene configuration API exists, but MainWindow currently only feeds aircraft telemetry; a live dataset/route provider is not yet wired to the window.
- No MSFS 2020/2024 on-device visual validation has been performed in this development environment.

## Safety boundary

Until official geometry and topology are source-verified and the Ground/Tower interfaces are integrated, all imported maps must remain unverified/training-only. A route or hold-short marker in this module is never an ATC clearance. The system must not infer runway crossing permission or remove a hold-short restriction based on aircraft movement alone.

## Next integration gates

1. Agree the Ground/Tower read-only event contract with the main ATCX integration owner.
2. Define and review a versioned GeoJSON + taxiway-topology interchange schema.
3. Add operator import/review/activation/rollback UI and provenance audit trail.
4. Populate and independently validate airport ground geometry/topology in staged airport batches.
5. Wire active controller route, runway occupancy and hold-short state into the map.
6. Validate with MSFS 2020 and 2024, including disconnect/stale-data/airport-change cases.
7. Obtain review and merge approval; do not merge to `main` from this feature branch.

## Branch discipline

This work remains on `feature/airport-ground-guidance-pro`, based on `feature/flight-continuity`. No changes were made to `main`, and no other feature branch was merged.
