using System.Net.Http.Json;
using System.Text.Json;
using AeroHub.Contracts;
using AeroHub.Core;
using AeroHub.Decoders.Acars;
using AeroHub.Infrastructure;
using Microsoft.Data.Sqlite;

namespace AeroHub.Api.Tests;

public class DataIntegrityTests
{
    private static readonly DateTimeOffset FixtureNow = new(2026, 9, 11, 14, 25, 0, TimeSpan.Zero);

    [Fact]
    public async Task Messages_and_diagnostics_persist_across_restart_without_id_collisions()
    {
        using var directory = new TemporaryDirectory();
        var databasePath = Path.Combine(directory.Path, "aerohub.db");

        using (var firstRunStore = new SqliteRecordStore(databasePath))
        {
            var result = await CreateImportManager(firstRunStore).StartImportAsync("local-acars-ndjson");
            Assert.Equal(2, result.AcceptedRecords);
        }

        using var secondRunStore = new SqliteRecordStore(databasePath);
        var diagnosticsBefore = secondRunStore.GetSnapshot(FixtureNow).ImportDiagnosticCount;
        var secondResult = await CreateImportManager(secondRunStore).StartImportAsync("local-acars-ndjson");

        var messages = secondRunStore.GetRecentMessages(50);
        Assert.Equal(2, secondResult.AcceptedRecords);
        Assert.Equal(4, messages.Count);
        Assert.Equal(4, messages.Select(message => message.Id).Distinct().Count());
        Assert.True(secondRunStore.GetSnapshot(FixtureNow).ImportDiagnosticCount > diagnosticsBefore);
    }

    [Fact]
    public void Message_sequence_continues_after_the_highest_persisted_sequence()
    {
        using var directory = new TemporaryDirectory();
        using var store = new SqliteRecordStore(Path.Combine(directory.Path, "aerohub.db"));
        store.SaveMessage(CreateMessage("m-41", 41));

        Assert.Equal(42, new MessageSequence(store).Next());
        Assert.Equal(1, new MessageSequence().Next());
    }

    [Fact]
    public void A_squawk_change_at_the_same_position_time_is_saved_and_survives_a_restart()
    {
        using var directory = new TemporaryDirectory();
        var databasePath = Path.Combine(directory.Path, "aerohub.db");
        var heardAt = DateTimeOffset.UtcNow;
        var clock = new FixedClock(heardAt);

        using (var recordStore = new SqliteRecordStore(databasePath))
        {
            // Disposed before the record store, as the app does, so queued saves are written.
            using var tracks = new InMemoryAircraftTrackStore(clock, recordStore);
            Assert.True(tracks.Upsert(CreateTrack("A1B2C3", heardAt) with { Squawk = "7700" }));

            // The position stalls; the emergency ends.
            Assert.True(tracks.UpdateStatus("A1B2C3", "1200", "none"));
        }

        using var reopened = new SqliteRecordStore(databasePath);
        var restored = Assert.Single(new InMemoryAircraftTrackStore(clock, reopened).GetCurrentTracks());
        Assert.Equal("1200", restored.Squawk);
        Assert.Equal(heardAt, restored.UpdatedAtUtc);
    }

    [Fact]
    public void Saved_alerts_come_back_in_order_from_both_stores()
    {
        using var directory = new TemporaryDirectory();
        var at = new DateTimeOffset(2026, 12, 4, 12, 0, 0, TimeSpan.Zero);
        AircraftAlert[] alerts =
        [
            new("alert-1-2", "A1B2C3", "emergency", "Critical", "Squawk 7700: general emergency", "7700", null, "AAL123", null, 33.1, -96.7, 9000, at, at.AddMinutes(5)),
            new("alert-1-1", "D4E5F6", "radio-failure", "Warning", "Squawk 7600: radio failure", "7600", null, null, null, null, null, null, at, at, at.AddMinutes(1), "reported-normal"),
        ];
        var databasePath = Path.Combine(directory.Path, "aerohub.db");
        var jsonlPath = Path.Combine(directory.Path, "jsonl");

        using (var sqlite = new SqliteRecordStore(databasePath))
        {
            sqlite.SaveAlerts(alerts);
            sqlite.SaveAlerts(alerts);
        }

        new JsonlRecordStore(jsonlPath).SaveAlerts(alerts);

        using var reopened = new SqliteRecordStore(databasePath);
        Assert.Equal(alerts, reopened.GetSavedAlerts());
        Assert.Equal(alerts, new JsonlRecordStore(jsonlPath).GetSavedAlerts());
    }

