using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using AeroHub.Contracts;
using AeroHub.Core;
using Microsoft.Data.Sqlite;

namespace AeroHub.Infrastructure;

/// <summary>
/// SQLite-backed persistence for messages, aircraft tracks, import diagnostics, and a
/// rolling per-aircraft position-sample cache used to reconstruct flight track trails.
/// </summary>
public sealed class SqliteRecordStore : IRecordStore, IDisposable
{
    private const int MaximumPositionSamplesPerAircraft = 500;
    private const int RetentionChunkRows = 5_000;
    private const long IncrementalAutoVacuum = 2;
    private const int VacuumChunkPages = 2_000;
    private const long MinimumPagesForFullVacuum = 1_000;
    private const int MaximumRemoteIdObservations = 1000;
    private readonly object _gate = new();
    private readonly JsonSerializerOptions _jsonOptions;
    private readonly string _databasePath;
    private readonly SqliteConnection _connection;

    public SqliteRecordStore()
        : this(Path.Combine(AppContext.BaseDirectory, "data", "store", "aerohub.db"))
    {
    }

    public SqliteRecordStore(string databasePath)
    {
        _databasePath = databasePath;
        Directory.CreateDirectory(Path.GetDirectoryName(databasePath)!);

        _jsonOptions = new JsonSerializerOptions(JsonSerializerDefaults.Web);
        _jsonOptions.Converters.Add(new JsonStringEnumConverter());

        _connection = new SqliteConnection($"Data Source={databasePath};Pooling=False");
        _connection.Open();
        InitializeSchema();
        NormalizeStoredTimestampsToUtc();
    }

    /// <summary>
    /// Time columns are compared as text, which is only correct when every value uses the
    /// same offset. All writes go through this helper so stored times are always UTC.
    /// </summary>
    private static string ToStorageTime(DateTimeOffset value) => value.ToUniversalTime().ToString("O");

    private static readonly (string Table, string Column)[] TimeColumns =
    [
        ("messages", "received_at_utc"),
        ("aircraft_tracks", "updated_at_utc"),
        ("import_diagnostics", "occurred_at_utc"),
        ("aircraft_positions", "recorded_at_utc"),
        ("sonde_tracks", "updated_at_utc"),
        ("sonde_positions", "recorded_at_utc"),
    ];

    /// <summary>
    /// One-time migration (schema user_version 1): older builds stored times with their
    /// original offset, which breaks text comparisons. Rewrite any non-UTC value as UTC.
    /// </summary>
    private void NormalizeStoredTimestampsToUtc()
    {
        using (var versionCommand = _connection.CreateCommand())
        {
            versionCommand.CommandText = "PRAGMA user_version;";

            if (Convert.ToInt64(versionCommand.ExecuteScalar() ?? 0L) >= 1)
            {
                return;
            }
        }

        using var transaction = _connection.BeginTransaction();

        foreach (var (table, column) in TimeColumns)
        {
            var updates = new List<(long RowId, string Value)>();

            using (var select = _connection.CreateCommand())
            {
                select.Transaction = transaction;
                select.CommandText = $"SELECT rowid, {column} FROM {table} WHERE {column} NOT LIKE '%+00:00';";
                using var reader = select.ExecuteReader();

                while (reader.Read())
                {
                    if (DateTimeOffset.TryParse(reader.GetString(1), System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out var parsed))
                    {
                        updates.Add((reader.GetInt64(0), ToStorageTime(parsed)));
                    }
                }
            }

            foreach (var (rowId, value) in updates)
            {
                using var update = _connection.CreateCommand();
                update.Transaction = transaction;
                update.CommandText = $"UPDATE {table} SET {column} = @value WHERE rowid = @rowId;";
                update.Parameters.AddWithValue("@value", value);
                update.Parameters.AddWithValue("@rowId", rowId);
                update.ExecuteNonQuery();
            }
        }

        using (var setVersion = _connection.CreateCommand())
        {
            setVersion.Transaction = transaction;
            setVersion.CommandText = "PRAGMA user_version = 1;";
            setVersion.ExecuteNonQuery();
        }

        transaction.Commit();
    }

