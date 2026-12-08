using System.Net;
using System.Text;
using System.Text.Json;
using AeroHub.Api.Services;
using AeroHub.Contracts;
using AeroHub.Core;
using AeroHub.Decoders.Acars;
using AeroHub.Infrastructure;

namespace AeroHub.Api.Tests;

/// <summary>Fixes from the review of the DroneAware Remote ID feed (#11).</summary>
public sealed class DroneAwareReviewFixTests
{
    private static readonly DateTimeOffset Now = DateTimeOffset.Parse("2026-10-04T12:00:00Z");

    [Fact]
    public async Task A_silent_event_stream_times_out_and_reconnects()
    {
        var clock = new FixedClock(Now);
        var handler = new FeedHandler("""{"macs":[]}""", hangEvents: true);
        using var settings = new FakeSettingsStore();
        using var manager = new DroneAwareRemoteIdFeedManager(
            new StubHttpClientFactory(handler), clock, new InMemoryRemoteIdObservationStore(), new InMemoryAircraftTrackStore(clock), settings,
            eventIdleTimeout: TimeSpan.FromMilliseconds(200));

        await manager.ConnectAsync(new RemoteIdFeedConnectRequest("http://droneaware-node:5000"));

        for (var attempt = 0; attempt < 300 && manager.GetStatus().State != SourceState.Degraded; attempt++)
        {
            await Task.Delay(10);
        }

        Assert.Equal(SourceState.Degraded, manager.GetStatus().State);
        Assert.Contains("sent nothing", manager.GetStatus().LastError);
        await manager.DisconnectAsync();
        Assert.Equal(SourceState.Offline, manager.GetStatus().State);
    }

    [Fact]
    public async Task Millisecond_and_iso_timestamps_are_read_and_an_unreadable_one_is_ignored()
    {
        var clock = new FixedClock(Now);
        var events = new[]
        {
            JsonSerializer.Serialize(new { t = Now.ToUnixTimeMilliseconds(), type = "Location/Vector", id = "RID-MS", lat = 33.01, lon = -96.7 }),
            JsonSerializer.Serialize(new { observed_at = "2026-10-04T11:59:58Z", type = "Location/Vector", id = "RID-ISO", lat = 33.02, lon = -96.7 }),
            JsonSerializer.Serialize(new { timestamp = "soon", type = "Location/Vector", id = "RID-ODD", lat = 33.03, lon = -96.7 }),
            JsonSerializer.Serialize(new { t = Now.AddMinutes(-5).ToUnixTimeMilliseconds(), type = "Location/Vector", id = "RID-OLD", lat = 33.04, lon = -96.7 }),
        };
        var stream = string.Concat(events.Select(item => $"data: {item}\n\n"));
        var observations = new InMemoryRemoteIdObservationStore();
        var tracks = new InMemoryAircraftTrackStore(clock);
        using var settings = new FakeSettingsStore();
        using var manager = new DroneAwareRemoteIdFeedManager(new StubHttpClientFactory(new FeedHandler("""{"macs":[]}""", stream)), clock, observations, tracks, settings);

        await manager.ConnectAsync(new RemoteIdFeedConnectRequest("http://droneaware-node:5000"));

        for (var attempt = 0; attempt < 300 && manager.GetStatus().RejectedObservations == 0; attempt++)
        {
            await Task.Delay(10);
        }

        await manager.DisconnectAsync();
        var stored = observations.GetRecent(10);
        Assert.Equal(Now, Assert.Single(stored, item => item.UasId == "RID-MS").BroadcastAtUtc);
        Assert.Equal(Now.AddSeconds(-2), Assert.Single(stored, item => item.UasId == "RID-ISO").BroadcastAtUtc);
        Assert.Null(Assert.Single(stored, item => item.UasId == "RID-ODD").BroadcastAtUtc);
        Assert.DoesNotContain(stored, item => item.UasId == "RID-OLD");
        Assert.Equal(1, manager.GetStatus().RejectedObservations);
        Assert.Equal(3, tracks.GetCurrentTracks().Count);
    }

    [Fact]
    public async Task Stale_snapshot_entries_are_skipped_with_one_note_and_not_counted_as_rejections()
    {
        var clock = new FixedClock(Now);
        var old = Now.AddMinutes(-30).ToUnixTimeMilliseconds() / 1000d;
        var snapshot = JsonSerializer.Serialize(new
        {
            macs = Enumerable.Range(1, 3)
                .Select(index => new { mac = $"aa:bb:cc:dd:ee:0{index}", latest = new { t = old, type = "Basic ID", id = $"RID-OLD-{index}" } })
                .ToArray()
        });
        using var settings = new FakeSettingsStore();
        using var manager = new DroneAwareRemoteIdFeedManager(
            new StubHttpClientFactory(new FeedHandler(snapshot, hangEvents: true)), clock, new InMemoryRemoteIdObservationStore(), new InMemoryAircraftTrackStore(clock), settings);

        await manager.ConnectAsync(new RemoteIdFeedConnectRequest("http://droneaware-node:5000"));

        for (var attempt = 0; attempt < 300 && manager.GetStatus().State != SourceState.Online; attempt++)
        {
            await Task.Delay(10);
        }

        await manager.DisconnectAsync();
        Assert.Equal(0, manager.GetStatus().RejectedObservations);
        var skipped = Assert.Single(manager.GetDiagnostics(50), item => item.Code == "REMOTE_ID_SNAPSHOT_STALE_SKIPPED");
        Assert.Contains("3", skipped.Message);
        Assert.DoesNotContain(manager.GetDiagnostics(50), item => item.Code == "REMOTE_ID_STALE_MESSAGE");
    }

