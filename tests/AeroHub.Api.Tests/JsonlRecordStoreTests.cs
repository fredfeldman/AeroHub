using AeroHub.Contracts;
using AeroHub.Infrastructure;

namespace AeroHub.Api.Tests;

public class JsonlRecordStoreTests
{
    [Fact]
    public void SaveMessage_deduplicates_by_id_and_reloads_from_disk()
    {
        using var testDirectory = new TemporaryDirectory();
        var store = new JsonlRecordStore(testDirectory.Path);
        var message = CreateMessage("message-1", DateTimeOffset.UnixEpoch);

        store.SaveMessage(message);
        store.SaveMessage(message);

        var reloaded = new JsonlRecordStore(testDirectory.Path);
        var messages = reloaded.GetRecentMessages(10);

        var saved = Assert.Single(messages);
        Assert.Equal("message-1", saved.Id);
        Assert.Equal(IngestionPath.FixtureReplay, saved.Provenance.Path);
    }

    [Fact]
    public void SaveTrack_keeps_latest_track_and_reload_preserves_provenance()
    {
        using var testDirectory = new TemporaryDirectory();
        var store = new JsonlRecordStore(testDirectory.Path);
        var oldTrack = CreateTrack(DateTimeOffset.UnixEpoch);
        var newTrack = oldTrack with { UpdatedAtUtc = DateTimeOffset.UnixEpoch.AddMinutes(1), AltitudeFeet = 34000 };

        Assert.True(store.SaveTrack(oldTrack));
        Assert.True(store.SaveTrack(newTrack));
        Assert.False(store.SaveTrack(oldTrack));

        var reloaded = new JsonlRecordStore(testDirectory.Path);
        var track = Assert.Single(reloaded.GetCurrentTracks(DateTimeOffset.UnixEpoch.AddMinutes(2), TimeSpan.FromMinutes(15)));

        Assert.Equal(34000, track.AltitudeFeet);
        Assert.Equal("adsc-N123AB", track.CorrelationGroupId);
    }

    [Fact]
    public void InMemoryTrackCache_keeps_persisted_tracks_visible_after_new_live_track_arrives()
    {
        using var testDirectory = new TemporaryDirectory();
        var recordStore = new JsonlRecordStore(testDirectory.Path);
        var now = DateTimeOffset.UtcNow;
        Assert.True(recordStore.SaveTrack(CreateTrack(now)));

        var clock = new MutableClock(now.AddSeconds(1));
        var trackStore = new InMemoryAircraftTrackStore(clock, recordStore);
        var addedTrack = CreateTrack(now.AddSeconds(1)) with
        {
            AircraftIdentifier = "A4B5C6",
            CorrelationGroupId = "adsc-A4B5C6"
        };

        Assert.True(trackStore.Upsert(addedTrack));

        var currentTracks = trackStore.GetCurrentTracks();
        Assert.Equal(2, currentTracks.Count);
        Assert.Contains(currentTracks, track => track.AircraftIdentifier == "N123AB");
        Assert.Contains(currentTracks, track => track.AircraftIdentifier == "A4B5C6");
    }

    [Fact]
    public void TrackRetention_does_not_resend_tracks_when_only_persisted_ones_are_removed()
    {
        using var testDirectory = new TemporaryDirectory();
        var recordStore = new JsonlRecordStore(testDirectory.Path);
        var now = DateTimeOffset.UtcNow;
        Assert.True(recordStore.SaveTrack(CreateTrack(now.AddDays(-40))));

        var trackStore = new InMemoryAircraftTrackStore(new MutableClock(now), recordStore);
        var notifications = 0;
        trackStore.TracksPruned += (_, _) => notifications++;

        recordStore.ApplyRetention(new StorageRetentionPolicy(30, 30, 14), now);
        trackStore.PruneOlderThan(now.AddDays(-30));

        // The expired track was never in the live list, so there is nothing to resend.
        Assert.Equal(0, notifications);
        Assert.Empty(trackStore.GetCurrentTracks());
    }