    private void InitializeSchema()
    {
        using var command = _connection.CreateCommand();
        command.CommandText = """
            -- Lets retention hand freed pages back to the disk (see ReclaimFreeSpace). Takes
            -- effect at once for a new database; an older one is converted by its first VACUUM.
            PRAGMA auto_vacuum = INCREMENTAL;
            PRAGMA journal_mode = WAL;
            -- In WAL mode NORMAL still can't corrupt the database on a crash; it only skips the
            -- disk sync on each commit (a power cut can lose the last moments of data). FULL made
            -- every track, position and message write wait for the disk while the track store
            -- was locked: seconds per dump1090 poll on an SD card.
            PRAGMA synchronous = NORMAL;

            CREATE TABLE IF NOT EXISTS messages (
                id TEXT PRIMARY KEY,
                sequence INTEGER NOT NULL,
                received_at_utc TEXT NOT NULL,
                payload TEXT NOT NULL
            );
            CREATE INDEX IF NOT EXISTS idx_messages_received_at ON messages(received_at_utc);

            CREATE TABLE IF NOT EXISTS aircraft_tracks (
                aircraft_identifier TEXT PRIMARY KEY,
                updated_at_utc TEXT NOT NULL,
                payload TEXT NOT NULL
            );

            CREATE TABLE IF NOT EXISTS import_diagnostics (
                id TEXT PRIMARY KEY,
                occurred_at_utc TEXT NOT NULL,
                payload TEXT NOT NULL
            );
            CREATE INDEX IF NOT EXISTS idx_diagnostics_occurred_at ON import_diagnostics(occurred_at_utc);

            CREATE TABLE IF NOT EXISTS aircraft_positions (
                id INTEGER PRIMARY KEY AUTOINCREMENT,
                aircraft_identifier TEXT NOT NULL,
                recorded_at_utc TEXT NOT NULL,
                payload TEXT NOT NULL
            );
            CREATE INDEX IF NOT EXISTS idx_positions_aircraft ON aircraft_positions(aircraft_identifier, recorded_at_utc);

            CREATE TABLE IF NOT EXISTS sonde_tracks (
                serial TEXT PRIMARY KEY,
                updated_at_utc TEXT NOT NULL,
                payload TEXT NOT NULL
            );

            CREATE TABLE IF NOT EXISTS sonde_positions (
                id INTEGER PRIMARY KEY AUTOINCREMENT,
                serial TEXT NOT NULL,
                recorded_at_utc TEXT NOT NULL,
                payload TEXT NOT NULL
            );
            CREATE INDEX IF NOT EXISTS idx_sonde_positions_serial ON sonde_positions(serial, recorded_at_utc);

            -- Retention deletes by age; without these it reads every row of each table.
            CREATE INDEX IF NOT EXISTS idx_tracks_updated_at ON aircraft_tracks(updated_at_utc);
            CREATE INDEX IF NOT EXISTS idx_positions_recorded_at ON aircraft_positions(recorded_at_utc);
            CREATE INDEX IF NOT EXISTS idx_sonde_tracks_updated_at ON sonde_tracks(updated_at_utc);
            CREATE INDEX IF NOT EXISTS idx_sonde_positions_recorded_at ON sonde_positions(recorded_at_utc);

            CREATE TABLE IF NOT EXISTS aircraft_alerts (
                position INTEGER PRIMARY KEY,
                payload TEXT NOT NULL
            );

            CREATE TABLE IF NOT EXISTS remote_id_observations (
                observation_id TEXT PRIMARY KEY,
                received_at_utc TEXT NOT NULL,
                payload TEXT NOT NULL
            );
            CREATE INDEX IF NOT EXISTS idx_remote_id_observations_received_at ON remote_id_observations(received_at_utc);
            """;
        command.ExecuteNonQuery();
    }

    public void SaveMessage(NormalizedAviationMessage message)
    {
        lock (_gate)
        {
            using var command = _connection.CreateCommand();
            command.CommandText = """
                INSERT OR IGNORE INTO messages (id, sequence, received_at_utc, payload)
                VALUES (@id, @sequence, @receivedAtUtc, @payload);
                """;
            command.Parameters.AddWithValue("@id", message.Id);
            command.Parameters.AddWithValue("@sequence", message.Sequence);
            command.Parameters.AddWithValue("@receivedAtUtc", ToStorageTime(message.ReceivedAtUtc));
            command.Parameters.AddWithValue("@payload", JsonSerializer.Serialize(message, _jsonOptions));
            command.ExecuteNonQuery();
        }
    }

    public IReadOnlyList<NormalizedAviationMessage> GetRecentMessages(int limit)
    {
        var boundedLimit = Math.Clamp(limit, 1, 1000);

        lock (_gate)
        {
            using var command = _connection.CreateCommand();
            command.CommandText = """
                SELECT payload FROM messages
                ORDER BY received_at_utc DESC, sequence DESC
                LIMIT @limit;
                """;
            command.Parameters.AddWithValue("@limit", boundedLimit);

            return ReadPayloads<NormalizedAviationMessage>(command);
        }
    }

