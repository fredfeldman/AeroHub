using System.Net;
using System.Net.Http;
using AeroHub.Contracts;
using AeroHub.Core;
using AeroHub.Infrastructure;

namespace AeroHub.Api.Tests;

public class Dump1090NetworkImportManagerTests
{
    [Fact]
    public async Task Connect_polls_aircraft_json_and_upserts_valid_tracks()
    {
        const string payload = """
        {
          "now": 1700000000.0,
          "messages": 12345,
          "aircraft": [
            { "hex": "a1b2c3", "flight": "AAL123 ", "lat": 44.881, "lon": -93.221, "alt_baro": 34000, "gs": 432.5, "track": 88.2, "seen_pos": 1.2, "messages": 500, "rssi": -12.3, "squawk": "7700", "emergency": "general" },
            { "hex": "bad", "lat": 10, "lon": 10 },
            { "hex": "d4e5f6", "lat": 999, "lon": -93.1 }
          ]
        }
        """;

        var clock = new TestClock();
        var trackStore = new InMemoryAircraftTrackStore(clock);
        var handler = new StubHttpMessageHandler(payload);
        var factory = new StubHttpClientFactory(handler);
        var manager = new Dump1090NetworkImportManager(factory, clock, trackStore, new NullAircraftRegistryLookup());

        var snapshot = await manager.ConnectAsync(new Dump1090ConnectionRequest("192.168.50.146", 8080, "/data/aircraft.json", 3600));

        // Give the background poll loop a moment to run its first cycle.
        for (var i = 0; i < 50 && manager.GetStatus().LastPolledAtUtc is null; i++)
        {
            await Task.Delay(20);
        }

        var status = manager.GetStatus();
        var diagnostics = manager.GetDiagnostics(20);
        var tracks = trackStore.GetCurrentTracks();

        Assert.Equal(SourceState.Online, status.State);
        Assert.Equal(1, status.AcceptedRecords);
        Assert.Equal(2, status.RejectedRecords);
        Assert.Contains(tracks, track => track.AircraftIdentifier == "A1B2C3" && track.Callsign == "AAL123" && track.SourceType == "Imported ADS-B/dump1090 (network)"
            && track.Squawk == "7700" && track.Emergency == "general");
        Assert.Contains(diagnostics, diagnostic => diagnostic.Code == "IMPORT_SCHEMA_MISMATCH");
        Assert.Contains(diagnostics, diagnostic => diagnostic.Code == "IMPORT_ADSB_INVALID_POSITION");

        await manager.DisconnectAsync();
        Assert.Equal(SourceState.Offline, manager.GetStatus().State);
    }

    [Fact]
    public async Task Emergency_squawks_alert_even_without_a_usable_position()
    {
        // No position at all, and a position too old to use: neither makes a track, but both squawk.
        const string payload = """
        {
          "now": 0,
          "aircraft": [
            { "hex": "a1b2c3", "flight": "NOPOS1", "alt_baro": 9000, "seen": 0.4, "squawk": "7700" },
            { "hex": "d4e5f6", "flight": "OLDPOS", "lat": 44.1, "lon": -93.1, "seen_pos": 1200, "seen": 0.8, "squawk": "7500" }
          ]
        }
        """;

        var clock = new TestClock();
        var trackStore = new InMemoryAircraftTrackStore(clock);
        using var monitor = new AeroHub.Infrastructure.Alerts.AircraftAlertMonitor(clock, trackStore);
        var manager = new Dump1090NetworkImportManager(
            new StubHttpClientFactory(new StubHttpMessageHandler(payload)), clock, trackStore, new NullAircraftRegistryLookup(), alertMonitor: monitor);

        await manager.ConnectAsync(new Dump1090ConnectionRequest("192.168.50.146", 8080, "/data/aircraft.json", 3600));

        for (var i = 0; i < 50 && manager.GetStatus().LastPolledAtUtc is null; i++)
        {
            await Task.Delay(20);
        }

        await manager.DisconnectAsync();

        Assert.Empty(trackStore.GetCurrentTracks());
        var alerts = monitor.GetAlerts();
        var noPosition = Assert.Single(alerts, alert => alert.AircraftIdentifier == "A1B2C3");
        Assert.Equal("emergency", noPosition.Kind);
        Assert.Equal("NOPOS1", noPosition.Callsign);
        Assert.Null(noPosition.Latitude);
        var stalePosition = Assert.Single(alerts, alert => alert.AircraftIdentifier == "D4E5F6");
        Assert.Equal("unlawful-interference", stalePosition.Kind);
        Assert.Null(stalePosition.Latitude);
    }