    [Fact]
    public void A_corrupt_aircraft_database_leaves_lookups_empty_instead_of_failing()
    {
        using var directory = new TemporaryDirectory();
        var path = Path.Combine(directory.Path, "aircraft.csv.gz");
        File.WriteAllBytes(path, [0x1f, 0x8b, 0x08, 0x00, 0xde, 0xad, 0xbe, 0xef, 0x00, 0x00, 0x01, 0x02]);
        var lookup = new AircraftRegistryLookup(path);

        Assert.False(lookup.TryLookup("A1B2C3", out _));
        Assert.False(lookup.TryLookup("A1B2C3", out _));
    }

    [Fact]
    public void Settings_entries_without_an_id_are_dropped_so_the_next_start_still_works()
    {
        using var directory = new TemporaryDirectory();
        var store = new JsonSettingsStore(directory.Path);

        store.UpdateSettings(current => current with
        {
            Feeders = [null!, new FeederSettings(null!, null!, 0, null!, AutoStart: true), .. current.Feeders],
            FrequencyProfiles = [null!, new LocalFrequencyProfileSetting("p1", "Profile", 130.0, null!)],
            ExternalDecoders = [null!],
        });

        var reloaded = new JsonSettingsStore(directory.Path).GetSettings();
        Assert.All(reloaded.Feeders, feeder => Assert.False(string.IsNullOrWhiteSpace(feeder.FeederId)));
        Assert.Equal(2, reloaded.Feeders.Count);
        Assert.Empty(Assert.Single(reloaded.FrequencyProfiles).Tags);
        Assert.Empty(reloaded.ExternalDecoders!);
        using var feeders = new FeederManager(new SystemClock(), settingsStore: new JsonSettingsStore(directory.Path));
        Assert.NotEmpty(feeders.GetFeeders());
    }

    [Fact]
    public void The_jsonl_store_also_replaces_a_track_saved_with_the_same_time()
    {
        using var directory = new TemporaryDirectory();
        var store = new JsonlRecordStore(directory.Path);
        var at = DateTimeOffset.UtcNow;

        Assert.True(store.SaveTrack(CreateTrack("A1B2C3", at) with { Squawk = "7700" }));
        Assert.True(store.SaveTrack(CreateTrack("A1B2C3", at) with { Squawk = "1200" }));

        Assert.Equal("1200", Assert.Single(store.GetCurrentTracks(at, TimeSpan.FromMinutes(15))).Squawk);
    }

    [Fact]
    public void Sqlite_compares_timestamps_with_different_offsets_as_moments_in_time()
    {
        using var directory = new TemporaryDirectory();
        using var store = new SqliteRecordStore(Path.Combine(directory.Path, "aerohub.db"));

        // 16:00+02:00 is 14:00Z: textually "later" than 15:30Z but actually earlier.
        var earlier = CreateTrack("A1B2C3", new DateTimeOffset(2026, 9, 11, 16, 0, 0, TimeSpan.FromHours(2)));
        var later = CreateTrack("A1B2C3", new DateTimeOffset(2026, 9, 11, 15, 30, 0, TimeSpan.Zero));

        Assert.True(store.SaveTrack(earlier));
        Assert.True(store.SaveTrack(later));
        Assert.False(store.SaveTrack(earlier));

        var current = Assert.Single(store.GetCurrentTracks(new DateTimeOffset(2026, 9, 11, 15, 35, 0, TimeSpan.Zero), TimeSpan.FromMinutes(15)));
        Assert.Equal(later.UpdatedAtUtc, current.UpdatedAtUtc);
    }