    public long GetMaxMessageSequence()
    {
        lock (_gate)
        {
            using var command = _connection.CreateCommand();
            command.CommandText = "SELECT COALESCE(MAX(sequence), 0) FROM messages;";
            return Convert.ToInt64(command.ExecuteScalar() ?? 0L);
        }
    }

    public bool SaveTrack(AircraftTrackSnapshot track)
    {
        lock (_gate)
        {
            using var command = _connection.CreateCommand();
            command.CommandText = """
                INSERT INTO aircraft_tracks (aircraft_identifier, updated_at_utc, payload)
                VALUES (@id, @updatedAtUtc, @payload)
                ON CONFLICT(aircraft_identifier) DO UPDATE SET
                    updated_at_utc = excluded.updated_at_utc,
                    payload = excluded.payload
                WHERE aircraft_tracks.updated_at_utc <= excluded.updated_at_utc;
                """;
            command.Parameters.AddWithValue("@id", track.AircraftIdentifier);
            command.Parameters.AddWithValue("@updatedAtUtc", ToStorageTime(track.UpdatedAtUtc));
            command.Parameters.AddWithValue("@payload", JsonSerializer.Serialize(track, _jsonOptions));
            return command.ExecuteNonQuery() > 0;
        }
    }

    public IReadOnlyList<AircraftTrackSnapshot> GetCurrentTracks(DateTimeOffset utcNow, TimeSpan staleAfter)
    {
        lock (_gate)
        {
            using var command = _connection.CreateCommand();
            command.CommandText = """
                SELECT payload FROM aircraft_tracks
                WHERE updated_at_utc >= @cutoff
                ORDER BY aircraft_identifier;
                """;
            command.Parameters.AddWithValue("@cutoff", ToStorageTime(utcNow - staleAfter));

            return ReadPayloads<AircraftTrackSnapshot>(command);
        }
    }

    public void SaveAlerts(IReadOnlyList<AircraftAlert> alerts)
    {
        lock (_gate)
        {
            using var transaction = _connection.BeginTransaction();

            using (var clear = _connection.CreateCommand())
            {
                clear.Transaction = transaction;
                clear.CommandText = "DELETE FROM aircraft_alerts;";
                clear.ExecuteNonQuery();
            }

            for (var index = 0; index < alerts.Count; index++)
            {
                using var insert = _connection.CreateCommand();
                insert.Transaction = transaction;
                insert.CommandText = "INSERT INTO aircraft_alerts (position, payload) VALUES (@position, @payload);";
                insert.Parameters.AddWithValue("@position", index);
                insert.Parameters.AddWithValue("@payload", JsonSerializer.Serialize(alerts[index], _jsonOptions));
                insert.ExecuteNonQuery();
            }

            transaction.Commit();
        }
    }

    public IReadOnlyList<AircraftAlert> GetSavedAlerts()
    {
        lock (_gate)
        {
            using var command = _connection.CreateCommand();
            command.CommandText = "SELECT payload FROM aircraft_alerts ORDER BY position;";
            return ReadPayloads<AircraftAlert>(command);
        }
    }

    public void SaveImportDiagnostic(ImportDiagnostic diagnostic)
    {
        lock (_gate)
        {
            using var command = _connection.CreateCommand();
            command.CommandText = """
                INSERT OR IGNORE INTO import_diagnostics (id, occurred_at_utc, payload)
                VALUES (@id, @occurredAtUtc, @payload);
                """;
            command.Parameters.AddWithValue("@id", diagnostic.Id);
            command.Parameters.AddWithValue("@occurredAtUtc", ToStorageTime(diagnostic.OccurredAtUtc));
            command.Parameters.AddWithValue("@payload", JsonSerializer.Serialize(diagnostic, _jsonOptions));
            command.ExecuteNonQuery();
        }
    }

    public IReadOnlyList<ImportDiagnostic> GetImportDiagnostics(int limit)
    {
        var boundedLimit = Math.Clamp(limit, 1, 1000);

        lock (_gate)
        {
            using var command = _connection.CreateCommand();
            command.CommandText = """
                SELECT payload FROM import_diagnostics
                ORDER BY occurred_at_utc DESC
                LIMIT @limit;
                """;
            command.Parameters.AddWithValue("@limit", boundedLimit);

            return ReadPayloads<ImportDiagnostic>(command);
        }
    }

