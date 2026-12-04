# AeroHub API Contract Starter

This document is the editable contract sketch for Sprint 0. Sprint 1 and Sprint 2 should refine it into concrete OpenAPI and live-stream event contracts.

## Workload Split

- REST: configuration, queries, source/import setup, decoder commands, settings, and health snapshots.
- SignalR: status events, message events, aircraft-track updates, import diagnostics, decoder diagnostics, and normal operator events.
- Optional binary WebSocket: high-rate spectrum and waterfall frames if profiling shows SignalR/JSON is too expensive.

## REST Endpoints (implemented)

This list matches `src/backend/AeroHub.Api/Program.cs`. Interactive docs are at `/swagger` when the API runs in Development.
All state-changing requests (anything other than GET/HEAD/OPTIONS) must come from a loopback origin; see `LocalOriginPolicy`.
Unknown `/api/*` routes return 404 rather than the SPA.

### Health and diagnostics

- `GET /api/health`: backend status, version, uptime, active sources/decoders/imports, storage state.
- `GET /api/diagnostics/operator`: operator diagnostics bundle (environment, imports, stream metrics, storage).

### Messages and tracks

- `GET /api/messages/recent?limit=50`: recent normalized aviation messages.
- `GET /api/aircraft`: current non-stale aircraft tracks (ADS-B, ADS-C and Remote ID; Remote ID identifiers use the `RID:` prefix).
- `GET /api/aircraft/{aircraftIdentifier}/history?limit=300`: stored position history for one aircraft.
- `GET /api/aircraft/{aircraftIdentifier}/photo`: Planespotters photo lookup; 404 unless the identifier is a six-digit ICAO hex address.
- `GET /api/remote-id/observations?limit=100`: recent decoded Remote ID observations (bounded in-memory window).
- `GET /api/sondes`: current radiosonde tracks.
- `GET /api/sondes/{serial}/history?limit=300`: stored position history for one sonde.
- `GET /api/navaids`: navigation aids for the map.

### Sources, settings and decoders

- `GET /api/sources`: frequency profiles from settings, reported as signal sources.
- `GET /api/settings`, `PUT /api/settings`: decoder settings.
- `GET /api/decoders`: decoder catalog and state.

### Imports

- `GET /api/imports`: decoded-data import sources and their state.
- `GET /api/imports/diagnostics?limit=50`: import diagnostics.
- `POST /api/imports/{importId}/start`: run an import (for example `local-remote-id-json`).
- `GET /api/imports/dump1090/status`, `GET /api/imports/dump1090/diagnostics?limit=50`
- `POST /api/imports/dump1090/connect` (body: `Dump1090ConnectionRequest`), `POST /api/imports/dump1090/disconnect`

### Feeders

- `GET /api/feeders`, `GET /api/feeders/diagnostics`
- `POST /api/feeders/start`, `POST /api/feeders/{feederId}/stop`, `POST /api/feeders/{feederId}/test`

### External decoders and hardware sources

- `GET /api/external-decoders`, `GET /api/external-decoders/diagnostics?limit=50`
- `POST /api/external-decoders/{processId}/simulate/{scenario}`
- `GET /api/hardware-sources`, `GET /api/hardware-sources/diagnostics`
- `POST /api/hardware-sources/start`, `POST /api/hardware-sources/{sourceId}/stop`
- `POST /api/hardware-sources/{sourceId}/simulate/{scenario}`

### Replay, streams and WEFAX

- `POST /api/fixtures/replay/acars`
- `GET /api/streams/synthetic/metrics`, `POST /api/streams/synthetic/replay?speedMultiplier=1`
- `GET /api/wefax/state`, `POST /api/wefax/replay?lineCount=96&partial=false`, `POST /api/wefax/controls?isInverted=false&slantCorrection=0`

### Storage

- `GET /api/storage`
- `POST /api/storage/retention/apply?messageDays=30&trackDays=30&diagnosticDays=14` (retention also runs automatically; see `storage-retention.md`)
- `POST /api/storage/export?exportName=manual-snapshot`