    [Fact]
    public async Task A_saved_feed_that_can_no_longer_connect_reports_why()
    {
        var clock = new FixedClock(Now);
        using var settings = new FakeSettingsStore(new RemoteIdFeedSettings("https://8.8.8.8", AutoConnect: true));
        using var manager = new DroneAwareRemoteIdFeedManager(
            new StubHttpClientFactory(new FeedHandler("{}", string.Empty)), clock, new InMemoryRemoteIdObservationStore(), new InMemoryAircraftTrackStore(clock), settings);

        for (var attempt = 0; attempt < 100 && manager.GetStatus().State != SourceState.Failed; attempt++)
        {
            await Task.Delay(10);
        }

        Assert.Equal(SourceState.Failed, manager.GetStatus().State);
        Assert.Contains("private LAN", manager.GetStatus().LastError);
        Assert.Contains(manager.GetDiagnostics(10), item => item.Code == "REMOTE_ID_FEED_AUTOCONNECT_FAILED");
    }

    [Fact]
    public void Settings_drop_a_saved_feed_address_outside_the_private_lan()
    {
        using var directory = new TemporaryDirectory();
        var store = new JsonSettingsStore(directory.Path);

        var saved = store.UpdateSettings(current => current with { RemoteIdFeed = new RemoteIdFeedSettings("http://8.8.8.8:5000", AutoConnect: true) });
        Assert.Null(saved.RemoteIdFeed!.BaseUrl);
        Assert.False(saved.RemoteIdFeed.AutoConnect);

        saved = store.UpdateSettings(current => current with { RemoteIdFeed = new RemoteIdFeedSettings("http://192.168.1.20:5000", AutoConnect: true) });
        Assert.Equal("http://192.168.1.20:5000", saved.RemoteIdFeed!.BaseUrl);
        Assert.True(saved.RemoteIdFeed.AutoConnect);
    }

    [Fact]
    public async Task Observations_are_saved_in_the_background_and_one_older_than_everything_kept_is_refused()
    {
        using var directory = new TemporaryDirectory();
        using var recordStore = new SqliteRecordStore(Path.Combine(directory.Path, "aerohub.db"));
        using var observations = new InMemoryRemoteIdObservationStore(recordStore);
        var start = DateTimeOffset.UnixEpoch.AddDays(100);

        for (var index = 0; index < 1000; index++)
        {
            Assert.True(observations.Add(CreateObservation($"obs-{index:D4}", start.AddSeconds(index))));
        }

        Assert.False(observations.Add(CreateObservation("obs-0000", start)));
        Assert.False(observations.Add(CreateObservation("too-old", start.AddSeconds(-1))));
        Assert.True(observations.Add(CreateObservation("newest", start.AddSeconds(5000))));

        await observations.FlushAsync().WaitAsync(TimeSpan.FromSeconds(10));
        var saved = recordStore.GetRecentRemoteIdObservations(1000);
        Assert.Equal(1000, saved.Count);
        Assert.Equal("newest", saved[0].Id);
        Assert.DoesNotContain(saved, item => item.Id is "too-old" or "obs-0000");
        Assert.Equal(1000, observations.GetRecent(1000).Count);
    }

    [Fact]
    public void A_store_counts_an_observation_trimmed_on_insert_as_not_saved()
    {
        using var directory = new TemporaryDirectory();
        using var store = new SqliteRecordStore(Path.Combine(directory.Path, "aerohub.db"));
        var start = DateTimeOffset.UnixEpoch.AddDays(100);

        Assert.Equal(1000, store.SaveRemoteIdObservationBatch([.. Enumerable.Range(0, 1000).Select(index => CreateObservation($"obs-{index:D4}", start.AddSeconds(index)))]));
        Assert.False(store.SaveRemoteIdObservation(CreateObservation("too-old", start.AddSeconds(-1))));
        Assert.Equal(1, store.SaveRemoteIdObservationBatch([CreateObservation("too-old", start.AddSeconds(-1)), CreateObservation("newest", start.AddSeconds(5000))]));

        var jsonl = new JsonlRecordStore(Path.Combine(directory.Path, "jsonl"));
        Assert.Equal(1000, jsonl.SaveRemoteIdObservationBatch([.. Enumerable.Range(0, 1000).Select(index => CreateObservation($"obs-{index:D4}", start.AddSeconds(index)))]));
        Assert.False(jsonl.SaveRemoteIdObservation(CreateObservation("too-old", start.AddSeconds(-1))));
    }

