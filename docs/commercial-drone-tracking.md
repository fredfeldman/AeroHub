# Commercial Drone Tracking

AeroHub accepts decoded ASTM F3411-style Remote ID location reports as normalized drone tracks. Remote ID is kept distinct from ADS-B: drone serial numbers are not ICAO addresses, and their positions do not pass through the ADS-B importer.

## Sample Import

- Import ID: `local-remote-id-json`
- Source format: `application/x-ndjson; domain=remote-id`
- Fixture: `fixtures/imports/remote-id/commercial-drone-sample.ndjson`
- API trigger: `POST /api/imports/local-remote-id-json/start`
- Live receiver: DroneAware local Web UI snapshot (`/api/detections`) plus SSE (`/events`), configured from the Commercial Drone Tracking panel
- Feed state API: `GET /api/remote-id/feed`; connect/disconnect with `POST /api/remote-id/feed/connect` and `POST /api/remote-id/feed/disconnect`
- Tracks: `GET /api/aircraft` and the `aircraft.batch` / `aircraft.snapshot` events
- Message observations: `GET /api/remote-id/observations?limit=100` and the `remote-id.observation` / `remote-id.observation.snapshot` SignalR events

The fixture is demonstration data, not a radio receiver. The live adapter consumes DroneAware Node's decoded local Web UI output; it does not capture BLE/Wi-Fi frames itself. The DroneAware Web UI endpoints are unauthenticated LAN services, so connect only to a trusted, access-controlled receiver network. AeroHub's socket handler only connects to private RFC1918 IPv4 or IPv6 unique-local addresses; public, loopback, and link-local destinations are rejected after DNS resolution as well as for IP literals.

## Record Fields

- `serialNumber` or `uasId`: Remote ID aircraft/session identity used to correlate observations; identifier type remains explicit.
- `operatorId`: Remote ID operator identifier, when broadcast.
- `operationType` and `operationTypeSource`: optional source-supplied category and its provenance; AeroHub does not infer commercial use from Remote ID identity.
- `messageType`: report family such as `Basic ID`, `Location/Vector`, or `System`.
- `latitude` and `longitude`: position in decimal degrees.
- `altitudeGeodeticMeters`, `altitudeBarometricMeters`, and `heightAboveGroundMeters`: distinct altitude values with `altitudeReference`; they are not collapsed into generic aircraft feet.
- `speedMetersPerSecond`: horizontal speed in meters per second, normalized to knots.
- `directionDegrees`: direction of travel in degrees.
- `verticalSpeedMetersPerSecond` and the optional accuracy fields: measurement details retained with the observation.
- `operatorLatitude`, `operatorLongitude`, `areaCount`, `areaRadiusMeters`, `areaCeilingMeters`, and `areaFloorMeters`: optional System-message fields.
- `selfIdText`, `authenticationStatus`, and `authenticationVerifiedBySource`: optional message details. Source-reported authentication is not independently verified by AeroHub.
- `radio`, `rssi`, `channel`, `receiverId`, and `sourceMac`: reception metadata; source MAC is not used as a durable aircraft identity.
- `seenSeconds`: age of the location report.
- `sourceApp`, `sourceFormat`, and `originalTimestampUtc`: optional source provenance.

Each decoded message is retained as a separate observation, including valid reports whose UAS ID is absent on that message. Such uncorrelated reports remain observations but do not create a track; AeroHub does not promote an observed radio MAC to a durable aircraft ID. A positioned report with a UAS ID can create a track even when the ID type is a session ID rather than a serial number. The store persists up to 1,000 recent observations in SQLite (or the JSONL test store), reloads them at startup, exports them in `remote-id-observations.jsonl`, and expires them using the track-retention window. Tracks use a `RID:`-prefixed identifier and retain selected latest metadata; they appear in the shared aircraft map and Commercial Drone Tracking panel. UAS ID, session/serial, operator ID, observed radio MAC, and ADS-B fields remain distinct.

## Validation

Malformed JSON, records with neither a UAS identity nor a message type, duplicate source observation IDs, future timestamps, implausible coordinates or measurements, and stale/out-of-order track updates are diagnosed. In an import, a report is stale when its `seenSeconds` is over 120 (or negative); its `originalTimestampUtc` is not compared with the current time, so an uploaded capture from an earlier day is accepted. On the live feed, a report whose timestamp is more than 120 seconds old (or 30 seconds ahead) is rejected. Feed timestamps (`t`, `timestamp` or `observed_at`) may be Unix seconds, Unix milliseconds or ISO 8601; one that can't be read is ignored rather than rejected. The node's snapshot lists every drone it has heard, so its entries older than 120 seconds are skipped with a single `REMOTE_ID_SNAPSHOT_STALE_SKIPPED` note instead of counting as rejections. Replayed feed events are deduplicated by a stable fingerprint of receiver scope, source MAC, message type, broadcast timestamp, identity where relevant, and position. This allows equivalent snapshot/SSE events to collapse without treating matching payload values at different times as duplicates. Feed connection failures transition to Degraded, emit diagnostics, and reconnect with bounded exponential backoff; each reconnect reloads the snapshot before reopening SSE. An SSE stream that sends nothing, not even a ping, for 60 seconds counts as a failure, so a node that loses power or network is reconnected to rather than shown Online. If a saved feed can't be reconnected at startup (its address is no longer accepted), the feed shows Failed with the reason. Feed state and feed diagnostics reach the console with the other live updates, at most once per 250 ms tick (the newest 25 diagnostics per tick).

## Connecting a DroneAware Node

1. Install/enable the DroneAware Node local Web UI on a trusted LAN.
2. In Commercial Drone Tracking, enter its base URL (for example `http://droneaware-node:5000`), snapshot path `/api/detections`, and SSE path `/events`.
3. Select **Connect**. Confirm the state and last-event time advance; inspect feed diagnostics if the state becomes Degraded.
4. Select **Disconnect** to stop and clear the persisted auto-connect preference.

Connecting saves the base URL and paths in AeroHub settings and enables auto-connect on backend startup. The API validates absolute HTTP(S) URLs without credentials and local absolute endpoint paths. The socket handler re-resolves and enforces the private-address policy for every connection. The base URL is an outbound connection target: do not expose the control API to untrusted clients. Restrict access to AeroHub and the DroneAware node at the network boundary.