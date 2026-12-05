using System.Net;
using System.Net.Sockets;
using AeroHub.Api.Services;
using AeroHub.Contracts;
using AeroHub.Core;
using AeroHub.Decoders.Acars;
using AeroHub.Infrastructure;
using AeroHub.Infrastructure.Imports;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;

namespace AeroHub.Api.Tests;

public class DecoderDuplicateAgeTests
{
    private static readonly ImportSourceDefinition Source = new("dumpvdl2", "dumpvdl2", "vdl2", "live", "application/json");

    [Fact]
    public async Task A_repeated_frame_is_a_duplicate_only_within_the_age_limit()
    {
        var clock = new ManualClock(DateTimeOffset.UtcNow);
        var mapper = new ExternalDecoderImportMapper(
            new InMemoryMessageBus(), clock, new AcarsMessageParser(), new InMemoryAircraftTrackStore(clock), new MessageSequence(), "dumpvdl2",
            duplicateWindow: 500, duplicateMaxAge: TimeSpan.FromMinutes(2));

        // A ground station's squitter: no aircraft, no message number, the same text each time.
        Assert.True((await mapper.MapAsync(Squitter(), Context(1), CancellationToken.None)).Accepted);
        clock.UtcNow = clock.UtcNow.AddSeconds(30);
        Assert.False((await mapper.MapAsync(Squitter(), Context(2), CancellationToken.None)).Accepted);

        clock.UtcNow = clock.UtcNow.AddMinutes(5);
        Assert.True((await mapper.MapAsync(Squitter(), Context(3), CancellationToken.None)).Accepted);
    }

    private static ExternalDecoderRecord Squitter() => new(
        "GS squitter LFPG", AviationMessageKind.Acars, "VDL2", "dumpvdl2", "application/json", null, null, "Uplink", true, null, 136.975);

    private static ImportRecordContext Context(int line) => new(Source, "dumpvdl2:stdout", line);
}

public class RemoteIdFallbackIdTests
{
    [Fact]
    public async Task Observations_without_an_id_get_different_ids_in_different_uploads()
    {
        var clock = new SystemClock();
        var observations = new InMemoryRemoteIdObservationStore();
        var source = new ImportSourceDefinition("remote-id", "Remote ID", "remote-id", "upload", "application/x-ndjson");
        var record = System.Text.Json.JsonSerializer.Deserialize<RemoteIdDroneImportRecord>(
            """{"UasId":"1581F5FJ","MessageType":"BasicId"}""")!;

        await new RemoteIdImportMapper(clock, new InMemoryAircraftTrackStore(clock), observations).MapAsync(record, new ImportRecordContext(source, "upload:a.ndjson", 1), CancellationToken.None);
        await new RemoteIdImportMapper(clock, new InMemoryAircraftTrackStore(clock), observations).MapAsync(record, new ImportRecordContext(source, "upload:b.ndjson", 1), CancellationToken.None);

        var ids = observations.GetRecent(10).Select(observation => observation.Id).ToArray();
        Assert.Equal(2, ids.Length);
        Assert.Equal(2, ids.Distinct().Count());
    }
}

public class TrackSaveFailureTests
{
    [Fact]
    public async Task A_flush_after_a_failed_save_reports_it_and_the_next_one_succeeds()
    {
        var store = new FlakyTrackStore { Fail = true };
        using var writer = new TrackPersistenceWriter(store);

        writer.Enqueue(TrackFixtures.Track("A1B2C3", DateTimeOffset.UtcNow), null);
        await Assert.ThrowsAsync<IOException>(() => writer.FlushAsync());

        store.Fail = false;
        writer.Enqueue(TrackFixtures.Track("A1B2C3", DateTimeOffset.UtcNow.AddSeconds(1)), null);
        await writer.FlushAsync();
        Assert.Equal(1, store.Saved);
    }

    [Fact]
    public async Task The_history_flush_gives_up_after_its_timeout()
    {
        var never = new TaskCompletionSource();
        var trackStore = new StuckFlushTrackStore(never.Task);

        var flushed = await TrackFlush.TryAsync(trackStore, TimeSpan.FromMilliseconds(50), CancellationToken.None);

        Assert.False(flushed);
    }

    private sealed class FlakyTrackStore : IRecordStore
    {
        public bool Fail { get; set; }

        public int Saved { get; private set; }