    [Fact]
    public async Task A_new_position_with_a_new_squawk_is_one_track_update()
    {
        const string payload = """
        {
          "now": 0,
          "aircraft": [
            { "hex": "a1b2c3", "flight": "AAL123", "lat": 44.2, "lon": -93.2, "seen_pos": 0.2, "seen": 0.2, "squawk": "7700" }
          ]
        }
        """;

        var clock = new TestClock();
        var trackStore = new InMemoryAircraftTrackStore(clock);
        trackStore.Upsert(FeederTestTracks.Create("A1B2C3", clock.UtcNow.AddSeconds(-10), "AAL123") with { Squawk = "1200" });
        using var monitor = new AeroHub.Infrastructure.Alerts.AircraftAlertMonitor(clock, trackStore);
        var updates = new List<AircraftTrackSnapshot>();
        trackStore.TrackUpdated += (_, track) => updates.Add(track);
        var manager = new Dump1090NetworkImportManager(
            new StubHttpClientFactory(new StubHttpMessageHandler(payload)), clock, trackStore, new NullAircraftRegistryLookup(), alertMonitor: monitor);

        await manager.ConnectAsync(new Dump1090ConnectionRequest("192.168.50.146", 8080, "/data/aircraft.json", 3600));

        for (var i = 0; i < 50 && manager.GetStatus().LastPolledAtUtc is null; i++)
        {
            await Task.Delay(20);
        }

        await manager.DisconnectAsync();

        var update = Assert.Single(updates);
        Assert.Equal("7700", update.Squawk);
        Assert.Equal(44.2, update.Latitude);
        Assert.Equal("emergency", Assert.Single(monitor.GetAlerts()).Kind);
    }

    [Theory]
    [InlineData("192.168.50.146", 8080, "/data/aircraft.json", "http://192.168.50.146:8080/data/aircraft.json")]
    [InlineData("piaware.local", 80, null, "http://piaware.local/data/aircraft.json")]
    [InlineData("::1", 8080, "/data/aircraft.json", "http://[::1]:8080/data/aircraft.json")]
    public void TryBuildPollUri_accepts_plain_hosts_and_absolute_paths(string host, int port, string? jsonPath, string expected)
    {
        Assert.True(Dump1090NetworkImportManager.TryBuildPollUri(host, port, jsonPath, out var uri, out _));
        Assert.Equal(expected, uri.ToString());
    }

    [Theory]
    [InlineData("", 8080, "/data/aircraft.json")]
    [InlineData("host@evil.example", 8080, "/data/aircraft.json")]
    [InlineData("host/path", 8080, "/data/aircraft.json")]
    [InlineData("192.168.1.10", 0, "/data/aircraft.json")]
    [InlineData("192.168.1.10", 70000, "/data/aircraft.json")]
    [InlineData("192.168.1.10", 8080, "data/aircraft.json")]
    [InlineData("192.168.1.10", 8080, "@evil.example/x")]
    [InlineData("192.168.1.10", 8080, "//evil.example/x")]
    [InlineData("192.168.1.10", 8080, "/\\evil.example/x")]
    public void TryBuildPollUri_rejects_input_that_could_redirect_the_request(string host, int port, string jsonPath)
    {
        Assert.False(Dump1090NetworkImportManager.TryBuildPollUri(host, port, jsonPath, out _, out var error));
        Assert.False(string.IsNullOrWhiteSpace(error));
    }

    [Fact]
    public void Invalid_saved_autoconnect_settings_do_not_throw_from_constructor()
    {
        var settingsStore = new InMemorySettingsStore(new DecoderSettings() with
        {
            Dump1090 = new Dump1090Settings("192.168.1.10", Port: 0, AutoConnect: true)
        });

        var manager = new Dump1090NetworkImportManager(
            new StubHttpClientFactory(new StubHttpMessageHandler("{}")),
            new TestClock(),
            new InMemoryAircraftTrackStore(new TestClock()),
            new NullAircraftRegistryLookup(),
            settingsStore);

        Assert.Equal(SourceState.Failed, manager.GetStatus().State);
        Assert.Contains(manager.GetDiagnostics(10), diagnostic => diagnostic.Code == "DUMP1090_AUTOCONNECT_FAILED");
    }