    public void SavePosition(AircraftPositionSample sample)
    {
        lock (_gate)
        {
            using var transaction = _connection.BeginTransaction();

            using (var insertCommand = _connection.CreateCommand())
            {
                insertCommand.Transaction = transaction;
                insertCommand.CommandText = """
                    INSERT INTO aircraft_positions (aircraft_identifier, recorded_at_utc, payload)
                    VALUES (@id, @recordedAtUtc, @payload);
                    """;
                insertCommand.Parameters.AddWithValue("@id", sample.AircraftIdentifier);
                insertCommand.Parameters.AddWithValue("@recordedAtUtc", ToStorageTime(sample.RecordedAtUtc));
                insertCommand.Parameters.AddWithValue("@payload", JsonSerializer.Serialize(sample, _jsonOptions));
                insertCommand.ExecuteNonQuery();
            }

            using (var trimCommand = _connection.CreateCommand())
            {
                trimCommand.Transaction = transaction;
                trimCommand.CommandText = """
                    DELETE FROM aircraft_positions
                    WHERE aircraft_identifier = @id
                    AND id NOT IN (
                        SELECT id FROM aircraft_positions
                        WHERE aircraft_identifier = @id
                        ORDER BY recorded_at_utc DESC
                        LIMIT @cap
                    );
                    """;
                trimCommand.Parameters.AddWithValue("@id", sample.AircraftIdentifier);
                trimCommand.Parameters.AddWithValue("@cap", MaximumPositionSamplesPerAircraft);
                trimCommand.ExecuteNonQuery();
            }

            transaction.Commit();
        }
    }

    /// <summary>
    /// One transaction (one commit, one disk sync) for the whole batch, with each aircraft's
    /// history trimmed once rather than after every position.
    /// </summary>
    public void SaveTrackBatch(IReadOnlyList<AircraftTrackSnapshot> tracks, IReadOnlyList<AircraftPositionSample> positions)
    {
        if (tracks.Count == 0 && positions.Count == 0)
        {
            return;
        }

        lock (_gate)
        {
            using var transaction = _connection.BeginTransaction();

            using (var trackCommand = _connection.CreateCommand())
            {
                trackCommand.Transaction = transaction;
                trackCommand.CommandText = """
                    INSERT INTO aircraft_tracks (aircraft_identifier, updated_at_utc, payload)
                    VALUES (@id, @updatedAtUtc, @payload)
                    ON CONFLICT(aircraft_identifier) DO UPDATE SET
                        updated_at_utc = excluded.updated_at_utc,
                        payload = excluded.payload
                    WHERE aircraft_tracks.updated_at_utc <= excluded.updated_at_utc;
                    """;
                var id = trackCommand.Parameters.Add("@id", SqliteType.Text);
                var updatedAt = trackCommand.Parameters.Add("@updatedAtUtc", SqliteType.Text);
                var payload = trackCommand.Parameters.Add("@payload", SqliteType.Text);

                foreach (var track in tracks)
                {
                    id.Value = track.AircraftIdentifier;
                    updatedAt.Value = ToStorageTime(track.UpdatedAtUtc);
                    payload.Value = JsonSerializer.Serialize(track, _jsonOptions);
                    trackCommand.ExecuteNonQuery();
                }
            }

            if (positions.Count > 0)
            {
                using (var insertCommand = _connection.CreateCommand())
                {
                    insertCommand.Transaction = transaction;
                    insertCommand.CommandText = """
                        INSERT INTO aircraft_positions (aircraft_identifier, recorded_at_utc, payload)
                        VALUES (@id, @recordedAtUtc, @payload);
                        """;
                    var id = insertCommand.Parameters.Add("@id", SqliteType.Text);
                    var recordedAt = insertCommand.Parameters.Add("@recordedAtUtc", SqliteType.Text);
                    var payload = insertCommand.Parameters.Add("@payload", SqliteType.Text);

                    foreach (var sample in positions)
                    {
                        id.Value = sample.AircraftIdentifier;
                        recordedAt.Value = ToStorageTime(sample.RecordedAtUtc);
                        payload.Value = JsonSerializer.Serialize(sample, _jsonOptions);
                        insertCommand.ExecuteNonQuery();
                    }
                }

                using var trimCommand = _connection.CreateCommand();
                trimCommand.Transaction = transaction;
                trimCommand.CommandText = """
                    DELETE FROM aircraft_positions
                    WHERE aircraft_identifier = @id
                    AND id NOT IN (
                        SELECT id FROM aircraft_positions
                        WHERE aircraft_identifier = @id
                        ORDER BY recorded_at_utc DESC
                        LIMIT @cap
                    );
                    """;
                var trimId = trimCommand.Parameters.Add("@id", SqliteType.Text);
                trimCommand.Parameters.AddWithValue("@cap", MaximumPositionSamplesPerAircraft);

                foreach (var aircraft in positions.Select(sample => sample.AircraftIdentifier).Distinct(StringComparer.Ordinal))
                {
                    trimId.Value = aircraft;
                    trimCommand.ExecuteNonQuery();
                }
            }

            transaction.Commit();
        }
    }

