# MSFS 2024 SimConnect Windows Host

## Official integration model

Microsoft documents managed SimConnect clients for .NET and recommends an out-of-process executable for stability. The managed assembly is installed in the GAC by the SimConnect SDK; a copy is used at compile time. SimConnect clients are not thread-safe, so all calls and dispatch processing must be serialized on one owning thread.

Official references:
- https://docs.flightsimulator.com/msfs2024/flighting/programming-apis/simconnect/simconnect-sdk/
- https://docs.flightsimulator.com/msfs2024/flighting/programming-apis/simconnect/programming-simconnect-clients-using-managed-code/
- https://docs.flightsimulator.com/msfs2024/flighting/programming-apis/simconnect/api-reference/events-and-data/simconnect_requestdataonsimobject/

## Current code boundary

The Core layer defines `ISimConnectRadioTransport`. A Windows host must implement it using the managed SimConnect SDK and provide:
- Connect/disconnect lifecycle and reconnect state.
- Message-window dispatch (managed SDK constructor takes an HWND and user message ID).
- SimVar definitions and periodic requests for COM active/standby frequencies, COM availability and spacing mode.
- Correct conversion from the SDK's returned COM frequency representation to MHz.
- Key-event mapping and transmission for COM standby set and COM swap.
- Read-back after writes; event dispatch alone is not proof that the aircraft accepted a change.

## SDK packaging

Do not assume `vendor/SimConnect/SimConnect.dll` is the managed MSFS 2024 assembly. Its version, architecture, assembly identity and redistribution terms have not yet been verified. The build should reference the managed assembly supplied by the installed MSFS 2024 SDK, and deployment must follow Microsoft's SDK licensing terms.

## Aircraft profiles

`AircraftRadioProfileRegistry` only enables aircraft-specific capabilities when a unique explicit title match exists. The initial registry is empty by design. Do not add PMDG/Fenix support claims until each adapter is verified with the relevant vendor aircraft and SDK/API permissions.


## Native connection host implementation (first slice)

Project: `src/ATCX.SimConnect.Windows`

- `SimConnectNativeClient` opens the native SimConnect client, serializes `SimConnect_CallDispatch` on one worker, and closes the handle on shutdown.
- The WPF client now has a “连接 MSFS 2024” action that starts this connection host and displays its state.
- The project is x64 and copies `$(MSFS2024_SDK)\\SimConnect SDK\\lib\\SimConnect.dll` only when the official SDK environment variable points to an existing file. Alternatively set `ATCX_SIMCONNECT_DLL` to the native runtime DLL path.
- The previously copied `vendor/SimConnect/SimConnect.dll` is not silently treated as official; verify its SDK provenance before using it.

## Remaining before live radio telemetry

- Implement SimConnect data definitions and request/receive parsing for aircraft title and COM values.
- Register and send the COM standby/swap client events.
- Decode and verify the actual COM frequency representation and channel spacing.
- Run the Windows x64 application against a running MSFS 2024 session. CI compilation alone cannot validate native DLL loading or simulator connection.


## Periodic flight and radio telemetry (first implementation)

The native host now registers a single periodic SimObject data definition (one update per simulation second) for:
- Position: `PLANE LATITUDE`, `PLANE LONGITUDE`
- Flight state: `PLANE ALTITUDE`, `AIRSPEED INDICATED`, `PLANE HEADING DEGREES TRUE`, `VERTICAL SPEED`
- COM1/COM2 active and standby frequencies, availability and spacing mode.

It requests data for `SIMCONNECT_OBJECT_ID_USER` and parses `SIMCONNECT_RECV_ID_SIMOBJECT_DATA` using the documented base-header + SimObject-data layout. Values are exposed through the `TelemetryUpdated` event.

Important limits:
- This is read-only telemetry. It does not yet dispatch COM key events or write to any aircraft.
- Frequency values are requested as MHz FLOAT64 and must be checked against actual MSFS 2024 runtime values; if the SDK reports a different representation, the decoder must be corrected before enabling tuning.
- A successful CI build does not verify native ABI, DLL compatibility, SimVar names/units or runtime packet layout. Windows/MSFS 2024 integration testing is still required.

## Nearby AI aircraft traffic snapshots (2026-12-13)

The native host now also registers a second data definition for nearby aircraft and periodically calls `SimConnect_RequestDataOnSimObjectType` with `SIMCONNECT_SIMOBJECT_TYPE_AIRCRAFT` and a 200,000 metre radius (the documented maximum). Each one-shot query returns object snapshots; the host reads object ID, latitude, longitude, altitude, ground velocity, true heading and fixed-width `ATC ID` (`STRING32`). The result is exposed as `TrafficUpdated` and converted into `AccRadarTrack` entries for the radar.

Implementation notes:
- The traffic request is a one-shot object-type query repeated by the host every two seconds, not a periodic per-object data subscription.
- Old object snapshots expire after six seconds so departed/despawned targets do not remain indefinitely.
- Missing ATC IDs fall back to a stable `AI-{objectId}` label.
- AI targets use ground speed; the user-aircraft panel continues to use indicated airspeed. These are intentionally kept as separate values.
- `SIMCONNECT_DATATYPE_STRING32` is fixed-width; strings/structures use `NULL` as the units argument.
- This stage is for simulator AI aircraft discoverable by SimConnect. It does not claim online multiplayer player coverage. Microsoft documents multiplayer-specific restrictions around subscriptions to AI object IDs; a separate multiplayer traffic strategy and MSFS 2024 runtime verification are still required.
- Native DLL ABI, packet layout, SimVar availability and real simulator behaviour are not proven by Linux CI. Test with MSFS 2024 on Windows x64 before calling this feature production-ready.

Official MSFS 2024 references:
- https://docs.flightsimulator.com/msfs2024/flighting/programming-apis/simconnect/api-reference/events-and-data/simconnect_requestdataonsimobjecttype/
- https://docs.flightsimulator.com/msfs2024/flighting/programming-apis/simconnect/api-reference/structures-and-enumerations/simconnect_recv_simobject_data/
- https://docs.flightsimulator.com/msfs2024/flighting/programming-apis/simconnect/api-reference/structures-and-enumerations/simconnect_datatype/
- https://docs.flightsimulator.com/msfs2024/retail/programming-apis/simconnect/api-reference/events-and-data/simconnect_addtodatadefinition/


`SIMCONNECT_RECV_ID_SIMOBJECT_DATA_BYTYPE` is handled separately from the normal user-aircraft `SIMCONNECT_RECV_ID_SIMOBJECT_DATA` message (the enum values are 9 and 8 respectively). This distinction is required for `RequestDataOnSimObjectType` replies.