### Planned, not implemented

These appeared in the Sprint 0 sketch and have no endpoint yet: `GET /api/messages` (query), `POST /api/sources/{sourceId}/start|stop`, `POST /api/decoders/{decoderId}/start|stop`, `POST /api/imports/{importId}/stop`.

## Live Events (SignalR hub `/hubs/aerohub`)

JSON payloads use camelCase, enums as strings, and omit null properties.

### Snapshots (sent only to the caller of a hub method)

| Hub method | Event |
| --- | --- |
| `GetRecentMessages(limit = 50)` | `message.snapshot` |
| `GetRecentImportDiagnostics(limit = 50)` | `import.diagnostic.snapshot` |
| `GetStreamMetrics()` | `stream.metrics` |
| `GetAircraftTracks()` | `aircraft.snapshot` |
| `GetRemoteIdObservations(limit = 100)` | `remote-id.observation.snapshot` |
| `GetSondeTracks()` | `sonde.snapshot` |
| `GetExternalDecoderProcesses()` | `external.snapshot` |
| `GetExternalDecoderDiagnostics(limit = 50)` | `external.diagnostic.snapshot` |
| `GetWefaxState()` | `wefax.state` |
| `GetHardwareSources()` | `hardware.snapshot` |
| `GetHardwareSourceDiagnostics(limit = 50)` | `hardware.diagnostic.snapshot` |
| `GetDump1090Status()` | `dump1090.snapshot` |
| `GetDump1090Diagnostics(limit = 50)` | `dump1090.diagnostic.snapshot` |
| `GetFeeders()` | `feeder.snapshot` |
| `GetFeederDiagnostics(limit = 50)` | `feeder.diagnostic.snapshot` |
| `GetSettings()` | `settings.snapshot` |

### Broadcasts (sent to all clients)

- `message.received`: one normalized aviation message.
- `aircraft.batch`: an array of aircraft track snapshots. Track updates are coalesced per aircraft and flushed every 250 ms (`SignalR:AircraftBatchIntervalMilliseconds`, 50 to 5000), so each batch carries the latest track for every aircraft that changed since the previous one. Clients merge it into their track list by `aircraftIdentifier`. This replaced the per-update `aircraft.updated` event.
- `remote-id.observation`: one decoded Remote ID observation.
- `sonde.updated`: one radiosonde track changed.
- `import.updated`, `import.diagnostic`: import state and diagnostics.
- `dump1090.updated`, `dump1090.diagnostic`: dump1090 connection state and diagnostics. Quarantined aircraft are summarised as one diagnostic per reason, at most once a minute; positions that haven't changed are not reported.
- `feeder.updated`, `feeder.diagnostic`
- `external.updated`, `external.diagnostic`
- `hardware.updated`, `hardware.diagnostic`
- `spectrum.frame`, `waterfall.rows`, `stream.metrics`: reduced visualization products.
- `wefax.state`, `wefax.lines`
- `settings.updated`: decoder settings changed.

### Planned, not implemented

`health.updated`, `source.updated`, `decoder.updated` and `warning.raised` from the Sprint 0 sketch are not emitted yet; clients poll `GET /api/health` instead.

## Contract Rules

1. Target, not yet implemented: every event has an event name, schema version, sequence number, source ID, emitted timestamp, and correlation ID. Today events carry their payload only; messages carry a `sequence`.
2. Every decoded/imported aviation record has provenance: native/import/external-process path, source app when known, source format, adapter version, original timestamp, receive/import timestamp, confidence, warnings, and raw record reference.
3. Reconnect behavior must be explicit. Clients should be able to request a snapshot and resume from a known sequence when feasible.
4. Breaking contract changes must be recorded here before implementation.

## Sprint 3 ACARS Message Detail

Normalized ACARS messages include an `acars` detail object:

