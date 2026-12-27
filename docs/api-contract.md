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
Requests a manager refuses (unknown ID, an import already running, a decoder missing from PATH, a port in use) return 400 with a problem body whose `detail` is the operator-readable reason.

### Health and diagnostics

- `GET /api/health`: backend status, version, uptime, active sources/decoders/imports, storage state.
- `GET /api/diagnostics/operator`: operator diagnostics bundle (environment, imports, stream metrics, storage).

### Messages and tracks

- `GET /api/messages/recent?limit=50`: recent normalized aviation messages.
- `GET /api/aircraft`: current non-stale aircraft tracks (ADS-B, ADS-C and Remote ID; Remote ID identifiers use the `RID:` prefix).
- `GET /api/aircraft/{aircraftIdentifier}/history?limit=300`: stored position history for one aircraft. Positions are saved in the background; the request waits up to 3 s for ones still queued, then returns what is already saved.
- `GET /api/alerts`: emergency alerts, active ones first (newest first), then up to 20 recently cleared. An alert is raised when an aircraft track carries squawk 7500, 7600 or 7700, or an ADS-B `emergency` status of `general`, `lifeguard`, `minfuel`, `nordo`, `unlawful`, `downed` or `reserved` (the status wins when both are present). For dump1090/readsb every aircraft entry counts, including ones with no usable position; reports older than the stale-track timeout (an imported recording, say) never raise an alert. It is cleared when the aircraft reports a normal squawk or status (`clearedReason: "reported-normal"`), when it reports a different emergency (`"superseded"`, and a new alert is raised), or when it hasn't been heard for the stale-track timeout (`"not-heard"`). Updates that carry neither field, such as ACARS positions, leave an alert as it is, and the aircraft's track keeps the last reported `squawk` and `emergency` (unless the track had gone stale). A dump1090/readsb squawk change updates the track even when its position hasn't moved on. Alert ids are unique across backend restarts. Active and recently cleared alerts are saved in the record store (`aircraft_alerts` in SQLite, `aircraft-alerts.jsonl` for JSONL), so after a restart an ongoing emergency keeps its `id` and `raisedAtUtc`; a saved alert whose aircraft hasn't been heard within the stale-track timeout is cleared as `not-heard` at startup. A reconnecting client requests `GetAlerts` before its other snapshots. Tracks carry `squawk` (four octal digits) and `emergency` when the source reports them: dump1090/readsb JSON and ADS-B NDJSON imports. `statusHeardAtUtc` is set when the squawk/emergency was heard later than the track's position (`updatedAtUtc`); it is saved with the track, so after a restart an older report still can't bring back a previous squawk.
- `GET /api/aircraft/{aircraftIdentifier}/photo`: Planespotters photo lookup; 404 unless the identifier is a six-digit ICAO hex address.
- `GET /api/remote-id/observations?limit=100`: recent decoded Remote ID observations (the newest 1,000 are saved in the record store).
- `GET /api/remote-id/feed`: DroneAware local-feed connection state and counters.
- `GET /api/remote-id/feed/diagnostics?limit=50`: feed connection and record-validation diagnostics.
- `POST /api/remote-id/feed/connect`: connect to a DroneAware local Web UI (body `{ baseUrl, snapshotPath, eventsPath }`; the address must be on the local network). A refused address returns 400.
- `POST /api/remote-id/feed/disconnect`: stop the feed and turn off auto-connect.
- `GET /api/sondes`: current radiosonde tracks.
- `GET /api/sondes/{serial}/history?limit=300`: stored position history for one sonde.
- `GET /api/sondes/feed`: StratoTrace sonde-feed state and counters.
- `GET /api/sondes/feed/diagnostics?limit=50`: feed connection and record-validation diagnostics.
- `POST /api/sondes/feed/connect`: connect to a StratoTrace feed (body `{ baseUrl }`; the address must be on this computer or the private LAN). AeroHub reads StratoTrace's `GET /api/sondes` snapshot (radiosonde import records), then its `GET /events` server-sent `sonde` events, and reconnects with back-off, rereading the snapshot each time. A refused address returns 400.
- `POST /api/sondes/feed/disconnect`: stop the feed and turn off auto-connect.
- `GET /api/navaids`: navigation aids for the map.

### Sources, settings and decoders

- `GET /api/sources`: frequency profiles from settings, reported as signal sources.
- `GET /api/settings`, `PUT /api/settings`: decoder settings. List entries that are null or have no id (`feederId`, `sourceId`, `id`, `processId`) are dropped on save and on load, one entry per id is kept, and a non-finite WEFAX slant correction becomes 0.
- `GET /api/decoders`: decoder catalog and state.

### Imports

