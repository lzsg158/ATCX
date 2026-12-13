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