    public IReadOnlyList<AircraftPositionSample> GetPositionHistory(string aircraftIdentifier, int limit)
    {
        var boundedLimit = Math.Clamp(limit, 1, MaximumPositionSamplesPerAircraft);

        lock (_gate)
        {
            using var command = _connection.CreateCommand();
            command.CommandText = """
                SELECT payload FROM aircraft_positions
                WHERE aircraft_identifier = @id
                ORDER BY recorded_at_utc DESC
                LIMIT @limit;
                """;
            command.Parameters.AddWithValue("@id", aircraftIdentifier);
            command.Parameters.AddWithValue("@limit", boundedLimit);

            var samples = ReadPayloads<AircraftPositionSample>(command);
            samples.Reverse();
            return samples;
        }
    }

    public bool SaveSondeTrack(SondeTelemetrySnapshot track)
    {
        lock (_gate)
        {
            using var command = _connection.CreateCommand();
            command.CommandText = """
                INSERT INTO sonde_tracks (serial, updated_at_utc, payload)
                VALUES (@serial, @updatedAtUtc, @payload)
                ON CONFLICT(serial) DO UPDATE SET
                    updated_at_utc = excluded.updated_at_utc,
                    payload = excluded.payload
                WHERE sonde_tracks.updated_at_utc < excluded.updated_at_utc;
                """;
            command.Parameters.AddWithValue("@serial", track.Serial);
            command.Parameters.AddWithValue("@updatedAtUtc", ToStorageTime(track.UpdatedAtUtc));
            command.Parameters.AddWithValue("@payload", JsonSerializer.Serialize(track, _jsonOptions));
            return command.ExecuteNonQuery() > 0;
        }
    }

    public IReadOnlyList<SondeTelemetrySnapshot> GetCurrentSondeTracks(DateTimeOffset utcNow, TimeSpan staleAfter)
    {
        lock (_gate)
        {
            using var command = _connection.CreateCommand();
            command.CommandText = """
                SELECT payload FROM sonde_tracks
                WHERE updated_at_utc >= @cutoff
                ORDER BY serial;
                """;
            command.Parameters.AddWithValue("@cutoff", ToStorageTime(utcNow - staleAfter));

            return ReadPayloads<SondeTelemetrySnapshot>(command);
        }
    }

    public void SaveSondePosition(SondePositionSample sample)
    {
        lock (_gate)
        {
            using var transaction = _connection.BeginTransaction();

            using (var insertCommand = _connection.CreateCommand())
            {
                insertCommand.Transaction = transaction;
                insertCommand.CommandText = """
                    INSERT INTO sonde_positions (serial, recorded_at_utc, payload)
                    VALUES (@serial, @recordedAtUtc, @payload);
                    """;
                insertCommand.Parameters.AddWithValue("@serial", sample.Serial);
                insertCommand.Parameters.AddWithValue("@recordedAtUtc", ToStorageTime(sample.RecordedAtUtc));
                insertCommand.Parameters.AddWithValue("@payload", JsonSerializer.Serialize(sample, _jsonOptions));
                insertCommand.ExecuteNonQuery();
            }

            using (var trimCommand = _connection.CreateCommand())
            {
                trimCommand.Transaction = transaction;
                trimCommand.CommandText = """
                    DELETE FROM sonde_positions
                    WHERE serial = @serial
                    AND id NOT IN (
                        SELECT id FROM sonde_positions
                        WHERE serial = @serial
                        ORDER BY recorded_at_utc DESC
                        LIMIT @cap
                    );
                    """;
                trimCommand.Parameters.AddWithValue("@serial", sample.Serial);
                trimCommand.Parameters.AddWithValue("@cap", MaximumPositionSamplesPerAircraft);
                trimCommand.ExecuteNonQuery();
            }

            transaction.Commit();
        }
    }