        public void SaveTrackBatch(IReadOnlyList<AircraftTrackSnapshot> tracks, IReadOnlyList<AircraftPositionSample> positions)
        {
            if (Fail)
            {
                throw new IOException("database is locked");
            }

            Saved += tracks.Count;
        }

        public void SaveMessage(NormalizedAviationMessage message) { }
        public IReadOnlyList<NormalizedAviationMessage> GetRecentMessages(int limit) => [];
        public long GetMaxMessageSequence() => 0;
        public bool SaveTrack(AircraftTrackSnapshot track) => true;
        public IReadOnlyList<AircraftTrackSnapshot> GetCurrentTracks(DateTimeOffset utcNow, TimeSpan staleAfter) => [];
        public void SaveImportDiagnostic(ImportDiagnostic diagnostic) { }
        public IReadOnlyList<ImportDiagnostic> GetImportDiagnostics(int limit) => [];
        public void SavePosition(AircraftPositionSample sample) { }
        public IReadOnlyList<AircraftPositionSample> GetPositionHistory(string aircraftIdentifier, int limit) => [];
        public bool SaveSondeTrack(SondeTelemetrySnapshot track) => true;
        public IReadOnlyList<SondeTelemetrySnapshot> GetCurrentSondeTracks(DateTimeOffset utcNow, TimeSpan staleAfter) => [];
        public void SaveSondePosition(SondePositionSample sample) { }
        public IReadOnlyList<SondePositionSample> GetSondePositionHistory(string serial, int limit) => [];
        public bool SaveRemoteIdObservation(RemoteIdObservation observation) => true;
        public IReadOnlyList<RemoteIdObservation> GetRecentRemoteIdObservations(int limit) => [];
        public StorageSnapshot GetSnapshot(DateTimeOffset checkedAtUtc) => throw new NotSupportedException();
        public StorageRetentionResult ApplyRetention(StorageRetentionPolicy policy, DateTimeOffset utcNow) => throw new NotSupportedException();
        public StorageExportResult ExportSnapshot(string exportName, DateTimeOffset exportedAtUtc) => throw new NotSupportedException();
    }

    private sealed class StuckFlushTrackStore(Task flush) : IAircraftTrackStore
    {
        public event EventHandler<AircraftTrackSnapshot>? TrackUpdated { add { } remove { } }

        public IReadOnlyList<AircraftTrackSnapshot> GetCurrentTracks() => [];

        public bool Upsert(AircraftTrackSnapshot track) => true;

        public Task FlushAsync() => flush;

        public event EventHandler? TracksPruned { add { } remove { } }

        public void PruneOlderThan(DateTimeOffset updatedBeforeUtc) { }
    }
}

public class StatusTimeRestartTests
{
    [Fact]
    public void A_restart_keeps_when_the_squawk_was_heard_so_an_older_report_cannot_bring_back_the_old_one()
    {
        using var directory = new TestDirectory();
        var now = DateTimeOffset.UtcNow;
        var clock = new FixedClock(now);
        var databasePath = Path.Combine(directory.Path, "aerohub.db");

        using (var store = new SqliteRecordStore(databasePath))
        {
            using var tracks = new InMemoryAircraftTrackStore(clock, store);
            tracks.Upsert(TrackFixtures.Track("A1B2C3", now.AddSeconds(-60)) with { Squawk = "1234" });

            // The squawk changes 50 s after the last position, with no newer position.
            Assert.True(tracks.UpdateStatus("A1B2C3", "7700", null, now.AddSeconds(-10)));
        }

        using (var store = new SqliteRecordStore(databasePath))
        {
            using var restarted = new InMemoryAircraftTrackStore(clock, store);

            // A lagging receiver's report from before the change.
            Assert.False(restarted.UpdateStatus("A1B2C3", "1234", null, now.AddSeconds(-30)));
            Assert.Equal("7700", restarted.GetCurrentTracks().Single().Squawk);
        }
    }
}

