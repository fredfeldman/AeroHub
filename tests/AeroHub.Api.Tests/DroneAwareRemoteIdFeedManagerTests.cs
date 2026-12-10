using System.Net;
using System.Text;
using System.Text.Json;
using AeroHub.Contracts;
using AeroHub.Core;
using AeroHub.Infrastructure;

namespace AeroHub.Api.Tests;

public sealed class DroneAwareRemoteIdFeedManagerTests
{
    [Fact]
    public async Task Connect_loads_snapshot_and_correlates_idless_sse_location_within_receiver_scope()
    {
        var now = DateTimeOffset.Parse("2026-10-04T12:00:00Z");
        var clock = new TestClock(now);
        const string sourceMac = "fa:0b:bc:12:34:56";
        var timestamp = now.ToUnixTimeMilliseconds() / 1000d;
        var snapshot = JsonSerializer.Serialize(new
        {
            macs = new[]
            {
                new
                {
                    mac = sourceMac,
                    latest = new { t = timestamp, type = "Basic ID", id = "RID-SERIAL-01", id_type = "Serial Number", ua_type = "Helicopter/Multirotor" }
                }
            }
        });
        var locationEvent = JsonSerializer.Serialize(new
        {
            t = timestamp,
            mac = sourceMac,
            radio = "wifi_beacon",
            rssi = -63,
            channel = 149,
            type = "Location/Vector",
            lat = 33.1048,
            lon = -96.7091,
            alt = 118.4,
            height_agl = 25.2,
            speed = 8.2,
            hdg = 72,
            id = (string?)null
        });
        var malformedLocationEvent = JsonSerializer.Serialize(new
        {
            t = timestamp,
            mac = sourceMac,
            type = "Location/Vector",
            lat = "not-a-coordinate",
            lon = -96.7
        });
        var blankIdentityLocationEvent = JsonSerializer.Serialize(new
        {
            t = timestamp,
            mac = "11:22:33:44:55:66",
            type = "Location/Vector",
            lat = 33.15,
            lon = -96.65,
            id = "   "
        });
        var olderLocationEvent = JsonSerializer.Serialize(new
        {
            t = timestamp - 1,
            mac = sourceMac,
            type = "Location/Vector",
            lat = 33.2,
            lon = -96.8,
            id = (string?)null
        });
        var changedMotionEvent = JsonSerializer.Serialize(new
        {
            t = timestamp,
            mac = sourceMac,
            type = "Location/Vector",
            lat = 33.1048,
            lon = -96.7091,
            speed = 9.2,
            hdg = 74,
            id = (string?)null
        });
        var changedAccuracyEvent = JsonSerializer.Serialize(new
        {
            t = timestamp,
            mac = sourceMac,
            type = "Location/Vector",
            lat = 33.1048,
            lon = -96.7091,
            speed = 8.2,
            hdg = 72,
            horizontal_accuracy = 7,
            id = (string?)null
        });
        var handler = new DroneAwareHandler(snapshot, $"event: ping\ndata: {{}}\n\ndata: {locationEvent}\n\ndata: {locationEvent}\n\ndata: {changedMotionEvent}\n\ndata: {changedAccuracyEvent}\n\ndata: {olderLocationEvent}\n\ndata: {malformedLocationEvent}\n\ndata: {blankIdentityLocationEvent}\n\n");
        var factory = new StubHttpClientFactory(handler);
        using var directory = new TemporaryDirectory();
        var settings = new JsonSettingsStore(directory.Path);
        var observations = new InMemoryRemoteIdObservationStore();
        var tracks = new InMemoryAircraftTrackStore(clock);
        using var manager = new DroneAwareRemoteIdFeedManager(factory, clock, observations, tracks, settings);
        var stateChangeCount = 0;
        manager.StateChanged += (_, _) => Interlocked.Increment(ref stateChangeCount);

        await manager.ConnectAsync(new RemoteIdFeedConnectRequest("http://droneaware-node:5000"));

        // Wait for the stream's last event, not just the first track: the checks below cover
        // every event, and under load the later ones were sometimes still being read.
        for (var attempt = 0; attempt < 500 && !observations.GetRecent(20).Any(item => item.Latitude == 33.15); attempt++)
        {
            await Task.Delay(10);
        }

        var track = Assert.Single(tracks.GetCurrentTracks());
        Assert.Equal("RID:RID-SERIAL-01", track.AircraftIdentifier);
        Assert.Equal("RID-SERIAL-01", track.RemoteIdSerialNumber);
        Assert.Equal("wifi_beacon", track.RemoteIdRadio);
        Assert.Equal(sourceMac, track.RemoteIdSourceMac);
        Assert.Equal(118.4, track.RemoteIdAltitudeGeodeticMeters);
        Assert.True(stateChangeCount >= 3);
        Assert.Single(tracks.GetCurrentTracks());

        var stored = observations.GetRecent(10);
        Assert.Contains(stored, item => item.MessageType == "Basic ID" && item.UasId == "RID-SERIAL-01");
        var location = Assert.Single(stored, item => item.MessageType == "Location/Vector" && item.AltitudeGeodeticMeters == 118.4 && item.GroundSpeedMetersPerSecond == 8.2);
        Assert.Null(location.UasId);
        Assert.Equal(sourceMac, location.SourceMac);
        Assert.Contains(stored, item => item.MessageType == "Location/Vector" && item.GroundSpeedMetersPerSecond == 9.2);
        Assert.Contains(stored, item => item.MessageType == "Location/Vector" && item.HorizontalAccuracyMeters == 7);
        Assert.Contains(stored, item => item.MessageType == "Location/Vector" && item.Latitude == 33.2);
        Assert.Contains(stored, item => item.MessageType == "Location/Vector" && item.UasId is null && item.Latitude == 33.15);
        Assert.True(manager.GetStatus().AcceptedObservations >= 5);
        Assert.True(manager.GetStatus().RejectedObservations >= 1);
        Assert.Contains(manager.GetDiagnostics(10), item => item.Code == "REMOTE_ID_INVALID_POSITION");
        Assert.Contains(manager.GetDiagnostics(10), item => item.Code == "REMOTE_ID_TRACK_UPDATE_REJECTED");
        Assert.DoesNotContain(manager.GetDiagnostics(10), item => item.Code == "REMOTE_ID_MESSAGE_TYPE_MISSING");

        await manager.DisconnectAsync();
        Assert.Equal(SourceState.Offline, manager.GetStatus().State);
    }