    [Fact]
    public async Task Disconnect_clears_saved_autoconnect()
    {
        var settingsStore = new InMemorySettingsStore(new DecoderSettings());
        var manager = new Dump1090NetworkImportManager(
            new StubHttpClientFactory(new StubHttpMessageHandler("{\"aircraft\":[]}")),
            new TestClock(),
            new InMemoryAircraftTrackStore(new TestClock()),
            new NullAircraftRegistryLookup(),
            settingsStore);

        await manager.ConnectAsync(new Dump1090ConnectionRequest("192.168.1.10", 8080, "/data/aircraft.json", 3600));
        Assert.True(settingsStore.GetSettings().Dump1090.AutoConnect);

        await manager.DisconnectAsync();
        Assert.False(settingsStore.GetSettings().Dump1090.AutoConnect);
        Assert.Equal("192.168.1.10", settingsStore.GetSettings().Dump1090.Host);
    }

    [Fact]
    public async Task Poll_loop_survives_unexpected_exceptions_and_reports_degraded()
    {
        var manager = new Dump1090NetworkImportManager(
            new StubHttpClientFactory(new StubHttpMessageHandler("{\"aircraft\":[{\"hex\":\"a1b2c3\",\"lat\":44.8,\"lon\":-93.2}]}")),
            new TestClock(),
            new ThrowingTrackStore(),
            new NullAircraftRegistryLookup());

        await manager.ConnectAsync(new Dump1090ConnectionRequest("192.168.1.10", 8080, "/data/aircraft.json", 3600));

        for (var i = 0; i < 50 && manager.GetStatus().State == SourceState.Starting; i++)
        {
            await Task.Delay(20);
        }

        Assert.Equal(SourceState.Degraded, manager.GetStatus().State);
        Assert.Contains(manager.GetDiagnostics(10), diagnostic => diagnostic.Code == "DUMP1090_POLL_FAILED");

        // Disconnecting must not rethrow anything from the loop.
        await manager.DisconnectAsync();
        Assert.Equal(SourceState.Offline, manager.GetStatus().State);
    }

    private sealed class InMemorySettingsStore(DecoderSettings settings) : ISettingsStore
    {
        private DecoderSettings _settings = settings;

        public event EventHandler<DecoderSettings>? SettingsChanged;

        public DecoderSettings GetSettings() => _settings;

        public DecoderSettings UpdateSettings(DecoderSettings settings) => UpdateSettings(_ => settings);

        public DecoderSettings UpdateSettings(Func<DecoderSettings, DecoderSettings> update)
        {
            lock (this)
            {
                _settings = update(_settings);
            }

            SettingsChanged?.Invoke(this, _settings);
            return _settings;
        }
    }

    [Fact]
    public async Task An_unchanged_file_is_one_track_point_however_late_each_poll_lands()
    {
        var start = DateTimeOffset.UtcNow;

        // Each poll is read a little later than the last, as on a real network; the file's
        // "now" (when dump1090 wrote it) and the position's age stay the same.
        var payload = $$"""
        { "now": {{start.ToUnixTimeMilliseconds() / 1000.0}}, "aircraft": [ { "hex": "a1b2c3", "lat": 44.8, "lon": -93.2, "seen_pos": 0.5 } ] }
        """;
        var clock = new SteppingClock(start);
        var trackStore = new InMemoryAircraftTrackStore(clock);
        var updates = 0;
        trackStore.TrackUpdated += (_, _) => Interlocked.Increment(ref updates);
        var handler = new CountingHandler(payload);
        var manager = new Dump1090NetworkImportManager(new StubHttpClientFactory(handler), clock, trackStore, new NullAircraftRegistryLookup());

        await manager.ConnectAsync(new Dump1090ConnectionRequest("127.0.0.1", 8080, "/data/aircraft.json", 1));

        for (var i = 0; i < 100 && handler.Requests < 3; i++)
        {
            await Task.Delay(50);
        }

        await manager.DisconnectAsync();
        Assert.True(handler.Requests >= 3);
        Assert.Equal(1, updates);
    }

