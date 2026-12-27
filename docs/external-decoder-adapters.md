# External Decoder Adapters

Sprint 7 adds starter adapter paths for mature external decoders. These paths preserve the distinction between supervised external processes and imported decoded-data feeds while normalizing accepted records through AeroHub's message pipeline.

## Implemented Import Sources

| Import ID | Source App | Transport | Fixture | Purpose |
|---|---|---|---|---|
| `sample-dumphfdl-json` | `dumphfdl` | HFDL | `fixtures/imports/hfdl/sample-dumphfdl.ndjson` | HFDL ACARS plus ADS-C placeholder validation |
| `sample-dumpvdl2-json` | `dumpvdl2` | VDL2 | `fixtures/imports/vdl2/sample-dumpvdl2.ndjson` | VDL2 ACARS plus CPDLC placeholder validation |
| `sample-acarsdec-json` | `acarsdec` | VHF ACARS | `fixtures/imports/acars/sample-acarsdec.ndjson` | acarsdec's own JSON output (not the normalized record shape), read through `AcarsdecJsonAdapter`; a saved acarsdec JSON log can be uploaded as-is |

ACARS payloads route through `AcarsMessageParser`. ADS-C and CPDLC payloads are preserved as normalized placeholder messages with an `EXTERNAL_PAYLOAD_PLACEHOLDER` warning until structured application parsers are implemented.

## Launched Decoders

`acarsdec`, `dumphfdl` and `dumpvdl2` run as real child processes (`ExternalDecoderProcessManager`):