- `GET /api/imports`: decoded-data import sources and their state.
- `GET /api/imports/diagnostics?limit=50`: import diagnostics.
- `POST /api/imports/{importId}/start`: run an import over its bundled sample (for example `local-remote-id-json`).
- `POST /api/imports/{importId}/upload?fileName=capture.ndjson`: run the same import over an operator-chosen file. The request body is the raw NDJSON (one JSON record per line, up to 64 MB); `fileName` is used only for provenance (`upload:{fileName}:{line}`). The request must carry a `Content-Length` (411 without one, 413 over 64 MB), so an oversize file is refused before any record is imported. Returns `ImportReplayResult`.
- `POST /api/live/decoders`: live input from another program on this computer that decodes ACARS, VDL2 or HFDL itself (body: `LiveDecoderBatch` with `sourceApp`, `sourceName`, `messages` and `positions`, at most 1,000 records together). Messages need a `label` and are published like those of a launched decoder; the same message from two receivers within two minutes is published once. Positions update the track of the `icaoAddress`, else of the `registration` (joining a track that already has that registration, such as one from ADS-B), else of the `flight`, at the time in `atUtc`. A position marked `isApproximate` never replaces a precise one on a current track. Returns `LiveDecoderBatchResult` with the accepted, duplicate, skipped and rejected counts; bad records don't fail the batch.
- `GET /api/imports/dump1090/status`, `GET /api/imports/dump1090/diagnostics?limit=50`
- `POST /api/imports/dump1090/connect` (body: `Dump1090ConnectionRequest`), `POST /api/imports/dump1090/disconnect`

### Feeders

- `GET /api/feeders`, `GET /api/feeders/diagnostics`
- `POST /api/feeders/start` (body: `FeederStartRequest` with `feederId`, optional `host`, `port`), `POST /api/feeders/{feederId}/stop`
- `POST /api/feeders/{feederId}/test`: send every aircraft updated in the last minute right away (400 if the feeder is stopped or there are none).

Feeders share live aircraft as BaseStation (SBS-1) lines (MSG,1/3/4, plus MSG,6 with the squawk when known; the emergency flag is `-1` while the aircraft is in an emergency): `sbs-server` listens (default `127.0.0.1:30003`) for SBS readers, and `sbs-outbound` pushes to a receiver's SBS input (default `127.0.0.1:30008`), reconnecting with backoff. The two Beast feeders are listed with `isAvailable: false` and an `unavailableReason`: Beast needs raw Mode S frames, and AeroHub only receives decoded tracks.

### External decoders and hardware sources

- `GET /api/external-decoders`, `GET /api/external-decoders/diagnostics?limit=50`
- `POST /api/external-decoders/{processId}/start` (body: `ExternalDecoderStartRequest` with optional `executablePath`, `arguments`), `POST /api/external-decoders/{processId}/stop`: launch or stop `acarsdec` / `dumphfdl` / `dumpvdl2`. AeroHub appends `--output decoded:json:file:path=-` (dumphfdl, dumpvdl2) or `--output json:file:path=-` (acarsdec, unless its arguments already write JSON to stdout with `-o 4` or `--output json:file`) and reads the JSON lines from stdout.
- `POST /api/external-decoders/{processId}/simulate/{scenario}`: refused while the decoder is running.
- `GET /api/hardware-sources`, `GET /api/hardware-sources/diagnostics`
- `POST /api/hardware-sources/start`, `POST /api/hardware-sources/{sourceId}/stop`. For `rtl-tcp-local` the request may add `host`, `port` (default `127.0.0.1:1234`) and `gainDb` (omit for automatic gain).
- `POST /api/hardware-sources/{sourceId}/simulate/{scenario}`

### Replay, streams and WEFAX

- `POST /api/fixtures/replay/acars`
- `GET /api/streams/synthetic/metrics`, `POST /api/streams/synthetic/replay?speedMultiplier=1`
- `GET /api/wefax/state`, `POST /api/wefax/replay?lineCount=96&partial=false`, `POST /api/wefax/controls?isInverted=false&slantCorrection=0` (a non-finite `slantCorrection` returns 400)

### Storage

- `GET /api/storage`
- `POST /api/storage/retention/apply?messageDays=30&trackDays=30&diagnosticDays=14` (retention also runs automatically; see `storage-retention.md`). Manual and scheduled runs both drop expired aircraft tracks and Remote ID observations from the live lists, and send fresh `aircraft.snapshot` and `remote-id.observation.snapshot` events when they removed any.
- `POST /api/storage/export?exportName=manual-snapshot` (written to a staging folder and swapped in, so a failed export keeps the previous one of that name; ingestion keeps running while it exports; it waits up to 30 s for queued track saves first)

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
| `GetRemoteIdFeedStatus()` | `remote-id.feed.snapshot` |
| `GetRemoteIdFeedDiagnostics(limit = 50)` | `remote-id.feed.diagnostic.snapshot` |
| `GetSondeTracks()` | `sonde.snapshot` |
| `GetSondeFeedStatus()` | `sonde.feed.snapshot` |
| `GetSondeFeedDiagnostics(limit = 50)` | `sonde.feed.diagnostic.snapshot` |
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
| `GetAlerts()` | `alert.snapshot` |

