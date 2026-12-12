using System.Net;
using System.Text;
using System.Text.Json;
using AeroHub.Contracts;
using AeroHub.Core;
using AeroHub.Infrastructure;

namespace AeroHub.Api.Tests;

public sealed class StratoTraceSondeFeedManagerTests
{
    private static readonly DateTimeOffset Now = DateTimeOffset.Parse("2026-12-10T12:00:00Z");

    private static string Record(string serial, int frame, double lat = 33.2, double altitude = 1200, bool crcValid = true, DateTimeOffset? time = null) =>
        JsonSerializer.Serialize(new
        {
            serial,
            sondeType = "RS41-SG",
            lat,
            lon = -96.6,
            altitudeMeters = altitude,
            ascentRateMetersPerSecond = 5.1,
            temperatureCelsius = 12.5,
            humidityPercent = 40.0,
            pressureHpa = 870.0,
            frameSequence = frame,
            crcValid,
            burstKill = false,
            batteryVoltage = 2.9,
            frequencyMHz = 405.81,
            sourceApp = "StratoTrace",
            sourceFormat = "application/x-ndjson; domain=radiosonde",
            sourceVersion = "1.1.0",
            originalTimestampUtc = time ?? Now.AddSeconds(-frame),
            horizontalSpeedMetersPerSecond = 7.5,
        });

    [Fact]
    public async Task Connect_loads_the_snapshot_then_streams_sonde_events()
    {
        var snapshot = $"[{Record("S1720982", 100, time: Now.AddSeconds(-30))}]";
        var events =
            ": ping\n\n" +
            $"event: sonde\ndata: {Record("S1720982", 130, altitude: 1350, time: Now.AddSeconds(-1))}\n\n" +
            $"event: sonde\ndata: {Record("T7654321", 5, time: Now.AddSeconds(-2))}\n\n" +
            $"event: sonde\ndata: {Record("BADPOS", 1, lat: 95)}\n\n" +
            $"event: sonde\ndata: {Record("BADCRC", 2, crcValid: false)}\n\n" +
            "event: sonde\ndata: {not json\n\n" +
            $"event: sonde\ndata: {Record("FUTURE", 3, time: Now.AddHours(1))}\n\n";
        using var directory = new TemporaryDirectory();
        var settings = new JsonSettingsStore(directory.Path);
        var sondes = new InMemorySondeTrackStore(new TestClock(Now));
        using var manager = new StratoTraceSondeFeedManager(
            new StubHttpClientFactory(new FeedHandler(snapshot, events)), new TestClock(Now), sondes, settings);

        await manager.ConnectAsync(new SondeFeedConnectRequest("http://localhost:5158/"));
        for (var attempt = 0; attempt < 500 && manager.GetStatus().RejectedFrames < 4; attempt++)
        {
            await Task.Delay(10);
        }

        var tracks = sondes.GetCurrentTracks();
        Assert.Equal(["S1720982", "T7654321"], tracks.Select(track => track.Serial));
        var sonde = tracks[0];
        Assert.Equal(130, sonde.FrameSequence);
        Assert.Equal(1350, sonde.AltitudeMeters);
        Assert.Equal("RS41-SG", sonde.SondeType);
        Assert.Equal(405.81, sonde.FrequencyMHz);
        Assert.Equal(StratoTraceSondeFeedManager.FeedId, sonde.SourceId);
        Assert.Equal("StratoTrace", sonde.Provenance.SourceApp);
        Assert.Equal(IngestionPath.ExternalProcess, sonde.Provenance.Path);

        var status = manager.GetStatus();
        Assert.Equal("http://localhost:5158", status.BaseUrl);
        Assert.True(status.AcceptedFrames >= 3);
        Assert.True(status.RejectedFrames >= 4);
        var codes = manager.GetDiagnostics(50).Select(item => item.Code).ToHashSet();
        Assert.Contains("SONDE_FEED_CONNECTED", codes);
        Assert.Contains("SONDE_FEED_INVALID_POSITION", codes);
        Assert.Contains("SONDE_FEED_CRC_INVALID", codes);
        Assert.Contains("SONDE_FEED_INVALID_JSON", codes);
        Assert.Contains("SONDE_FEED_TIMESTAMP_IN_FUTURE", codes);

        var saved = settings.GetSettings().SondeFeed;
        Assert.Equal("http://localhost:5158", saved?.BaseUrl);
        Assert.True(saved?.AutoConnect);

        await manager.DisconnectAsync();
        Assert.Equal(SourceState.Offline, manager.GetStatus().State);
        Assert.False(settings.GetSettings().SondeFeed?.AutoConnect);
        Assert.Equal("http://localhost:5158", new JsonSettingsStore(directory.Path).GetSettings().SondeFeed?.BaseUrl);
    }