- `label`: two-character ACARS label when present.
- `sublabel`: candidate sublabel when the second token is alphanumeric.
- `preamble`: candidate preamble when the second token starts with `#`.
- `applicationCategory`: conservative category from the starter parser.
- `decodedText`: current decoded text, preserving raw payload text.
- `unconsumedText`: remaining text after the label when available.

Unknown or malformed ACARS payloads are preserved as normalized messages with warnings instead of being dropped.

## Sprint 4 Import Diagnostics

Decoded-data import diagnostics include:

- `id`
- `occurredAtUtc`
- `importId`
- `severity`
- `code`
- `message`
- `rawReference`

The starter NDJSON importer emits diagnostics for schema mismatches, invalid JSON, oversized records, unsupported kinds, duplicate records, and out-of-order source timestamps.

## Sprint 5 Synthetic Stream Contracts

Synthetic RF replay emits reduced visualization products only. Raw IQ and audio remain backend-owned.

- `spectrum.frame`: a single reduced spectrum frame with source ID, sequence, timestamp, center frequency, span, and bins.
- `waterfall.rows`: one or more waterfall intensity rows with source ID, first sequence, timestamp, width, and row data.
- `stream.metrics`: state, speed multiplier, frame counters, dropped visualization frames, queue depth, slow client count, and last-generated timestamp.

The frontend keeps a bounded waterfall buffer and may discard stale visualization rows. Decoded/imported messages must not be silently dropped under the same policy.

## Sprint 6 Aircraft Tracks

ADS-B/readsb imports create aircraft track snapshots with:

- aircraft identifier
- callsign
- latitude and longitude
- altitude in feet
- ground speed in knots
- track in degrees
- source ID and source type
- confidence
- correlation group ID
- stale-state flag
- provenance

`GET /api/aircraft` returns current non-stale tracks. SignalR `aircraft.batch` broadcasts coalesced track changes and `aircraft.snapshot` returns the current set to one caller.

## Sprint 7 External Decoder Process Contracts

External decoder process snapshots include process ID, display name, executable name, state, detected version, restart count, restart limit, timestamps, and last error.

External decoder diagnostics include diagnostic ID, timestamp, process ID, severity, code, and message. The starter API simulates start, crash, timeout, malformed-output, and restart-limit scenarios before real process hosting is added.

## Sprint 8 Datalink and SATCOM Details

Normalized messages may include optional `datalink` and `satcom` detail objects.

`datalink` contains application type, direction, message reference, acknowledgement state, category, aircraft identifier, optional position fields, and raw text.

`satcom` contains satellite, channel, bearer, ground endpoint, and reassembly state.

The starter `sample-satcom-json` import source preserves CPDLC, ADS-C, and proprietary SATCOM records. ADS-C position observations can update aircraft tracks with source type `ADS-C over SATCOM` while remaining distinct from ADS-B observations.

## Sprint 9 WEFAX Contracts

WEFAX is modeled as an image-mode stream. `wefax.lines` carries one or more grayscale scan lines with sequence, line number, width, sync state, confidence, tone metrics, and pixel intensities. `wefax.state` carries IOC, line rate, polarity, slant correction, line count, sync state, and warnings.

## Sprint 10 Storage Contracts

Storage snapshots expose root path, message count, aircraft track count, import diagnostic count, byte usage, and check timestamp.

Retention applies day-based policies for messages, tracks, and import diagnostics. Export creates replayable JSONL snapshots for messages, tracks, and import diagnostics.

## Sprint 11 Hardware Source Contracts

Hardware source snapshots expose adapter name, input kind, owner decoder, capabilities, metrics, and last error.

Capabilities include sample-rate range, maximum bandwidth, frequency range, gain controls, exclusive-ownership requirement, stream framing, and tune-command acknowledgement behavior.

Metrics include configured sample rate, bandwidth, tuned frequency, buffers received, dropped buffers, reconnect count, signal level, SNR, queue depth, clipping state, and last buffer timestamp.