    public IReadOnlyList<SondePositionSample> GetSondePositionHistory(string serial, int limit)
    {
        var boundedLimit = Math.Clamp(limit, 1, MaximumPositionSamplesPerAircraft);

        lock (_gate)
        {
            using var command = _connection.CreateCommand();
            command.CommandText = """
                SELECT payload FROM sonde_positions
                WHERE serial = @serial
                ORDER BY recorded_at_utc DESC
                LIMIT @limit;
                """;
            command.Parameters.AddWithValue("@serial", serial);
            command.Parameters.AddWithValue("@limit", boundedLimit);

            var samples = ReadPayloads<SondePositionSample>(command);
            samples.Reverse();
            return samples;
        }
    }

    public bool SaveRemoteIdObservation(RemoteIdObservation observation) => SaveRemoteIdObservationBatch([observation]) == 1;

    /// <summary>
    /// Saves the observations in one transaction and trims to the newest
    /// <see cref="MaximumRemoteIdObservations"/> once. Counts only the new observations still
    /// kept afterwards: one older than everything kept is trimmed straight away, so it isn't saved.
    /// </summary>
    public int SaveRemoteIdObservationBatch(IReadOnlyList<RemoteIdObservation> observations)
    {
        if (observations.Count == 0)
        {
            return 0;
        }

        lock (_gate)
        {
            using var transaction = _connection.BeginTransaction();
            using var insertCommand = _connection.CreateCommand();
            insertCommand.Transaction = transaction;
            insertCommand.CommandText = """
                INSERT OR IGNORE INTO remote_id_observations (observation_id, received_at_utc, payload)
                VALUES (@id, @receivedAtUtc, @payload);
                """;
            var idParameter = insertCommand.Parameters.Add("@id", SqliteType.Text);
            var receivedAtParameter = insertCommand.Parameters.Add("@receivedAtUtc", SqliteType.Text);
            var payloadParameter = insertCommand.Parameters.Add("@payload", SqliteType.Text);
            var inserted = new List<string>();

            foreach (var observation in observations)
            {
                idParameter.Value = observation.Id;
                receivedAtParameter.Value = ToStorageTime(observation.ReceivedAtUtc);
                payloadParameter.Value = JsonSerializer.Serialize(observation, _jsonOptions);

                if (insertCommand.ExecuteNonQuery() > 0)
                {
                    inserted.Add(observation.Id);
                }
            }

            var kept = inserted.Count;

            if (inserted.Count > 0)
            {
                using var trimCommand = _connection.CreateCommand();
                trimCommand.Transaction = transaction;
                trimCommand.CommandText = """
                    DELETE FROM remote_id_observations
                    WHERE observation_id IN (
                        SELECT observation_id FROM remote_id_observations
                        ORDER BY received_at_utc DESC, observation_id DESC
                        LIMIT -1 OFFSET @maximum
                    );
                    """;
                trimCommand.Parameters.AddWithValue("@maximum", MaximumRemoteIdObservations);

                if (trimCommand.ExecuteNonQuery() > 0)
                {
                    using var existsCommand = _connection.CreateCommand();
                    existsCommand.Transaction = transaction;
                    existsCommand.CommandText = "SELECT EXISTS(SELECT 1 FROM remote_id_observations WHERE observation_id = @id);";
                    var existsParameter = existsCommand.Parameters.Add("@id", SqliteType.Text);
                    kept = inserted.Count(id =>
                    {
                        existsParameter.Value = id;
                        return Convert.ToInt64(existsCommand.ExecuteScalar(), CultureInfo.InvariantCulture) == 1;
                    });
                }
            }

            transaction.Commit();
            return kept;
        }
    }

    public IReadOnlyList<RemoteIdObservation> GetRecentRemoteIdObservations(int limit)
    {
        var boundedLimit = Math.Clamp(limit, 1, MaximumRemoteIdObservations);

        lock (_gate)
        {
            using var command = _connection.CreateCommand();
            command.CommandText = """
                SELECT payload FROM remote_id_observations
                ORDER BY received_at_utc DESC, observation_id DESC
                LIMIT @limit;
                """;
            command.Parameters.AddWithValue("@limit", boundedLimit);
            return ReadPayloads<RemoteIdObservation>(command);
        }
    }

    public StorageSnapshot GetSnapshot(DateTimeOffset checkedAtUtc)
    {
        lock (_gate)
        {
            return new StorageSnapshot(
                _databasePath,
                CountRows("messages"),
                CountRows("aircraft_tracks"),
                CountRows("import_diagnostics"),
                GetBytesUsed(),
                checkedAtUtc,
                CountRows("aircraft_positions"),
                CountRows("remote_id_observations"));
        }
    }

