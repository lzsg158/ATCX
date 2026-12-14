# Airport Ground Guidance Pro

## Scope

Independent simulator-ground-guidance subsystem. It does not implement ATC Ground/Tower decision logic and does not issue taxi, runway-crossing, line-up, or takeoff clearances. It consumes an airport ground dataset, an explicit route, and timestamped aircraft telemetry.

## Initial core

- Typed airport features: runway, taxiway, apron, terminal, stand, hold-short point, restricted area.
- Dataset provenance: version, source name/URI, publication/import timestamps, expiry, trust level.
- Fail-closed checks for airport mismatch, dataset-version mismatch, expired data, invalid geometry, invalid/stale aircraft telemetry.
- Stepwise turn instruction with target, distance, bearing, left/right/continue action, bilingual text, route progress.
- Hold-short proximity and route-end hold-short advisories; when the aircraft reaches the route's hold-short node (within 25 m), the next instruction changes to an explicit bilingual STOP / HOLD SHORT instruction. If stationary on-ground at that point, movement state becomes Holding. This is a simulator advisory only and never a runway clearance.
- Restricted polygon occupancy alert.
- Explicit unverified-data warning. Synthetic or imported-but-unverified data is never represented as official airport geometry.

## Data trust policy

1. `SyntheticTraining`: test fixtures and explicitly synthetic maps only.
2. `ImportedUnverified`: imported data awaiting source/geometry review.
3. `VerifiedOfficial`: only after an operator records a traceable official AIP/airport source and validation. Expiry is mandatory for operational trust.
4. Missing, expired, mismatched, or stale data disables guidance rather than silently falling back to invented geometry.

The WPF map window now renders explicitly supplied airport geometry, route arrows, the live own-aircraft symbol and a bounded ground-track trail. The main window reuses the existing SimConnect client and forwards its timestamped position, true heading, on-ground state and ground speed to the map. When airport geometry is absent, the map displays only the real aircraft position/track and an explicit no-airport-geometry notice; it does not fabricate a basemap.

A topology-based shortest-path planner is also present. It accepts only explicit taxiway graph nodes/edges whose taxiway identifiers exist in the supplied airport dataset, rejects airport/version mismatches and excessive start/destination snapping, and preserves hold-short nodes. The planner does not generate airport geometry or topology from airport reference points.

A GeoJSON FeatureCollection importer is now available for explicitly supplied Point, LineString and Polygon features (runways, taxiways, aprons, terminals, stands, hold-short points and restricted areas). It validates WGS84 coordinates, feature identifiers and required provenance. Every imported dataset is forcibly labelled `ImportedUnverified`; the importer cannot self-certify a source as official. Unsupported geometry is rejected instead of flattened or guessed.

The WPF map does not yet expose an operator import workflow, and the importer has not been populated with verified AIP/airport ground geometry. Real airport coverage remains outstanding.

## Integration contract

- SimConnect telemetry source: existing ATCX SimConnectNativeClient. The desktop main window forwards latitude/longitude, true heading, ground speed, on-ground state and UTC observation time to AirportGroundMapWindow. No second SimConnect client is created.
- Ground/Tower: publish guidance and safety advisories as read-only UI events. Controller-issued route/hold-short state remains authoritative; the guidance module cannot originate clearances.
- Regions: dataset metadata can identify mainland China, Hong Kong, Macau, and Taiwan through the existing airport directory. Each airport needs its own verified ground geometry.

## Validation

Unit tests cover route guidance, expiry, version mismatch, stale telemetry, trust warnings (including missing expiry), hold-short approach/stop behavior, restricted-area detection, shortest-path planning/rejection cases, and GeoJSON geometry/provenance validation. Windows CI builds the full solution and runs the test suite. MSFS live visual validation and official AIP ground-data validation remain outstanding.
