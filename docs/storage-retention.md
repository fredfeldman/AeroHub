# Storage, Retention, and Query Reliability

## Current Runtime Store (SQLite)

The API now uses `SqliteRecordStore` (`aerohub.db`); the JSONL store described below remains available for tests and inspection.

- **Location:** `%LOCALAPPDATA%\AeroHub\data\store` by default, overridable with `Storage:DataDirectory`. Data from the legacy `data/store` folder beside the executable is copied on first start.
- **Timestamps:** all time columns are stored as UTC ISO-8601 text so text comparisons match real time order. A one-time migration (`PRAGMA user_version = 1`) rewrites rows saved by older builds with non-UTC offsets.
- **IDs:** message sequences continue from the highest persisted sequence (`IMessageSequence`), and import diagnostic IDs are GUID-based, so a restart never reissues an ID that `INSERT OR IGNORE` would silently drop.
- **Scheduled retention:** `StorageRetentionService` applies retention at startup and every `Storage:Retention:IntervalHours` (default 6) using `MessageDays` (30), `TrackDays` (30) and `DiagnosticDays` (14). Set `Storage:Retention:Enabled` to `false` to rely on the manual endpoint only. Retention days are clamped to 1-3650.
- **Exports:** export names are reduced to a single safe folder name; `.` and `..` fall back to `snapshot`.
- **Imports:** source timestamps more than 5 minutes ahead of the receive time are quarantined with `IMPORT_TIMESTAMP_IN_FUTURE`, and a failed or cancelled import ends as `Failed`/`Offline` instead of staying in `Starting`. Starting an import that is already running is rejected.


Sprint 10 adds a local JSONL-backed record store under the existing runtime pipeline. It is intentionally simple and inspectable while the data model is still changing.

## Storage Decision

The starter storage technology is JSON Lines files with in-memory indexes loaded at startup.

This keeps early fixtures, exports, and debugging easy while preserving the option to move to SQLite or another indexed store after the schema stabilizes.

## Stored Records

The current store persists:

- normalized aviation messages
- aircraft track snapshots
- import diagnostics

The current runtime path writes to storage through the message bus, aircraft track store, and import diagnostic path. Native fixture replay, decoded-data imports, external decoder imports, ADS-B tracks, ADS-C tracks, and import diagnostics now share this persistence layer.

## Files

The runtime store uses:

- `messages.jsonl`
- `aircraft-tracks.jsonl`
- `import-diagnostics.jsonl`

Exports copy the current snapshot into an `exports/<name>` folder with the same file names.

## API

- `GET /api/storage`: storage counts, byte usage, root path, and timestamp.
- `POST /api/storage/retention/apply?messageDays=30&trackDays=30&diagnosticDays=14`: apply retention cleanup.
- `POST /api/storage/export?exportName=manual-snapshot`: export replayable JSONL files.

## Retention

Current retention policies are day-based:

- messages by `ReceivedAtUtc`
- tracks by `UpdatedAtUtc`
- diagnostics by `OccurredAtUtc`

Retention rewrites the JSONL files after removing expired records.

In SQLite, retention deletes in chunks of 5,000 rows, taking the store's lock one chunk at a time, and then gives the freed pages back to the disk. New databases use `auto_vacuum = INCREMENTAL`, and retention runs `PRAGMA incremental_vacuum` a chunk at a time. A database created before that setting gets one full `VACUUM` (which also switches it to incremental) the first time at least a quarter of its pages are free. Writes wait while that one-off `VACUUM` runs.

## Query Reliability

The store maintains in-memory indexes for current process queries:

- message IDs for deduplication
- aircraft identifier for latest track replacement
- diagnostic timestamp ordering for recent diagnostics

This is enough for Sprint 10 replay and UI workflows. Larger data volume should move indexes into a dedicated storage engine during a future hardening pass.

## Tests

Storage tests cover:

- message deduplication by ID
- reload from disk
- latest-track replacement
- stale retention cleanup
- export and replay from exported JSONL files