    [Fact]
    public async Task A_snapshot_repeating_frames_already_held_is_not_counted_again()
    {
        var snapshot = $"[{Record("S1720982", 100, time: Now.AddSeconds(-30))}]";
        var sondes = new InMemorySondeTrackStore(new TestClock(Now));
        using var directory = new TemporaryDirectory();
        using var manager = new StratoTraceSondeFeedManager(
            new StubHttpClientFactory(new FeedHandler(snapshot, string.Empty)), new TestClock(Now), sondes, new JsonSettingsStore(directory.Path));

        await manager.ConnectAsync(new SondeFeedConnectRequest("http://127.0.0.1:5158"));

        // The empty event stream ends at once, so the feed reconnects and reads the snapshot again.
        for (var attempt = 0; attempt < 500 && manager.GetDiagnostics(50).Count(item => item.Code == "SONDE_FEED_CONNECTED") < 2; attempt++)
        {
            await Task.Delay(10);
        }

        Assert.True(manager.GetDiagnostics(50).Count(item => item.Code == "SONDE_FEED_CONNECTED") >= 2);
        Assert.Equal(1, manager.GetStatus().AcceptedFrames);
        Assert.Equal(0, manager.GetStatus().RejectedFrames);
        await manager.DisconnectAsync();
    }

    [Theory]
    [InlineData("not a url")]
    [InlineData("ftp://localhost:5158")]
    [InlineData("http://user:pass@localhost:5158")]
    [InlineData("http://localhost:5158/api/sondes")]
    [InlineData("http://localhost:5158?x=1")]
    [InlineData("http://8.8.8.8:5158")]
    [InlineData("http://169.254.169.254")]
    public async Task Connect_refuses_addresses_that_are_not_a_local_feed(string baseUrl)
    {
        using var directory = new TemporaryDirectory();
        using var manager = new StratoTraceSondeFeedManager(
            new StubHttpClientFactory(new FeedHandler("[]", string.Empty)), new TestClock(Now), new InMemorySondeTrackStore(new TestClock(Now)), new JsonSettingsStore(directory.Path));

        await Assert.ThrowsAsync<InvalidOperationException>(() => manager.ConnectAsync(new SondeFeedConnectRequest(baseUrl)));
        Assert.Equal(SourceState.Offline, manager.GetStatus().State);
    }

    [Theory]
    [InlineData("http://localhost:5158", true)]
    [InlineData("http://127.0.0.1:5158", true)]
    [InlineData("http://192.168.1.20:5158", true)]
    [InlineData("http://8.8.8.8:5158", false)]
    public void Settings_keep_only_feed_addresses_the_feed_can_reconnect_to(string baseUrl, bool kept)
    {
        using var directory = new TemporaryDirectory();
        var settings = new JsonSettingsStore(directory.Path);

        var saved = settings.UpdateSettings(settings.GetSettings() with { SondeFeed = new SondeFeedSettings(baseUrl, AutoConnect: true) });

        Assert.Equal(kept ? baseUrl : null, saved.SondeFeed?.BaseUrl);
        Assert.Equal(kept, saved.SondeFeed?.AutoConnect);
    }

    [Fact]
    public void The_sonde_feed_handler_permits_loopback_and_private_lan_only()
    {
        Assert.True(DroneAwareLanHttpHandlerFactory.IsPermittedAddress(IPAddress.Loopback, allowLoopback: true));
        Assert.True(DroneAwareLanHttpHandlerFactory.IsPermittedAddress(IPAddress.IPv6Loopback, allowLoopback: true));
        Assert.True(DroneAwareLanHttpHandlerFactory.IsPermittedAddress(IPAddress.Parse("192.168.1.20"), allowLoopback: true));
        Assert.False(DroneAwareLanHttpHandlerFactory.IsPermittedAddress(IPAddress.Parse("8.8.8.8"), allowLoopback: true));
        Assert.False(DroneAwareLanHttpHandlerFactory.IsPermittedAddress(IPAddress.Loopback, allowLoopback: false));
    }

    private sealed class TestClock(DateTimeOffset utcNow) : IClock
    {
        public DateTimeOffset UtcNow { get; } = utcNow;
    }

    private sealed class StubHttpClientFactory(HttpMessageHandler handler) : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => new(handler, disposeHandler: false);
    }

    private sealed class FeedHandler(string snapshot, string eventStream) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var path = request.RequestUri?.AbsolutePath;
            var isEvents = path == StratoTraceSondeFeedManager.EventsPath;
            var response = path is StratoTraceSondeFeedManager.EventsPath or StratoTraceSondeFeedManager.SnapshotPath
                ? new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(isEvents ? eventStream : snapshot, Encoding.UTF8, isEvents ? "text/event-stream" : "application/json")
                }
                : new HttpResponseMessage(HttpStatusCode.NotFound);
            return Task.FromResult(response);
        }
    }

    private sealed class TemporaryDirectory : IDisposable
    {
        public TemporaryDirectory()
        {
            Path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "AeroHubSondeFeedTests", Guid.NewGuid().ToString("N"));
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