    /// <summary>
    /// Deletes in chunks, taking the store's lock for one chunk at a time: a large first run
    /// would otherwise hold it for minutes, and every save (and with it ingestion) would wait.
    /// </summary>
    public StorageRetentionResult ApplyRetention(StorageRetentionPolicy policy, DateTimeOffset utcNow)
    {
        var messageCutoff = ToStorageTime(StorageRules.RetentionCutoff(utcNow, policy.MessageRetentionDays));
        var trackCutoff = ToStorageTime(StorageRules.RetentionCutoff(utcNow, policy.TrackRetentionDays));
        var diagnosticCutoff = ToStorageTime(StorageRules.RetentionCutoff(utcNow, policy.DiagnosticRetentionDays));

        var messagesRemoved = DeleteWhereBefore("messages", "received_at_utc", messageCutoff);
        var tracksRemoved = DeleteWhereBefore("aircraft_tracks", "updated_at_utc", trackCutoff);
        var diagnosticsRemoved = DeleteWhereBefore("import_diagnostics", "occurred_at_utc", diagnosticCutoff);
        DeleteWhereBefore("aircraft_positions", "recorded_at_utc", trackCutoff);
        DeleteWhereBefore("sonde_tracks", "updated_at_utc", trackCutoff);
        DeleteWhereBefore("sonde_positions", "recorded_at_utc", trackCutoff);
        var remoteIdObservationsRemoved = DeleteWhereBefore("remote_id_observations", "received_at_utc", trackCutoff);
        ReclaimFreeSpace();

        return new StorageRetentionResult(messagesRemoved, tracksRemoved, diagnosticsRemoved, utcNow, remoteIdObservationsRemoved);
    }

    /// <summary>
    /// Exports through a connection of its own inside one read transaction: a consistent copy
    /// that doesn't hold the store's lock, so ingestion carries on meanwhile (WAL lets readers
    /// and the writer work side by side). The files are written to a staging folder and swapped
    /// in at the end, so a failed export leaves the previous one of that name intact.
    /// </summary>
    public StorageExportResult ExportSnapshot(string exportName, DateTimeOffset exportedAtUtc)
    {
        var exportsRoot = Path.Combine(Path.GetDirectoryName(_databasePath)!, "exports");
        var safeName = StorageRules.SafeExportName(exportName);
        var exportPath = Path.Combine(exportsRoot, safeName);
        var stagingPath = Path.Combine(exportsRoot, $".{safeName}.{Guid.NewGuid():N}.partial");
        Directory.CreateDirectory(stagingPath);

        try
        {
            int messageCount, trackCount, diagnosticCount, remoteIdObservationCount;

            using (var connection = new SqliteConnection($"Data Source={_databasePath};Mode=ReadOnly;Pooling=False"))
            {
                connection.Open();
                using var transaction = connection.BeginTransaction(deferred: true);
                messageCount = ExportTable(connection, transaction, "messages", Path.Combine(stagingPath, "messages.jsonl"));
                trackCount = ExportTable(connection, transaction, "aircraft_tracks", Path.Combine(stagingPath, "aircraft-tracks.jsonl"));
                diagnosticCount = ExportTable(connection, transaction, "import_diagnostics", Path.Combine(stagingPath, "import-diagnostics.jsonl"));
                ExportTable(connection, transaction, "aircraft_positions", Path.Combine(stagingPath, "aircraft-positions.jsonl"));
                ExportTable(connection, transaction, "sonde_tracks", Path.Combine(stagingPath, "sonde-tracks.jsonl"));
                ExportTable(connection, transaction, "sonde_positions", Path.Combine(stagingPath, "sonde-positions.jsonl"));
                remoteIdObservationCount = ExportTable(connection, transaction, "remote_id_observations", Path.Combine(stagingPath, "remote-id-observations.jsonl"));
                transaction.Commit();
            }

            ReplaceDirectory(stagingPath, exportPath);
            return new StorageExportResult(exportPath, messageCount, trackCount, diagnosticCount, exportedAtUtc, remoteIdObservationCount);
        }
        catch
        {
            TryDeleteDirectory(stagingPath);
            throw;
        }
    }

    private static void ReplaceDirectory(string source, string destination)
    {
        if (!Directory.Exists(destination))
        {
            Directory.Move(source, destination);
            return;
        }

        var previous = $"{destination}.{Guid.NewGuid():N}.old";
        Directory.Move(destination, previous);
        Directory.Move(source, destination);
        TryDeleteDirectory(previous);
    }