public class SqliteSpaceTests
{
    [Fact]
    public void A_new_database_hands_space_back_after_retention()
    {
        using var directory = new TestDirectory();
        var now = DateTimeOffset.UtcNow;
        var databasePath = Path.Combine(directory.Path, "aerohub.db");

        using (var store = new SqliteRecordStore(databasePath))
        {
            var old = Enumerable.Range(0, 6_000)
                .Select(i => new AircraftPositionSample($"OLD{i % 20:D3}", now.AddDays(-40).AddSeconds(i), 44.8, -93.2, null, null, null))
                .ToList();
            store.SaveTrackBatch([], old);
            store.ApplyRetention(new StorageRetentionPolicy(30, 30, 14), now);
        }

        using var connection = new SqliteConnection($"Data Source={databasePath};Mode=ReadOnly;Pooling=False");
        connection.Open();
        Assert.Equal(2L, Scalar(connection, "PRAGMA auto_vacuum;"));
        Assert.Equal(0L, Scalar(connection, "PRAGMA freelist_count;"));
    }

    private static long Scalar(SqliteConnection connection, string sql)
    {
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        return Convert.ToInt64(command.ExecuteScalar());
    }
}

public class SavedRtlFrequencyTests
{
    [Fact]
    public async Task A_saved_frequency_outside_the_tuning_range_is_refused_at_start()
    {
        var directory = Directory.CreateTempSubdirectory("aerohub-rtl-frequency-").FullName;

        try
        {
            var settings = new JsonSettingsStore(directory);
            settings.UpdateSettings(current => current with
            {
                HardwareSources = [new HardwareSourceSettings("rtl-tcp-local", 5000, 1_024_000, null, true, "127.0.0.1", FakeRtlTcpServer.FreePort())],
            });

            using var manager = new HardwareSourceManager(new SystemClock(), settings);
            var request = new HardwareSourceStartRequest("rtl-tcp-local", "wideband-rf-monitor", 1_024_000, 200_000, null, true, "127.0.0.1", FakeRtlTcpServer.FreePort(), null);

            var exception = await Assert.ThrowsAsync<InvalidOperationException>(() => manager.StartAsync(request));
            Assert.Contains("5000 MHz", exception.Message);
            Assert.NotEqual(SourceState.Online, manager.GetSources().Single(source => source.Id == "rtl-tcp-local").State);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }
}

public class OperatorErrorsTests
{
    [Fact]
    public async Task An_operator_error_is_a_400_but_a_disposed_service_is_not()
    {
        Assert.Equal(StatusCodes.Status400BadRequest, await StatusFor(new InvalidOperationException("Unknown feeder 'x'.")));
        await Assert.ThrowsAsync<ObjectDisposedException>(() => StatusFor(new ObjectDisposedException("SqliteConnection")));
    }

    private static async Task<int> StatusFor(Exception exception)
    {
        var app = new ApplicationBuilder(new ServiceCollection().BuildServiceProvider());
        app.UseOperatorErrors();
        app.Run(_ => throw exception);
        var context = new DefaultHttpContext { Response = { Body = new MemoryStream() } };

        await app.Build()(context);
        return context.Response.StatusCode;
    }
}

public sealed class SbsIdlePeerTests : IDisposable
{
    private readonly FeederManager _manager = new(new SystemClock(), new InMemoryAircraftTrackStore(new SystemClock()));

    public void Dispose() => _manager.Dispose();

    [Fact]
    public async Task A_reader_that_disconnects_while_nothing_is_sent_is_noticed()
    {
        var port = FakeRtlTcpServer.FreePort();
        await _manager.StartFeederAsync(new FeederStartRequest(FeederManager.SbsServerId, "127.0.0.1", port));

        using (var reader = new TcpClient())
        {
            await reader.ConnectAsync(IPAddress.Loopback, port);
            await WaitUntil(() => _manager.GetDiagnostics(20).Any(diagnostic => diagnostic.Code == "FEEDER_CLIENT_CONNECTED"));
        }

        // No aircraft flow, so no write fails; only the read sees the close.
        await WaitUntil(() => _manager.GetDiagnostics(20).Any(diagnostic => diagnostic.Code == "FEEDER_CLIENT_DISCONNECTED"));
    }

    private static async Task WaitUntil(Func<bool> condition)
    {
        var deadline = DateTime.UtcNow.AddSeconds(10);

        while (!condition())
        {
            if (DateTime.UtcNow > deadline)
            {
                throw new TimeoutException("Condition was not met within 10 seconds.");
            }

            await Task.Delay(25);
        }
    }
}

internal sealed class ManualClock(DateTimeOffset utcNow) : IClock
{
    public DateTimeOffset UtcNow { get; set; } = utcNow;
}