    [Fact]
    public void ApplyRetention_removes_expired_records()
    {
        using var testDirectory = new TemporaryDirectory();
        var store = new JsonlRecordStore(testDirectory.Path);
        var now = DateTimeOffset.UnixEpoch.AddDays(10);

        store.SaveMessage(CreateMessage("old", now.AddDays(-5)));
        store.SaveMessage(CreateMessage("new", now));
        store.SaveTrack(CreateTrack(now.AddDays(-5)));
        store.SaveImportDiagnostic(CreateDiagnostic(now.AddDays(-5)));

        var result = store.ApplyRetention(new StorageRetentionPolicy(1, 1, 1), now);

        Assert.Equal(1, result.MessagesRemoved);
        Assert.Equal(1, result.TracksRemoved);
        Assert.Equal(1, result.DiagnosticsRemoved);
        Assert.Single(store.GetRecentMessages(10));
        Assert.Empty(store.GetCurrentTracks(now, TimeSpan.FromMinutes(15)));
        Assert.Empty(store.GetImportDiagnostics(10));
    }

    [Fact]
    public void ExportSnapshot_writes_replayable_jsonl_files()
    {
        using var testDirectory = new TemporaryDirectory();
        var store = new JsonlRecordStore(testDirectory.Path);

        store.SaveMessage(CreateMessage("message-1", DateTimeOffset.UnixEpoch));
        store.SaveTrack(CreateTrack(DateTimeOffset.UnixEpoch));
        store.SaveImportDiagnostic(CreateDiagnostic(DateTimeOffset.UnixEpoch));

        var result = store.ExportSnapshot("test-export", DateTimeOffset.UnixEpoch);
        var exported = new JsonlRecordStore(result.ExportPath);

        Assert.Equal(1, result.MessagesExported);
        Assert.Equal(1, result.TracksExported);
        Assert.Equal(1, result.DiagnosticsExported);
        Assert.Single(exported.GetRecentMessages(10));
        Assert.Single(exported.GetCurrentTracks(DateTimeOffset.UnixEpoch, TimeSpan.FromMinutes(15)));
        Assert.Single(exported.GetImportDiagnostics(10));
    }

    [Fact]
    public void SaveRemoteIdObservation_deduplicates_and_reloads_recent_records()
    {
        using var testDirectory = new TemporaryDirectory();
        var observation = CreateRemoteIdObservation("remote-observation-1", DateTimeOffset.UnixEpoch);
        var store = new JsonlRecordStore(testDirectory.Path);

        Assert.True(store.SaveRemoteIdObservation(observation));
        Assert.False(store.SaveRemoteIdObservation(observation));

        var reloaded = new JsonlRecordStore(testDirectory.Path);
        var saved = Assert.Single(reloaded.GetRecentRemoteIdObservations(10));
        Assert.Equal(observation.Id, saved.Id);
        Assert.Equal("uas-1", saved.UasId);
        Assert.Equal(1, reloaded.GetSnapshot(DateTimeOffset.UtcNow).RemoteIdObservationCount);
    }

    private static NormalizedAviationMessage CreateMessage(string id, DateTimeOffset receivedAtUtc)
    {
        return new NormalizedAviationMessage(
            id,
            1,
            receivedAtUtc,
            AviationMessageKind.Acars,
            "ACARS sample",
            new AcarsMessageDetails("2L", "POS", null, "OOOI/position candidate", "2L POS N123AB", "POS N123AB"),
            "N123AB",
            "VHF ACARS",
            136.8,
            ParserConfidence.Candidate,
            new IngestionProvenance(
                IngestionPath.FixtureReplay,
                "fixture-local-acars",
                "Local ACARS fixture replay",
                null,
                "fixture/acars-v1",
                "JsonlRecordStoreTests",
                "0.1.0",
                receivedAtUtc,
                receivedAtUtc,
                "fixtures/acars/local-vhf/test.txt"),
            "2L POS N123AB",
            []);
    }