    private static void TryDeleteDirectory(string path)
    {
        try
        {
            if (Directory.Exists(path))
            {
                Directory.Delete(path, recursive: true);
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // Left behind for the operator; the export itself is unaffected.
        }
    }

    private static int ExportTable(SqliteConnection connection, SqliteTransaction transaction, string tableName, string destinationPath)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = $"SELECT payload FROM {tableName};";
        using var reader = command.ExecuteReader();
        using var writer = new StreamWriter(destinationPath, append: false);
        var count = 0;

        while (reader.Read())
        {
            writer.WriteLine(reader.GetString(0));
            count++;
        }

        return count;
    }

    private long CountRows(string tableName)
    {
        using var command = _connection.CreateCommand();
        command.CommandText = $"SELECT COUNT(*) FROM {tableName};";
        return (long)(command.ExecuteScalar() ?? 0L);
    }

    private int DeleteWhereBefore(string tableName, string columnName, string cutoffIso)
    {
        var total = 0;

        while (true)
        {
            int removed;

            lock (_gate)
            {
                using var command = _connection.CreateCommand();
                command.CommandText = $"""
                    DELETE FROM {tableName} WHERE rowid IN (
                        SELECT rowid FROM {tableName} WHERE {columnName} < @cutoff LIMIT {RetentionChunkRows}
                    );
                    """;
                command.Parameters.AddWithValue("@cutoff", cutoffIso);
                removed = command.ExecuteNonQuery();
            }

            total += removed;

            if (removed < RetentionChunkRows)
            {
                return total;
            }
        }
    }

    /// <summary>
    /// Gives the pages retention freed back to the disk, so the file doesn't stay at its
    /// largest size for good. With incremental auto-vacuum this is done a chunk at a time under
    /// the lock; a database created before that setting gets one full VACUUM (which also turns
    /// the setting on) once at least a quarter of it is free.
    /// </summary>
    private void ReclaimFreeSpace()
    {
        try
        {
            long autoVacuum, freePages, totalPages;

            lock (_gate)
            {
                autoVacuum = ReadPragma("auto_vacuum");
                freePages = ReadPragma("freelist_count");
                totalPages = ReadPragma("page_count");
            }

            if (autoVacuum == IncrementalAutoVacuum)
            {
                while (freePages > 0)
                {
                    lock (_gate)
                    {
                        using var command = _connection.CreateCommand();
                        command.CommandText = $"PRAGMA incremental_vacuum({VacuumChunkPages});";
                        command.ExecuteNonQuery();
                        var remaining = ReadPragma("freelist_count");

                        if (remaining >= freePages)
                        {
                            return;
                        }

                        freePages = remaining;
                    }
                }
            }
            else if (freePages >= MinimumPagesForFullVacuum && freePages * 4 >= totalPages)
            {
                lock (_gate)
                {
                    using var command = _connection.CreateCommand();
                    command.CommandText = "VACUUM;";
                    command.ExecuteNonQuery();
                }
            }
        }
        catch (SqliteException exception)
        {
            // Only disk space is at stake; retention itself has already succeeded.
            System.Diagnostics.Trace.TraceWarning($"AeroHub could not reclaim free space in the database: {exception.Message}");
        }
    }

    private long ReadPragma(string name)
    {
        using var command = _connection.CreateCommand();
        command.CommandText = $"PRAGMA {name};";
        return Convert.ToInt64(command.ExecuteScalar(), System.Globalization.CultureInfo.InvariantCulture);
    }

    private List<T> ReadPayloads<T>(SqliteCommand command)
    {
        var results = new List<T>();
        using var reader = command.ExecuteReader();

        while (reader.Read())
        {
            var record = JsonSerializer.Deserialize<T>(reader.GetString(0), _jsonOptions);

            if (record is not null)
            {
                results.Add(record);
            }
        }

        return results;
    }

    private long GetBytesUsed()
    {
        var total = 0L;

        foreach (var suffix in new[] { "", "-wal", "-shm" })
        {
            var path = _databasePath + suffix;

            if (File.Exists(path))
            {
                total += new FileInfo(path).Length;
            }
        }

        return total;
    }

    public void Dispose()
    {
        // Under the lock: a background track save may be mid-transaction, and closing the
        // connection under it fails that save (and the dispose) with a rollback error.
        lock (_gate)
        {
            _connection.Dispose();
        }
    }
}