    [Fact]
    public async Task Connect_rejects_non_http_and_credentialed_feed_urls()
    {
        using var networkHandler = DroneAwareLanHttpHandlerFactory.Create();
        Assert.False(networkHandler.UseProxy);
        Assert.True(DroneAwareLanHttpHandlerFactory.IsPermittedAddress(System.Net.IPAddress.Parse("10.20.30.40")));
        Assert.True(DroneAwareLanHttpHandlerFactory.IsPermittedAddress(System.Net.IPAddress.Parse("fd12::1")));

        using var directory = new TemporaryDirectory();
        using var manager = new DroneAwareRemoteIdFeedManager(
            new StubHttpClientFactory(new DroneAwareHandler("{}", string.Empty)),
            new TestClock(DateTimeOffset.UtcNow),
            new InMemoryRemoteIdObservationStore(),
            new InMemoryAircraftTrackStore(new TestClock(DateTimeOffset.UtcNow)),
            new JsonSettingsStore(directory.Path));

        await Assert.ThrowsAsync<InvalidOperationException>(() => manager.ConnectAsync(new RemoteIdFeedConnectRequest("file:///etc/passwd")));
        await Assert.ThrowsAsync<InvalidOperationException>(() => manager.ConnectAsync(new RemoteIdFeedConnectRequest("http://user:password@droneaware-node:5000")));
        await Assert.ThrowsAsync<InvalidOperationException>(() => manager.ConnectAsync(new RemoteIdFeedConnectRequest("https://8.8.8.8")));
        await Assert.ThrowsAsync<InvalidOperationException>(() => manager.ConnectAsync(new RemoteIdFeedConnectRequest("http://droneaware-node:5000", "/\\\\attacker/path")));
        Assert.True(DroneAwareLanHttpHandlerFactory.IsPermittedAddress(System.Net.IPAddress.Parse("192.168.1.20")));
        Assert.False(DroneAwareLanHttpHandlerFactory.IsPermittedAddress(System.Net.IPAddress.Parse("127.0.0.1")));
        Assert.False(DroneAwareLanHttpHandlerFactory.IsPermittedAddress(System.Net.IPAddress.Parse("169.254.169.254")));
        Assert.False(DroneAwareLanHttpHandlerFactory.IsPermittedAddress(System.Net.IPAddress.Parse("8.8.8.8")));
    }