    [Fact]
    public void Sqlite_migrates_legacy_rows_stored_with_non_utc_offsets()
    {
        using var directory = new TemporaryDirectory();
        var databasePath = Path.Combine(directory.Path, "aerohub.db");

        using (var store = new SqliteRecordStore(databasePath))
        {
            store.SaveTrack(CreateTrack("A1B2C3", FixtureNow));
        }

        using (var connection = new SqliteConnection($"Data Source={databasePath};Pooling=False"))
        {
            connection.Open();
            using var command = connection.CreateCommand();
            command.CommandText = "UPDATE aircraft_tracks SET updated_at_utc = '2026-09-11T16:25:00.0000000+02:00'; PRAGMA user_version = 0;";
            command.ExecuteNonQuery();
        }

        using (new SqliteRecordStore(databasePath))
        {
        }

        using var verify = new SqliteConnection($"Data Source={databasePath};Pooling=False");
        verify.Open();
        using var select = verify.CreateCommand();
        select.CommandText = "SELECT updated_at_utc FROM aircraft_tracks;";
        Assert.Equal("2026-09-11T14:25:00.0000000+00:00", select.ExecuteScalar());
    }

    [Fact]
    public async Task Future_timestamps_are_quarantined_instead_of_pinning_tracks()
    {
        var clock = new FixedClock(new DateTimeOffset(2026, 9, 11, 13, 0, 0, TimeSpan.Zero));
        var sondeStore = new InMemorySondeTrackStore(clock);
        var manager = new FileNdjsonImportManager(new InMemoryMessageBus(), clock, new AcarsMessageParser(), new InMemoryAircraftTrackStore(clock), new NullAircraftRegistryLookup(), sondeTrackStore: sondeStore);

        var result = await manager.StartImportAsync("local-radiosonde-json");

        Assert.Equal(0, result.AcceptedRecords);
        Assert.Empty(sondeStore.GetCurrentTracks());
        Assert.Contains(manager.GetDiagnostics(50), diagnostic => diagnostic.Code == "IMPORT_TIMESTAMP_IN_FUTURE");
    }

    [Fact]
    public async Task Failed_import_ends_in_failed_state_and_can_run_again()
    {
        var clock = new FixedClock(FixtureNow);
        var manager = new FileNdjsonImportManager(new InMemoryMessageBus(), clock, new AcarsMessageParser(), new InMemoryAircraftTrackStore(clock), new NullAircraftRegistryLookup());

        // No sonde store is configured, so this import throws.
        await Assert.ThrowsAsync<InvalidOperationException>(() => manager.StartImportAsync("local-radiosonde-json"));

        var state = manager.GetImports().Single(import => import.Id == "local-radiosonde-json");
        Assert.Equal(SourceState.Failed, state.State);
        Assert.Contains(manager.GetDiagnostics(10), diagnostic => diagnostic.Code == "IMPORT_FAILED");

        var again = await Assert.ThrowsAsync<InvalidOperationException>(() => manager.StartImportAsync("local-radiosonde-json"));
        Assert.DoesNotContain("already running", again.Message);
    }

    [Fact]
    public async Task Concurrent_start_of_the_same_import_is_rejected()
    {
        var clock = new FixedClock(FixtureNow);
        var messageBus = new InMemoryMessageBus();
        using var firstMessageSeen = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        messageBus.MessageReceived += (_, _) =>
        {
            firstMessageSeen.Set();
            release.Wait(TimeSpan.FromSeconds(10));
        };
        var manager = new FileNdjsonImportManager(messageBus, clock, new AcarsMessageParser(), new InMemoryAircraftTrackStore(clock), new NullAircraftRegistryLookup());

        var firstRun = Task.Run(() => manager.StartImportAsync("local-acars-ndjson"));
        Assert.True(firstMessageSeen.Wait(TimeSpan.FromSeconds(10)));

        var exception = await Assert.ThrowsAsync<InvalidOperationException>(() => manager.StartImportAsync("local-acars-ndjson"));
        Assert.Contains("already running", exception.Message);

        release.Set();
        Assert.Equal(2, (await firstRun).AcceptedRecords);
    }

