# ATCX Callsign Engine

## What it does

`ATCX.Core.Radio.CallsignEngine` converts the flight-plan callsign into separate Chinese-Mandarin and ICAO-style English speech strings.

Examples:
- `CCA981` -> `国航九八幺` / `AIR CHINA Niner Ait Wun`
- `CES5123` -> `东航五幺两三` / `CHINA EASTERN Fife Wun Too Tree`
- `N123AB` -> unknown registration is spelled with the ICAO phonetic alphabet, not guessed as an airline.

## Safety and data quality

- The airline designator is interpreted only when its first three characters are present in the local directory and the remaining suffix is numeric.
- Unknown identifiers are spelled with the ICAO phonetic alphabet. The engine never guesses a company name.
- Callsign abbreviation is intentionally not automatic. A controller/phraseology layer must explicitly authorize an abbreviated callsign after the applicable initial-contact/readback rules.
- The initial local directory is a curated starter list, not a complete live ICAO registry. Airline designators and telephony designators can change; production builds need a versioned directory update process.
- Chinese digit pronunciation is configurable policy. Current Mandarin radio style uses 幺、两、洞、拐 forms where appropriate.
- TTS output should receive the formatted speech string, while UI and logs retain the original raw callsign.

## Current directory source

The initial airline telephony values were checked against the FAA's published ICAO company three-letter and telephony designator table, which reproduces the assigned telephony designator separately from the 3-letter code:
- https://www.faa.gov/air_traffic/publications/atpubs/cnt_html/chap3_section_1.html
- https://www.faa.gov/air_traffic/publications/atpubs/cnt_html/chap3_section_3.html

ICAO explains that a three-letter designator identifies the operator and the telephony designator is used as part of the aircraft radiotelephony callsign:
- https://www.icao.int/operational-safety/Designators-and-indicators

## Integration

Call `Pronounce(rawCallsign)` when parsing the aircraft's flight-plan/SimConnect title and retain the returned `CallsignPronunciation` object. Use `GetSpeechText(rawCallsign, CallsignLanguage)` when generating TTS content for a specific language/seat. Do not replace the raw callsign in flight data, labels or logs.

## Not yet done

- Complete ICAO 3LD/telephony database import and periodic updates.
- Airline alias and regional callsign overrides.
- Callsign similarity/conflict detection.
- Phraseology-aware abbreviated callsign state machine.
- Automatic integration into the live ATC speech generation pipeline.
- Real Seed-TTS 2.0 listening validation for all pronunciation strings.