### Broadcasts (sent to all clients)

- `message.received`: one normalized aviation message. Messages, `import.diagnostic` and `remote-id.observation` events are sent on the same 250 ms tick as `aircraft.batch`, only the newest 25, 25 and 100 per tick respectively, so a bulk import can't flood the connection; the full set stays available over HTTP.
- `aircraft.batch`: an array of aircraft track snapshots. Track updates are coalesced per aircraft and flushed every 250 ms (`SignalR:AircraftBatchIntervalMilliseconds`, 50 to 5000), so each batch carries the latest track for every aircraft that changed since the previous one. Clients merge it into their track list by `aircraftIdentifier`. This replaced the per-update `aircraft.updated` event.
- `remote-id.observation`: one decoded Remote ID observation.
- `remote-id.observation.snapshot`, `aircraft.snapshot`: also broadcast to everyone when retention removes observations or tracks, so clients replace their lists.
- `remote-id.feed.updated`, `remote-id.feed.diagnostic`: DroneAware feed state and diagnostics.
- `sonde.feed.updated`, `sonde.feed.diagnostic`: StratoTrace feed state and diagnostics, sent on the 250 ms tick: the latest feed state and at most the newest 25 diagnostics per tick, since the counters change with every frame.
- `sonde.updated`: one radiosonde track changed. Sent on the 250 ms tick with only the latest telemetry per sonde, so a large radiosonde import does not flood clients.
- `import.updated`, `import.diagnostic`: import state and diagnostics.
- `dump1090.updated`, `dump1090.diagnostic`: dump1090 connection state and diagnostics. Quarantined aircraft are summarised as one diagnostic per reason, at most once a minute; positions that haven't changed are not reported.
- `feeder.updated`, `feeder.diagnostic`
- `external.updated`, `external.diagnostic`
- `hardware.updated`, `hardware.diagnostic`
- `spectrum.frame`, `waterfall.rows`, `stream.metrics`: reduced visualization products.
- `wefax.state`, `wefax.lines`
- `settings.updated`: decoder settings changed.
- `alert.raised`, `alert.cleared`: one aircraft alert, sent immediately rather than with the aircraft batch. A cleared alert has the same `id` as the raise it ends, with `clearedAtUtc`, `clearedReason` and `isActive: false`.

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

External decoder diagnostics include diagnostic ID, timestamp, process ID, severity, code, and message.

`acarsdec`, `dumphfdl` and `dumpvdl2` are launched as real processes (`canLaunch: true`). The executable is looked up on PATH unless a full path is given, and its file name must be the decoder's ID. On Windows it must be a `.exe`: a `.cmd` or `.bat` would run through `cmd.exe`, where the arguments could chain other commands. Duplicate frames (the same aircraft, message number, block ID and text) are counted, with a diagnostic for the 1st, 10th, 100th and so on. Snapshots add `executablePath`, `arguments`, the OS `processId` while running, and `linesRead`, `messagesPublished`, `framesWithoutMessages` and `lastOutputAtUtc` (published about once a second). ACARS carried in HFDL or VDL2 frames, or decoded by acarsdec from VHF (transport `VHF ACARS`), becomes normalized messages with provenance path `ExternalProcess` and raw reference `{processId}:stdout:{line}`. A decoder that exits on its own is restarted after 2, 4 and 8 seconds, then marked `Failed`; one that ran for a minute before exiting gets a fresh set of restarts. Settings keep each decoder's executable, arguments and whether to start it with AeroHub. The scenario simulation remains for `dump1090` and for decoders that aren't running.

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

`rtl-tcp-local` is a real rtl_tcp client. It connects, requires the 12-byte `RTL0` greeting (reported as `deviceInfo`, for example `R820T, 29 gain steps`), and sends sample rate, frequency, gain mode and gain commands. Sample rates between 300,001 and 900,000 S/s are refused with 400, since the RTL2832U cannot use them. It then reads the IQ stream in 16 KiB buffers, reporting `buffersReceived`, `signalLevelDbfs` and `isClipping` (more than 1% of samples at full scale) about once a second. If the server drops or stalls for 5 seconds it reconnects up to 5 times with growing delays, then marks the source `Failed`. `endpoint` shows the `host:port`. The IQ is measured but not yet fed to the spectrum display or decoders. The file/audio source is still simulated.

Metrics include configured sample rate, bandwidth, tuned frequency, buffers received, dropped buffers, reconnect count, signal level, SNR, queue depth, clipping state, and last buffer timestamp.