    [Fact]
    public void Persisted_tracks_survive_the_first_live_update_after_restart()
    {
        using var directory = new TemporaryDirectory();
        using var store = new SqliteRecordStore(Path.Combine(directory.Path, "aerohub.db"));
        var clock = new FixedClock(FixtureNow);

        using (var firstRun = new InMemoryAircraftTrackStore(clock, store))
        {
            firstRun.Upsert(CreateTrack("A1B2C3", FixtureNow.AddMinutes(-2)));
        }

        using var restarted = new InMemoryAircraftTrackStore(clock, store);
        Assert.True(restarted.Upsert(CreateTrack("D4E5F6", FixtureNow.AddMinutes(-1))));

        var tracks = restarted.GetCurrentTracks();
        Assert.Contains(tracks, track => track.AircraftIdentifier == "A1B2C3");
        Assert.Contains(tracks, track => track.AircraftIdentifier == "D4E5F6");

        // The out-of-order check also sees the restored track.
        Assert.False(restarted.Upsert(CreateTrack("A1B2C3", FixtureNow.AddMinutes(-5))));
    }

    [Fact]
    public void Stale_track_timeout_setting_is_honored()
    {
        using var directory = new TemporaryDirectory();
        var settings = new JsonSettingsStore(directory.Path);
        var clock = new FixedClock(FixtureNow);
        var trackStore = new InMemoryAircraftTrackStore(clock, settingsStore: settings);
        trackStore.Upsert(CreateTrack("A1B2C3", FixtureNow.AddMinutes(-30)));

        Assert.Empty(trackStore.GetCurrentTracks());

        settings.UpdateSettings(settings.GetSettings() with { StaleTrackTimeoutMinutes = 60 });
        trackStore.Upsert(CreateTrack("A1B2C3", FixtureNow.AddMinutes(-30)));

        Assert.Single(trackStore.GetCurrentTracks());
    }

    [Fact]
    public async Task Message_bus_restores_persisted_messages_after_restart()
    {
        using var directory = new TemporaryDirectory();
        using var store = new SqliteRecordStore(Path.Combine(directory.Path, "aerohub.db"));
        await new InMemoryMessageBus(store).PublishAsync(CreateMessage("before-restart", 1));

        var restarted = new InMemoryMessageBus(store);
        await restarted.PublishAsync(CreateMessage("after-restart", 2));

        var recent = restarted.GetRecent(10);
        Assert.Equal(["after-restart", "before-restart"], recent.Select(message => message.Id));
    }

    [Fact]
    public void Readsb_native_field_names_are_accepted()
    {
        var options = new JsonSerializerOptions(JsonSerializerDefaults.Web);
        var airborne = JsonSerializer.Deserialize<AdsbAircraftImportRecord>(
            """{"hex":"a1b2c3","alt_baro":34000,"seen_pos":2.5,"t":"B738","r":"N123AB","lat":44.8,"lon":-93.2}""",
            options)!;
        var onGround = JsonSerializer.Deserialize<AdsbAircraftImportRecord>("""{"hex":"a1b2c3","alt_baro":"ground"}""", options)!;
        var camelCase = JsonSerializer.Deserialize<AdsbAircraftImportRecord>("""{"hex":"a1b2c3","altBaro":12000,"seenPos":1}""", options)!;

        Assert.Equal(34000, airborne.AltitudeFeet);
        Assert.Equal(2.5, airborne.SeenPositionSeconds);
        Assert.Equal("B738", airborne.EffectiveAircraftType);
        Assert.Equal("N123AB", airborne.EffectiveRegistration);
        Assert.Null(onGround.AltitudeFeet);
        Assert.Equal(12000, camelCase.AltitudeFeet);
        Assert.Equal(1, camelCase.SeenPositionSeconds);
    }

