# ATCX Radio Adapter Strategy

## Generic MSFS adapter

The core now includes `SimConnectGenericRadioAdapter`, which targets the documented SimConnect radio key events:

- COM1 standby: `COM_STBY_RADIO_SET_HZ`
- COM2 standby: `COM2_STBY_RADIO_SET_HZ`
- COM1 swap: `COM1_RADIO_SWAP`
- COM2 swap: `COM2_RADIO_SWAP`

The adapter expects a Windows SimConnect host to implement `ISimConnectRadioTransport`. Reads must provide decoded MHz values, radio availability and spacing mode. Writes are sent as Hz values. All SimConnect calls must be serialized by the host because the SDK client is not thread-safe.

## Compatibility guardrails

- Generic adapter writes only when the radio exists and the aircraft reports 25 kHz spacing.
- 8.33 kHz channels are intentionally rejected in this first implementation. A proper channel-label-to-carrier mapping and per-aircraft verification are required.
- Aircraft-specific adapters must override generic behaviour when the add-on uses custom RMP controls or L:vars.
- The orchestration service confirms writes by reading simulator state back. No write acknowledgement is inferred from dispatch alone.

## Not yet implemented

This commit does not include the native/managed SimConnect connection host, event registration, SimVar data definitions, connection lifecycle, or a Windows/MSFS 2024 runtime test. It is the tested adapter layer and transport contract only.