    private static AircraftTrackSnapshot CreateTrack(DateTimeOffset updatedAtUtc)
    {
        return new AircraftTrackSnapshot(
            "N123AB",
            updatedAtUtc,
            44.75,
            -93.5,
            33000,
            "sample-satcom-json",
            ParserConfidence.Observed,
            "N123AB",
            null,
            null,
            "ADS-C over SATCOM",
            "adsc-N123AB",
            false,
            new IngestionProvenance(
                IngestionPath.ExternalProcess,
                "sample-satcom-json",
                "Sample SATCOM Aero decoded output",
                "satcom-import",
                "application/x-ndjson; domain=satcom-aero",
                "JsonlRecordStoreTests",
                "0.1.0",
                updatedAtUtc,
                updatedAtUtc,
                "fixtures/imports/satcom/test.ndjson:1"));
    }

    private static RemoteIdObservation CreateRemoteIdObservation(string id, DateTimeOffset receivedAtUtc)
    {
        return new RemoteIdObservation(
            Id: id,
            UasId: "uas-1",
            UasIdType: "Serial Number",
            UaType: "Multirotor",
            OperatorId: null,
            OperatorIdType: null,
            OperationType: null,
            OperationTypeSource: null,
            MessageType: "Basic ID",
            BroadcastAtUtc: receivedAtUtc,
            ReceivedAtUtc: receivedAtUtc,
            Latitude: null,
            Longitude: null,
            AltitudeBarometricMeters: null,
            AltitudeGeodeticMeters: null,
            HeightAboveGroundMeters: null,
            AltitudeReference: null,
            GroundSpeedMetersPerSecond: null,
            HeadingDegrees: null,
            VerticalSpeedMetersPerSecond: null,
            HorizontalAccuracyMeters: null,
            VerticalAccuracyMeters: null,
            SpeedAccuracyMetersPerSecond: null,
            DirectionAccuracyDegrees: null,
            OperatorLatitude: null,
            OperatorLongitude: null,
            AreaCount: null,
            AreaRadiusMeters: null,
            AreaCeilingMeters: null,
            AreaFloorMeters: null,
            SelfIdText: null,
            AuthenticationStatus: null,
            AuthenticationVerifiedBySource: null,
            Radio: "ble",
            Rssi: -70,
            Channel: 37,
            ReceiverId: "receiver-1",
            SourceMac: "aa:bb:cc:dd:ee:ff",
            ValidationStatus: "Valid",
            ValidationWarnings: [],
            RawPayload: "{}",
            RawReference: $"test:{id}",
            Provenance: new IngestionProvenance(IngestionPath.ImportedDecodedData, "test", "Remote ID test", "test", "json", "JsonlRecordStoreTests", "1", receivedAtUtc, receivedAtUtc, $"test:{id}"));
    }

    private static ImportDiagnostic CreateDiagnostic(DateTimeOffset occurredAtUtc)
    {
        return new ImportDiagnostic(
            "diagnostic-1",
            occurredAtUtc,
            "local-acars-ndjson",
            "Warning",
            "IMPORT_SCHEMA_MISMATCH",
            "Missing payload.",
            "fixtures/imports/acars/test.ndjson:1");
    }

    private sealed class TemporaryDirectory : IDisposable
    {
        public TemporaryDirectory()
        {
            Path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "AeroHubTests", Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(Path);
        }

        public string Path { get; }

        public void Dispose()
        {
            if (Directory.Exists(Path))
            {
                Directory.Delete(Path, recursive: true);
            }
        }
    }

    private sealed class MutableClock(DateTimeOffset utcNow) : AeroHub.Core.IClock
    {
        public DateTimeOffset UtcNow { get; set; } = utcNow;
    }
}