    [Fact]
    public async Task An_uploaded_capture_with_old_timestamps_is_accepted()
    {
        var clock = new FixedClock(Now);
        var tracks = new InMemoryAircraftTrackStore(clock);
        var observations = new InMemoryRemoteIdObservationStore();
        var manager = new FileNdjsonImportManager(new InMemoryMessageBus(), clock, new AcarsMessageParser(), tracks, new NullAircraftRegistryLookup(), remoteIdObservationStore: observations);
        const string line = """{"uasId":"RID-HIST-1","messageType":"Location/Vector","originalTimestampUtc":"2020-01-01T00:00:00Z","seenSeconds":1,"latitude":33.1,"longitude":-96.7}""";
        using var content = new MemoryStream(Encoding.UTF8.GetBytes(line + "\n"));

        var result = await manager.ImportFileAsync("local-remote-id-json", content, "capture.ndjson");

        Assert.Equal(1, result.AcceptedRecords);
        Assert.Equal(0, result.RejectedRecords);
        Assert.Single(observations.GetRecent(10), item => item.UasId == "RID-HIST-1");
    }

    [Fact]
    public void Retention_prunes_the_live_lists_and_resends_tracks_only_when_some_went()
    {
        using var directory = new TemporaryDirectory();
        using var recordStore = new SqliteRecordStore(Path.Combine(directory.Path, "aerohub.db"));
        var clock = new FixedClock(Now);
        var tracks = new InMemoryAircraftTrackStore(clock);
        var observations = new InMemoryRemoteIdObservationStore();
        observations.Add(CreateObservation("expired", Now.AddDays(-40)));
        observations.Add(CreateObservation("current", Now.AddMinutes(-1)));
        var prunedEvents = 0;
        tracks.TracksPruned += (_, _) => prunedEvents++;

        StorageRetentionService.Apply(recordStore, tracks, observations, new StorageRetentionPolicy(30, 30, 14), Now);

        Assert.Equal("current", Assert.Single(observations.GetRecent(10)).Id);
        Assert.Equal(0, prunedEvents);
    }

    private static RemoteIdObservation CreateObservation(string id, DateTimeOffset receivedAtUtc) => new(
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
        Provenance: new IngestionProvenance(IngestionPath.ImportedDecodedData, "test", "Remote ID test", "test", "json", "DroneAwareReviewFixTests", "1", receivedAtUtc, receivedAtUtc, $"test:{id}"));

    private sealed class NullAircraftRegistryLookup : IAircraftRegistryLookup
    {
        public bool TryLookup(string hexAddress, out AircraftRegistryEntry entry)
        {
            entry = default;
            return false;
        }
    }

    private sealed class FixedClock(DateTimeOffset utcNow) : IClock
    {
        public DateTimeOffset UtcNow { get; } = utcNow;
    }

    private sealed class StubHttpClientFactory(HttpMessageHandler handler) : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => new(handler, disposeHandler: false);
    }

    /// <summary>Serves the snapshot, and an event stream that either ends or never sends anything.</summary>
    private sealed class FeedHandler(string snapshot, string eventStream = "", bool hangEvents = false) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var isEvents = request.RequestUri?.AbsolutePath.EndsWith("/events", StringComparison.Ordinal) == true;
            HttpContent content = isEvents && hangEvents
                ? new StreamContent(new SilentStream())
                : new StringContent(isEvents ? eventStream : snapshot, Encoding.UTF8, isEvents ? "text/event-stream" : "application/json");
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = content });
        }
    }

    /// <summary>A connection that stays open and sends nothing, like a node that lost power.</summary>
    private sealed class SilentStream : Stream
    {
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            await Task.Delay(Timeout.Infinite, cancellationToken);
            return 0;
        }

        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
            ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();
    }

    /// <summary>Settings kept in memory, without the file store's sanitizing.</summary>
    private sealed class FakeSettingsStore(RemoteIdFeedSettings? feed = null) : ISettingsStore, IDisposable
    {
        private DecoderSettings _settings = new DecoderSettings() with { RemoteIdFeed = feed ?? new RemoteIdFeedSettings() };

        public event EventHandler<DecoderSettings>? SettingsChanged;

        public DecoderSettings GetSettings() => _settings;

        public DecoderSettings UpdateSettings(DecoderSettings settings)
        {
            _settings = settings;
            SettingsChanged?.Invoke(this, settings);
            return settings;
        }

        public DecoderSettings UpdateSettings(Func<DecoderSettings, DecoderSettings> update) => UpdateSettings(update(_settings));

        public void Dispose()
        {
        }
    }

    private sealed class TemporaryDirectory : IDisposable
    {
        public TemporaryDirectory()
        {
            Path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "AeroHubDroneAwareFixTests", Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(Path);
        }

        public string Path { get; }

        public void Dispose()
        {
            if (Directory.Exists(Path))
            {
                try
                {
                    Directory.Delete(Path, recursive: true);
                }
                catch (IOException)
                {
                    // SQLite can hold the file a moment after closing; the temp folder is cleaned up later.
                }
            }
        }
    }
}