- The executable is a name looked up on PATH or a full path, and its file name must match the decoder ID, so the endpoint can't launch an arbitrary program.
- The operator supplies the decoder's own arguments (device and frequencies). AeroHub appends `--output decoded:json:file:path=-`.
- For acarsdec (plain VHF ACARS, 129–137 MHz), AeroHub appends the 4.x option `--output json:file:path=-`, unless the arguments already write JSON to stdout: `-o 4` (acarsdec 3.x), `--output json:file` or `--output json:file:path=-`. Example arguments for the local channels: `--rtlsdr 0 -g 40 136.650 136.800 136.975` (4.x) or `-o 4 -r 0 -g 40 136.650 136.800 136.975` (3.x). The frequencies must fit in the dongle's bandwidth (about 2 MHz).
- acarsdec lines go through `AcarsdecJsonAdapter`: `label` and `text` become the payload, and the label is also passed to the ACARS parser, which trusts it, so labels such as `_d` and `_DEL` (acarsdec's `_` plus DEL, spelled out) are recognized, `tail` (leading dots removed, as 3.x keeps them) the aircraft, `msgno` the message reference, `freq` (MHz) the frequency, `timestamp` (Unix seconds) the original time and `station_id` the station. A numeric `block_id` is a downlink (air-to-ground), a letter an uplink. `ack` is recorded as `NAK` or `ACK {block}`. acarsdec only prints messages whose CRC passed, so every message is valid. Route lines (`routejson` / `-o 5`) are counted as frames without a message. The block ID is part of the duplicate key, so a retransmitted block is dropped but a repeated uplink (which has no message number) is kept. Uploaded acarsdec logs allow lines up to 64 KB, as the live decoder does, since libacars can embed large decoded payloads; other imports keep the 4 KB limit.
- dumphfdl/dumpvdl2 lines go through `DumpDecoderJsonAdapter`, which finds the libacars `acars` object (`hfdl.lpdu.hfnpdu.acars` or `vdl2.avlc.acars`). Its label and text become the payload, `reg` (or the aircraft's ICAO/AVLC address) the aircraft, `freq` the frequency and `t` the timestamp. `err` or a failed `crc_ok` marks the record invalid.
- The record then goes through `ExternalDecoderImportMapper`, as the sample imports do, with a bounded duplicate window of the last 500 payloads and raw references `{processId}:stdout:{line}`.
- Frames with no ACARS (squitters, link management) are counted, not published. Non-JSON output is reported on the 1st, 10th, 100th... line.
- The first 20 stderr lines become `EXTERNAL_DECODER_STDERR` diagnostics, and the last one is quoted when the process exits.
- A decoder that exits on its own is restarted after 2, 4 and 8 seconds, then marked `Failed`; a run of a minute or more resets the count.
- Executable, arguments and whether it was running are saved in settings (`externalDecoders`), so a running decoder starts again with AeroHub.

## Live Input from Other Programs

A program that decodes for itself, and isn't launched by AeroHub, can post its ACARS messages and aircraft positions to `POST /api/live/decoders` every few seconds (see [api-contract.md](api-contract.md)). Decoder Test does so when *Send aircraft to AeroHub* is on in its Receiver pane. AeroHub needs no setting for it. Tracks from it name the report and link as their source, such as "ADS-C over HFDL"; "Approximate VDL2 link over VDL2" is right only to a tenth of a degree.

## Process Supervision

Process state is tracked for:

- `acarsdec`
- `dumphfdl`
- `dumpvdl2`
- `dump1090`

Process snapshots preserve:

- process ID and display name
- executable name
- state
- detected version when startup validation succeeds
- restart count and restart limit
- start/stop timestamps
- last error

## Simulated Failure Scenarios

The API still supports simulated process states, for `dump1090` (which AeroHub connects to over the network rather than launching) and for decoders that aren't running, so the UI and tests can exercise diagnostics without the binaries installed.

- `start`: startup/version validation succeeds.
- `crash`: process exits unexpectedly and remains eligible for restart.
- `timeout`: no decoder output arrives before timeout.
- `malformed-output`: stdout/stderr output fails the adapter contract.
- `restart-limit`: restart limit is reached and the process is marked failed.

## API and Events

- `GET /api/external-decoders`
- `GET /api/external-decoders/diagnostics?limit=50`
- `POST /api/external-decoders/{processId}/simulate/{scenario}`
- SignalR `external.snapshot`
- SignalR `external.updated`
- SignalR `external.diagnostic.snapshot`
- SignalR `external.diagnostic`

## Reliability Notes

1. External decoder output is an interoperability boundary, not implementation code to copy.
2. Failed link-validation records are quarantined before normalization.
3. Malformed external records are diagnostics, not app crashes.
4. Real process hosting should keep version detection, stdout/stderr contracts, timeout handling, restart policy, crash-loop protection, and captured logs.
5. HFDL and VDL2 transport metadata stays attached to the normalized message provenance.

## dump1090 (ADS-B) Notes

`dump1090` is supervised as a process (start/crash/timeout/malformed-output/restart-limit) like the other decoders. Its decoded output flows into AeroHub through the existing `local-adsb-readsb-json`-style NDJSON import path rather than a bespoke parser, since `dump1090`/`readsb` JSON aircraft output already matches `AdsbAircraftImportRecord`.

Recommended Raspberry Pi start options for best position/track quality with an RTL-SDR dongle:

```
dump1090 --net --net-json-port 30047 --json --write-json /run/dump1090/data --write-json-every 1 --gain -10 --ppm 0 --net-sbs-port 30003 --net-bo-port 30005 --fix --mlat
```

- `--gain -10` (auto-gain) is a reasonable default; measure with `--gain -10` vs. a fixed max-gain value and pick whichever gives more reliable decodes without saturating on your antenna/preamp.
- `--ppm 0` unless you've measured your dongle's crystal offset (`kalibrate-rtl` or observed frequency error) — set the measured PPM correction if nonzero.
- `--fix` enables single-bit error correction, improving message yield on a Pi with a modest antenna.
- `--net-json-port`/`--write-json` are what AeroHub's import adapter reads/polls; keep `--write-json-every 1` for near-real-time track updates without excessive disk I/O on SD cards (use a tmpfs like `/run/dump1090` to avoid SD card wear).
- `--mlat` only matters if you're feeding a MLAT-capable aggregator; harmless to leave on otherwise.
- Avoid `--interactive`/console-only modes on a headless Pi; run under `systemd` so AeroHub's process supervisor can detect crashes/restarts consistently.

## Live Network Connection to a Remote dump1090

In addition to the local process-supervision skeleton, AeroHub can connect over the network to a dump1090/readsb instance that is already running elsewhere (e.g. a Raspberry Pi on the LAN) and poll its JSON aircraft feed directly, without any file import step.

- `GET /api/imports/dump1090/status` — current connection snapshot (state, host/port, accepted/rejected counts, last poll time, last error).
- `GET /api/imports/dump1090/diagnostics?limit=50` — recent diagnostics for the network connection.
- `POST /api/imports/dump1090/connect` — body `{ "host": "192.168.50.146", "port": 8080, "jsonPath": "/data/aircraft.json", "pollIntervalSeconds": 5 }`. Starts a background poll loop against `http://{host}:{port}{jsonPath}`.
- `POST /api/imports/dump1090/disconnect` — stops the poll loop.
- SignalR `dump1090.updated` (connection state) and `dump1090.diagnostic` (diagnostic events); hub methods `GetDump1090Status` / `GetDump1090Diagnostics` return snapshots on demand.

Notes:

- The default `jsonPath` (`/data/aircraft.json`) matches `dump1090-mutability`/stock `dump1090`. FlightAware's `dump1090-fa` typically serves the same data at `/skyaware/data/aircraft.json` — pass that as `jsonPath` when connecting to a FlightAware install.
- Records are validated with the same rules as the file-based ADS-B import (six-character hex address, valid lat/lon range, stale-position threshold) and are quarantined with the matching diagnostic codes (`IMPORT_SCHEMA_MISMATCH`, `IMPORT_ADSB_INVALID_POSITION`, `IMPORT_ADSB_STALE`) before being upserted into the aircraft track store.
- A failed poll (unreachable host, non-JSON response, timeout) marks the connection `Degraded` with a `DUMP1090_POLL_FAILED` diagnostic and keeps retrying on the configured interval; it does not automatically disconnect.
- This feature intentionally lets an operator point AeroHub at any host/port on their own network, the same trust model as the existing hardware-source adapters (e.g. `rtl-tcp-local`). Treat the connect endpoint as an operator/admin action, not something to expose to untrusted callers.

## Reliability Notes