    [Fact]
    public async Task Stale_basic_id_does_not_correlate_a_later_location_from_same_mac()
    {
        var now = DateTimeOffset.Parse("2026-10-04T12:00:00Z");
        var clock = new TestClock(now);
        const string sourceMac = "fa:0b:bc:12:34:56";
        var staleTimestamp = now.AddMinutes(-3).ToUnixTimeMilliseconds() / 1000d;
        var freshTimestamp = now.ToUnixTimeMilliseconds() / 1000d;
        var snapshot = JsonSerializer.Serialize(new
        {
            macs = new[]
            {
                new { mac = sourceMac, latest = new { t = staleTimestamp, type = "Basic ID", id = "RID-STALE-ID", id_type = "Serial Number" } }
            }
        });
        var location = JsonSerializer.Serialize(new
        {
            t = freshTimestamp,
            mac = sourceMac,
            type = "Location/Vector",
            lat = 33.1,
            lon = -96.7
        });

        using var directory = new TemporaryDirectory();
        var observations = new InMemoryRemoteIdObservationStore();
        var tracks = new InMemoryAircraftTrackStore(clock);
        using var manager = new DroneAwareRemoteIdFeedManager(
            new StubHttpClientFactory(new DroneAwareHandler(snapshot, $"data: {location}\n\n")),
            clock,
            observations,
            tracks,
            new JsonSettingsStore(directory.Path));

        await manager.ConnectAsync(new RemoteIdFeedConnectRequest("http://droneaware-node:5000"));

        for (var attempt = 0; attempt < 100 && observations.GetRecent(10).Count == 0; attempt++)
        {
            await Task.Delay(10);
        }

        Assert.Empty(tracks.GetCurrentTracks());
        var locationObservation = Assert.Single(observations.GetRecent(10));
        Assert.Null(locationObservation.UasId);
        // An old snapshot entry is skipped with a note, not counted as a rejection.
        Assert.Contains(manager.GetDiagnostics(10), item => item.Code == "REMOTE_ID_SNAPSHOT_STALE_SKIPPED");
        Assert.Equal(0, manager.GetStatus().RejectedObservations);
        await manager.DisconnectAsync();
    }

    [Fact]
    public async Task Snapshot_latest_and_sse_event_deduplicate_when_mac_is_wrapper_level()
    {
        var now = DateTimeOffset.Parse("2026-10-04T12:00:00Z");
        var clock = new TestClock(now);
        const string sourceMac = "aa:bb:cc:dd:ee:ff";
        var timestamp = now.ToUnixTimeMilliseconds() / 1000d;
        var latest = new
        {
            t = timestamp,
            type = "Location/Vector",
            id = "RID-SERIAL-02",
            id_type = "Serial Number",
            latitude = 33.2,
            longitude = -96.8,
            altitude_geo = 100.0,
            ground_speed = 4.0,
            heading = 90.0,
            radio = "ble"
        };
        var snapshot = JsonSerializer.Serialize(new { macs = new[] { new { mac = sourceMac, latest } } });
        var sseEvent = JsonSerializer.Serialize(new
        {
            t = timestamp,
            mac = sourceMac,
            type = "Location/Vector",
            id = "RID-SERIAL-02",
            id_type = "Serial Number",
            latitude = 33.2,
            longitude = -96.8,
            altitude_geo = 100.0,
            ground_speed = 4.0,
            heading = 90.0,
            radio = "ble"
        });

        using var directory = new TemporaryDirectory();
        var observations = new InMemoryRemoteIdObservationStore();
        var tracks = new InMemoryAircraftTrackStore(clock);
        using var manager = new DroneAwareRemoteIdFeedManager(
            new StubHttpClientFactory(new DroneAwareHandler(snapshot, $"data: {sseEvent}\n\n")),
            clock,
            observations,
            tracks,
            new JsonSettingsStore(directory.Path));

        await manager.ConnectAsync(new RemoteIdFeedConnectRequest("http://droneaware-node:5000"));
        for (var attempt = 0; attempt < 100 && manager.GetStatus().AcceptedObservations == 0; attempt++)
        {
            await Task.Delay(10);
        }

        Assert.Equal(1, manager.GetStatus().AcceptedObservations);
        Assert.Single(observations.GetRecent(10));
        await manager.DisconnectAsync();
    }

    private sealed class TestClock(DateTimeOffset utcNow) : IClock
    {
        public DateTimeOffset UtcNow { get; } = utcNow;
    }

    private sealed class StubHttpClientFactory(HttpMessageHandler handler) : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => new(handler, disposeHandler: false);
    }

    private sealed class DroneAwareHandler(string snapshot, string eventStream) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var isEvents = request.RequestUri?.AbsolutePath.EndsWith("/events", StringComparison.Ordinal) == true;
            var response = new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(isEvents ? eventStream : snapshot, Encoding.UTF8, isEvents ? "text/event-stream" : "application/json")
            };
            return Task.FromResult(response);
        }
    }

    private sealed class TemporaryDirectory : IDisposable
    {
        public TemporaryDirectory()
        {
            Path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "AeroHubDroneAwareTests", Guid.NewGuid().ToString("N"));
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
}