    private sealed class CountingHandler(string jsonPayload) : HttpMessageHandler
    {
        private int _requests;

        public int Requests => Volatile.Read(ref _requests);

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref _requests);
            return Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.OK)
            {
                Content = new StringContent(jsonPayload, System.Text.Encoding.UTF8, "application/json"),
            });
        }
    }

    private sealed class SteppingClock(DateTimeOffset start) : IClock
    {
        private long _reads;

        public DateTimeOffset UtcNow => start + TimeSpan.FromMilliseconds(300 * Interlocked.Increment(ref _reads));
    }

    private sealed class ThrowingTrackStore : IAircraftTrackStore
    {
        public event EventHandler<AircraftTrackSnapshot>? TrackUpdated { add { } remove { } }

        public bool Upsert(AircraftTrackSnapshot track) => throw new InvalidOperationException("store unavailable");

        public IReadOnlyList<AircraftTrackSnapshot> GetCurrentTracks() => [];

        public event EventHandler? TracksPruned { add { } remove { } }

        public void PruneOlderThan(DateTimeOffset updatedBeforeUtc) { }
    }

    [Fact]
    public async Task Repeated_quarantines_are_summarised_once_per_reason_and_rate_limited()
    {
        const string payload = """
        {
          "aircraft": [
            { "hex": "a1b2c3", "lat": 44.8, "lon": -93.2, "seen_pos": 0 },
            { "hex": "d4e5f6" },
            { "hex": "abcdef" },
            { "hex": "bad" }
          ]
        }
        """;

        var manager = new Dump1090NetworkImportManager(
            new StubHttpClientFactory(new StubHttpMessageHandler(payload)),
            new TestClock(),
            new InMemoryAircraftTrackStore(new TestClock()),
            new NullAircraftRegistryLookup());

        await manager.ConnectAsync(new Dump1090ConnectionRequest("192.168.1.10", 8080, "/data/aircraft.json", 1));

        // Wait for at least two polls (three rejections each).
        for (var i = 0; i < 150 && manager.GetStatus().RejectedRecords < 6; i++)
        {
            await Task.Delay(20);
        }

        await manager.DisconnectAsync();

        var status = manager.GetStatus();
        var diagnostics = manager.GetDiagnostics(50);

        Assert.True(status.RejectedRecords >= 6, $"Expected two polls, saw {status.RejectedRecords} rejections.");
        // The unchanged aircraft on the second poll is "no new data", not a rejection or warning.
        Assert.Equal(1, status.AcceptedRecords);
        Assert.DoesNotContain(diagnostics, diagnostic => diagnostic.Code is "IMPORT_RECORD_ACCEPTED" or "IMPORT_OUT_OF_ORDER");

        // The clock doesn't move, so each reason is reported once, as one summary.
        var invalidPosition = Assert.Single(diagnostics, diagnostic => diagnostic.Code == "IMPORT_ADSB_INVALID_POSITION");
        Assert.Contains("2 dump1090 aircraft", invalidPosition.Message);
        Assert.Contains("D4E5F6", invalidPosition.Message);
        Assert.Contains("ABCDEF", invalidPosition.Message);
        Assert.Single(diagnostics, diagnostic => diagnostic.Code == "IMPORT_SCHEMA_MISMATCH");
    }

    private sealed class TestClock : IClock
    {
        public DateTimeOffset UtcNow => DateTimeOffset.UnixEpoch;
    }

    private sealed class NullAircraftRegistryLookup : IAircraftRegistryLookup
    {
        public bool TryLookup(string hexAddress, out AircraftRegistryEntry entry)
        {
            entry = default;
            return false;
        }
    }

    private sealed class StubHttpClientFactory(HttpMessageHandler handler) : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => new(handler, disposeHandler: false);
    }

    private sealed class StubHttpMessageHandler(string jsonPayload) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var response = new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(jsonPayload, System.Text.Encoding.UTF8, "application/json")
            };
            return Task.FromResult(response);
        }
    }
}
