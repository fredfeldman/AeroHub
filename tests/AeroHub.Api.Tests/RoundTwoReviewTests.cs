using System.Collections.Concurrent;
using System.Text.Json.Serialization;
using AeroHub.Contracts;
using AeroHub.Core;
using AeroHub.Infrastructure;
using AeroHub.Infrastructure.Alerts;
using AeroHub.Infrastructure.ExternalDecoders;
using AeroHub.Infrastructure.Imports;
using Microsoft.AspNetCore.SignalR.Client;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;

namespace AeroHub.Api.Tests;

public class DecoderFrameTypeTests
{
    [Theory]
    [InlineData("\"freq\":8942000", "\"freq\":null")]
    [InlineData("\"freq\":8942000", "\"freq\":\"8942000\"")]
    [InlineData("\"sec\":1788796800", "\"sec\":\"1788796800\"")]
    [InlineData("\"usec\":250000", "\"usec\":null")]
    public void A_field_of_the_wrong_json_type_does_not_throw(string field, string replacement)
    {
        var frame = DumpDecoderJsonAdapterTests.HfdlAcarsFrame.Replace(field, replacement, StringComparison.Ordinal);

        var converted = DumpDecoderJsonAdapter.Convert(frame);

        Assert.Equal(DumpDecoderLineKind.Message, converted.Kind);
    }
}

public class MessageBusSaveFailureTests
{
    [Fact]
    public async Task A_message_that_could_not_be_saved_is_not_listed_as_received()
    {
        var bus = new InMemoryMessageBus(new FailingSaveStore());
        var message = System.Text.Json.JsonSerializer.Deserialize<NormalizedAviationMessage>("{}")!;

        await Assert.ThrowsAsync<IOException>(() => bus.PublishAsync(message).AsTask());

        Assert.Empty(bus.GetRecent(10));
    }

    private sealed class FailingSaveStore : IRecordStore
    {
        public void SaveMessage(NormalizedAviationMessage message) => throw new IOException("disk full");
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
}

public class AlertOrderingTests
{
    private readonly DateTimeOffset _now = DateTimeOffset.UtcNow;

    [Fact]
    public void An_older_normal_report_does_not_clear_an_active_alert()
    {
        using var monitor = new AircraftAlertMonitor(new FixedClock(_now), new InMemoryAircraftTrackStore(new FixedClock(_now)));
        monitor.Observe(new AircraftStatusReport("A1B2C3", _now.AddSeconds(-1), "7700", null));

        // A lagging receiver still has the squawk from before the emergency.
        monitor.Observe(new AircraftStatusReport("A1B2C3", _now.AddSeconds(-5), "1234", null));

        var alert = Assert.Single(monitor.GetAlerts());
        Assert.True(alert.IsActive);
    }

    [Fact]
    public void A_squawk_only_source_confirms_a_status_alert_instead_of_replacing_it()
    {
        using var monitor = new AircraftAlertMonitor(new FixedClock(_now), new InMemoryAircraftTrackStore(new FixedClock(_now)));
        monitor.Observe(new AircraftStatusReport("A1B2C3", _now.AddSeconds(-3), "7700", "lifeguard"));
        var raised = Assert.Single(monitor.GetAlerts());

        monitor.Observe(new AircraftStatusReport("A1B2C3", _now.AddSeconds(-2), "7700", null));
        monitor.Observe(new AircraftStatusReport("A1B2C3", _now.AddSeconds(-1), "7700", "lifeguard"));

        var alert = Assert.Single(monitor.GetAlerts());
        Assert.Equal(raised.Id, alert.Id);
        Assert.Equal("medical", alert.Kind);
        Assert.True(alert.IsActive);
    }
}

public class ChunkedRetentionTests
{
    [Fact]
    public void Retention_removes_more_rows_than_one_chunk_and_keeps_recent_ones()
    {
        using var directory = new TestDirectory();
        var now = DateTimeOffset.UtcNow;
        var databasePath = Path.Combine(directory.Path, "aerohub.db");
        using var store = new SqliteRecordStore(databasePath);

        // 12,000 old positions over 30 aircraft (400 each, under the per-aircraft cap), plus one recent.
        var old = Enumerable.Range(0, 12_000)
            .Select(i => new AircraftPositionSample($"OLD{i % 30:D3}", now.AddDays(-40).AddSeconds(i), 44.8, -93.2, null, null, null))
            .ToList();
        store.SaveTrackBatch([], old);
        store.SaveTrackBatch([], [new AircraftPositionSample("NEW001", now, 44.8, -93.2, null, null, null)]);

        store.ApplyRetention(new StorageRetentionPolicy(30, 30, 14), now);

        using var connection = new SqliteConnection($"Data Source={databasePath};Mode=ReadOnly;Pooling=False");
        connection.Open();
        using var count = connection.CreateCommand();
        count.CommandText = "SELECT COUNT(*) FROM aircraft_positions;";
        Assert.Equal(1L, (long)count.ExecuteScalar()!);
    }
}

public class SondeBroadcastTests(SlowAircraftBatchApiFactory factory) : IClassFixture<SlowAircraftBatchApiFactory>
{
    [Fact]
    public async Task A_burst_of_sonde_frames_is_sent_as_the_latest_per_sonde()
    {
        var server = factory.Server;
        var connection = new HubConnectionBuilder()
            .WithUrl(new Uri(server.BaseAddress, "/hubs/aerohub"), options =>
            {
                options.HttpMessageHandlerFactory = _ => server.CreateHandler();
                options.Transports = Microsoft.AspNetCore.Http.Connections.HttpTransportType.LongPolling;
            })
            .AddJsonProtocol(options => options.PayloadSerializerOptions.Converters.Add(new JsonStringEnumConverter()))
            .Build();

        var received = new ConcurrentQueue<SondeTelemetrySnapshot>();
        connection.On<SondeTelemetrySnapshot>("sonde.updated", sonde => received.Enqueue(sonde));
        await connection.StartAsync();

        try
        {
            var clock = factory.Services.GetRequiredService<IClock>();
            var mapper = new RadioSondeImportMapper(clock, factory.Services.GetRequiredService<ISondeTrackStore>());
            var context = new ImportRecordContext(new ImportSourceDefinition("sondes", "Sondes", "radiosonde", "sondes.ndjson", "application/x-ndjson"), "test", 1);
            var start = clock.UtcNow.AddMinutes(-5);
            const int frames = 100;

            for (var frame = 0; frame < frames; frame++)
            {
                var outcome = await mapper.MapAsync(
                    new RadioSondeImportRecord("S7654321", "RS41", 33.1, -96.6, 1000 + frame, 5, -40, 20, 200, frame, true, null, null, 403.0, null, null, null, null, start.AddSeconds(frame)),
                    context,
                    default);
                Assert.True(outcome.Accepted, outcome.Message);
            }

            var deadline = DateTime.UtcNow.AddSeconds(10);

            while (DateTime.UtcNow < deadline && !received.Any(sonde => sonde.AltitudeMeters == 1000 + frames - 1))
            {
                await Task.Delay(50);
            }

            var forThisSonde = received.Where(sonde => sonde.Serial == "S7654321").ToList();
            Assert.Equal(1000 + frames - 1, forThisSonde.Last().AltitudeMeters);
            Assert.True(forThisSonde.Count < frames, $"Expected coalescing, but {forThisSonde.Count} sonde updates were sent.");
        }
        finally
        {
            await connection.DisposeAsync();
        }
    }
}