    [Theory]
    [InlineData("..", "snapshot")]
    [InlineData(".", "snapshot")]
    [InlineData("", "snapshot")]
    [InlineData("nightly", "nightly")]
    [InlineData("a/b\\c", "a-b-c")]
    public void Export_names_cannot_target_the_live_store_folder(string input, string expected)
    {
        Assert.Equal(expected, StorageRules.SafeExportName(input));
    }

    [Theory]
    [InlineData(int.MaxValue)]
    [InlineData(int.MinValue)]
    [InlineData(0)]
    public void Retention_cutoff_never_throws_for_extreme_inputs(int days)
    {
        var cutoff = StorageRules.RetentionCutoff(FixtureNow, days);
        Assert.True(cutoff < FixtureNow);
    }

    private static FileNdjsonImportManager CreateImportManager(IRecordStore store)
    {
        var clock = new FixedClock(FixtureNow);
        return new FileNdjsonImportManager(
            new InMemoryMessageBus(store),
            clock,
            new AcarsMessageParser(),
            new InMemoryAircraftTrackStore(clock, store),
            new NullAircraftRegistryLookup(),
            store,
            messageSequence: new MessageSequence(store));
    }

    private static NormalizedAviationMessage CreateMessage(string id, long sequence)
    {
        return new NormalizedAviationMessage(
            id,
            sequence,
            FixtureNow,
            AviationMessageKind.Acars,
            "test",
            null,
            null,
            "VHF ACARS",
            136.8,
            ParserConfidence.Observed,
            CreateProvenance(FixtureNow),
            "raw",
            []);
    }

    private static AircraftTrackSnapshot CreateTrack(string identifier, DateTimeOffset updatedAtUtc)
    {
        return new AircraftTrackSnapshot(
            identifier,
            updatedAtUtc,
            44.881,
            -93.221,
            34000,
            "test-source",
            ParserConfidence.Observed,
            "AAL123",
            432.5,
            88.2,
            "Imported ADS-B/readsb",
            $"adsb-{identifier}",
            false,
            CreateProvenance(updatedAtUtc));
    }

    private static IngestionProvenance CreateProvenance(DateTimeOffset timestamp)
    {
        return new IngestionProvenance(
            IngestionPath.ImportedDecodedData,
            "test-source",
            "Test source",
            "readsb",
            "application/x-ndjson",
            "DataIntegrityTests",
            "0.1.0",
            timestamp,
            timestamp,
            "test:1");
    }

    private sealed class FixedClock(DateTimeOffset utcNow) : IClock
    {
        public DateTimeOffset UtcNow { get; } = utcNow;
    }

    private sealed class NullAircraftRegistryLookup : IAircraftRegistryLookup
    {
        public bool TryLookup(string hexAddress, out AircraftRegistryEntry entry)
        {
            entry = default;
            return false;
        }
    }

    private sealed class TemporaryDirectory : IDisposable
    {
        public string Path { get; } = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "aerohub-tests", Guid.NewGuid().ToString("N"));

        public TemporaryDirectory()
        {
            Directory.CreateDirectory(Path);
        }

        public void Dispose()
        {
            try
            {
                Directory.Delete(Path, recursive: true);
            }
            catch (IOException)
            {
            }
        }
    }
}

public class DataDirectoryTests(AeroHubApiFactory factory) : IClassFixture<AeroHubApiFactory>
{
    [Fact]
    public async Task Api_stores_data_in_the_configured_data_directory()
    {
        using var client = factory.CreateClient();

        var snapshot = await client.GetFromJsonAsync<JsonElement>("/api/storage");
        var storePath = snapshot.GetProperty("rootPath").GetString();

        Assert.NotNull(storePath);
        Assert.StartsWith(factory.DataDirectory, storePath, StringComparison.OrdinalIgnoreCase);
    }
}
