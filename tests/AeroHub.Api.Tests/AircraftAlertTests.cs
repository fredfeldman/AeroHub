using System.Net.Http.Json;
using AeroHub.Contracts;
using AeroHub.Core;
using AeroHub.Infrastructure;
using AeroHub.Infrastructure.Alerts;
using Microsoft.Extensions.DependencyInjection;

namespace AeroHub.Api.Tests;

public class AircraftAlertRulesTests
{
    [Theory]
    [InlineData("7500", null, "unlawful-interference", "Critical")]
    [InlineData("7600", null, "radio-failure", "Warning")]
    [InlineData("7700", "none", "emergency", "Critical")]
    [InlineData("1200", "minfuel", "minimum-fuel", "Warning")]
    [InlineData("7600", "general", "emergency", "Critical")]
    [InlineData(null, "lifeguard", "medical", "Warning")]
    public void Emergency_squawks_and_statuses_are_classified(string? squawk, string? emergency, string kind, string severity)
    {
        var condition = AircraftAlertRules.Classify(squawk, emergency);

        Assert.NotNull(condition);
        Assert.Equal(kind, condition.Kind);
        Assert.Equal(severity, condition.Severity);
    }

    [Theory]
    [InlineData("1200", null)]
    [InlineData("2000", "none")]
    [InlineData(null, null)]
    public void Ordinary_codes_are_not_alerts(string? squawk, string? emergency)
    {
        Assert.Null(AircraftAlertRules.Classify(squawk, emergency));
    }

    [Theory]
    [InlineData("7700", "7700")]
    [InlineData(" 1200 ", "1200")]
    [InlineData("7800", null)]
    [InlineData("770", null)]
    [InlineData("77000", null)]
    [InlineData(null, null)]
    public void Squawks_must_be_four_octal_digits(string? input, string? expected)
    {
        Assert.Equal(expected, AircraftAlertRules.NormalizeSquawk(input));
    }

    [Theory]
    [InlineData("General", "general")]
    [InlineData("none", "none")]
    [InlineData("<script>", null)]
    [InlineData("", null)]
    public void Emergency_statuses_are_short_lowercase_words(string? input, string? expected)
    {
        Assert.Equal(expected, AircraftAlertRules.NormalizeEmergency(input));
    }
}

public sealed class AircraftAlertMonitorTests : IDisposable
{
    private readonly ManualClock _clock = new(new DateTimeOffset(2026, 12, 4, 12, 0, 0, TimeSpan.Zero));
    private readonly InMemoryAircraftTrackStore _tracks;
    private readonly AircraftAlertMonitor _monitor;
    private readonly List<AircraftAlert> _raised = [];
    private readonly List<AircraftAlert> _cleared = [];

    public AircraftAlertMonitorTests()
    {
        _tracks = new InMemoryAircraftTrackStore(_clock);
        _monitor = new AircraftAlertMonitor(_clock, _tracks);
        _monitor.AlertRaised += (_, alert) => _raised.Add(alert);
        _monitor.AlertCleared += (_, alert) => _cleared.Add(alert);
    }

    public void Dispose() => _monitor.Dispose();

    [Fact]
    public void An_emergency_squawk_raises_one_alert_that_follows_the_aircraft()
    {
        Report("A1B2C3", squawk: "7700", callsign: "AAL123", seconds: 1);
        Report("A1B2C3", squawk: "7700", seconds: 2, latitude: 33.2);

        var alert = Assert.Single(_raised);
        Assert.Equal("emergency", alert.Kind);
        Assert.Equal("AAL123", alert.Callsign);
        Assert.True(alert.IsActive);

        var current = Assert.Single(_monitor.GetAlerts());
        Assert.Equal(alert.Id, current.Id);
        Assert.Equal(33.2, current.Latitude);
        Assert.Equal("AAL123", current.Callsign);
        Assert.Empty(_cleared);
    }

    [Fact]
    public void A_normal_squawk_clears_the_alert_but_an_update_without_one_does_not()
    {
        Report("A1B2C3", squawk: "7600", seconds: 1);

        // An ACARS position for the same aircraft says nothing about its squawk.
        Report("A1B2C3", squawk: null, seconds: 2);
        Assert.Empty(_cleared);

        Report("A1B2C3", squawk: "2000", seconds: 3);

        var cleared = Assert.Single(_cleared);
        Assert.Equal(AircraftAlertMonitor.ClearedReportedNormal, cleared.ClearedReason);
        Assert.False(cleared.IsActive);
        Assert.False(Assert.Single(_monitor.GetAlerts()).IsActive);
    }

    [Fact]
    public void A_different_emergency_replaces_the_alert()
    {
        Report("A1B2C3", squawk: "7600", seconds: 1);
        Report("A1B2C3", squawk: "7700", seconds: 2);

        Assert.Equal(["radio-failure", "emergency"], _raised.Select(alert => alert.Kind));
        Assert.Equal(AircraftAlertMonitor.ClearedSuperseded, Assert.Single(_cleared).ClearedReason);
        Assert.Equal("emergency", _monitor.GetAlerts()[0].Kind);
    }

    [Fact]
    public void An_aircraft_no_longer_heard_has_its_alert_cleared()
    {
        Report("A1B2C3", squawk: "7500", seconds: 0);
        _clock.UtcNow += TimeSpan.FromMinutes(10);
        _monitor.ClearSilentAircraft();
        Assert.Empty(_cleared);

        _clock.UtcNow += TimeSpan.FromMinutes(6);
        _monitor.ClearSilentAircraft();

        Assert.Equal(AircraftAlertMonitor.ClearedNotHeard, Assert.Single(_cleared).ClearedReason);
    }

    [Fact]
    public void Recorded_data_older_than_the_stale_timeout_raises_nothing()
    {
        // An imported capture from yesterday is history, not a live emergency.
        _monitor.Observe(new AircraftStatusReport("A1B2C3", _clock.UtcNow.AddHours(-20), "7700", null));

        Assert.Empty(_raised);
        Assert.Empty(_monitor.GetAlerts());
    }

    [Fact]
    public void Alert_ids_do_not_repeat_after_a_restart()
    {
        Report("A1B2C3", squawk: "7700", seconds: 1);
        _clock.UtcNow += TimeSpan.FromMinutes(1);
        using var restarted = new AircraftAlertMonitor(_clock, new InMemoryAircraftTrackStore(_clock));
        restarted.Observe(new AircraftStatusReport("D4E5F6", _clock.UtcNow, "7500", null));

        Assert.NotEqual(_monitor.GetAlerts()[0].Id, restarted.GetAlerts()[0].Id);
    }

    [Fact]
    public void Tracks_already_in_the_store_at_startup_are_checked()
    {
        var tracks = new InMemoryAircraftTrackStore(_clock);
        tracks.Upsert(FeederTestTracks.Create("C0FFEE", _clock.UtcNow, "HIJ001") with { Squawk = "7500" });

        using var monitor = new AircraftAlertMonitor(_clock, tracks);

        Assert.Equal("unlawful-interference", Assert.Single(monitor.GetAlerts()).Kind);
    }

    [Fact]
    public void A_track_update_without_a_squawk_keeps_the_last_one()
    {
        Report("A1B2C3", squawk: "7700", seconds: 1);
        Report("A1B2C3", squawk: null, seconds: 2);

        var track = Assert.Single(_tracks.GetCurrentTracks());
        Assert.Equal("7700", track.Squawk);
        Assert.True(Assert.Single(_monitor.GetAlerts()).IsActive);
    }

    [Fact]
    public void A_status_heard_without_a_new_position_reaches_the_track()
    {
        // The position stalls (no newer track point) while the squawk changes.
        Report("A1B2C3", squawk: "1200", seconds: 1);
        Assert.True(_tracks.UpdateStatus("A1B2C3", "7700", null));
        Assert.Equal("7700", Assert.Single(_tracks.GetCurrentTracks()).Squawk);
        Assert.Equal("emergency", Assert.Single(_raised).Kind);

        // An ACARS update then carries the current squawk, not the stale one: no false clear.
        Report("A1B2C3", squawk: null, seconds: 2);
        Assert.Empty(_cleared);

        Assert.True(_tracks.UpdateStatus("A1B2C3", "1200", null));
        Report("A1B2C3", squawk: null, seconds: 3);
        Assert.Single(_raised);
        Assert.Equal(AircraftAlertMonitor.ClearedReportedNormal, Assert.Single(_cleared).ClearedReason);
        Assert.False(_tracks.UpdateStatus("A1B2C3", "1200", null));
    }

    [Fact]
    public void A_squawk_is_not_carried_from_a_stale_track()
    {
        Report("A1B2C3", squawk: "7700", seconds: 1);
        _clock.UtcNow += TimeSpan.FromHours(2);
        _monitor.ClearSilentAircraft();
        _raised.Clear();

        // Back two hours later, first heard over ACARS: not still squawking 7700.
        Report("A1B2C3", squawk: null, seconds: 0);

        Assert.Null(_tracks.GetCurrentTracks().Single().Squawk);
        Assert.Empty(_raised);
    }

    [Fact]
    public void An_ongoing_emergency_keeps_its_id_and_raise_time_across_a_restart()
    {
        var directory = Path.Combine(Path.GetTempPath(), "aerohub-tests", Guid.NewGuid().ToString("N"));

        try
        {
            var records = new JsonlRecordStore(directory);
            var tracks = new InMemoryAircraftTrackStore(_clock, records);
            AircraftAlert before;
            using (var monitor = new AircraftAlertMonitor(_clock, tracks, recordStore: records))
            {
                tracks.Upsert(FeederTestTracks.Create("A1B2C3", _clock.UtcNow, "AAL123") with { Squawk = "7700" });
                tracks.Upsert(FeederTestTracks.Create("D4E5F6", _clock.UtcNow) with { Squawk = "7600" });
                tracks.Upsert(FeederTestTracks.Create("D4E5F6", _clock.UtcNow.AddSeconds(1)) with { Squawk = "1200" });
                before = monitor.GetAlerts().Single(alert => alert.IsActive);
            }

            // Shut down like the app does, saving queued tracks, so the restart below doesn't
            // open aircraft-tracks.jsonl while the background writer still has it open.
            tracks.Dispose();

            _clock.UtcNow += TimeSpan.FromMinutes(1);
            var reopened = new JsonlRecordStore(directory);
            using var restarted = new AircraftAlertMonitor(_clock, new InMemoryAircraftTrackStore(_clock, reopened), recordStore: reopened);

            var after = restarted.GetAlerts();
            var active = Assert.Single(after, alert => alert.IsActive);
            Assert.Equal(before.Id, active.Id);
            Assert.Equal(before.RaisedAtUtc, active.RaisedAtUtc);
            var cleared = Assert.Single(after, alert => !alert.IsActive);
            Assert.Equal("D4E5F6", cleared.AircraftIdentifier);
            Assert.Equal(AircraftAlertMonitor.ClearedReportedNormal, cleared.ClearedReason);
        }
        finally
        {
            try
            {
                Directory.Delete(directory, recursive: true);
            }
            catch (IOException)
            {
            }
        }
    }

    [Fact]
    public void A_saved_alert_for_an_aircraft_no_longer_heard_ends_at_startup()
    {
        var directory = Path.Combine(Path.GetTempPath(), "aerohub-tests", Guid.NewGuid().ToString("N"));

        try
        {
            var records = new JsonlRecordStore(directory);
            records.SaveAlerts([new AircraftAlert("alert-1-1", "A1B2C3", "emergency", "Critical", "Squawk 7700: general emergency", "7700", null, null, null, null, null, null, _clock.UtcNow.AddHours(-3), _clock.UtcNow.AddHours(-2))]);

            using var monitor = new AircraftAlertMonitor(_clock, new InMemoryAircraftTrackStore(_clock), recordStore: records);

            var alert = Assert.Single(monitor.GetAlerts());
            Assert.False(alert.IsActive);
            Assert.Equal(AircraftAlertMonitor.ClearedNotHeard, alert.ClearedReason);
            Assert.False(Assert.Single(records.GetSavedAlerts()).IsActive);
        }
        finally
        {
            try
            {
                Directory.Delete(directory, recursive: true);
            }
            catch (IOException)
            {
            }
        }
    }

    private void Report(string hex, string? squawk, int seconds, string? callsign = null, double latitude = 33.1041)
    {
        var updatedAt = _clock.UtcNow.AddSeconds(seconds);
        Assert.True(_tracks.Upsert(FeederTestTracks.Create(hex, updatedAt, callsign) with { Squawk = squawk, Latitude = latitude }));
    }

    private sealed class ManualClock(DateTimeOffset utcNow) : IClock
    {
        public DateTimeOffset UtcNow { get; set; } = utcNow;
    }
}

public class AircraftAlertEndpointTests(AeroHubApiFactory factory) : IClassFixture<AeroHubApiFactory>
{
    [Fact]
    public async Task Alerts_are_listed_once_an_aircraft_squawks_an_emergency()
    {
        using var client = factory.CreateClient();
        var store = factory.Services.GetRequiredService<IAircraftTrackStore>();
        store.Upsert(FeederTestTracks.Create("C0FFEE", DateTimeOffset.UtcNow, callsign: "HIJ001") with { Squawk = "7500" });

        var alerts = await client.GetFromJsonAsync<List<AircraftAlert>>("/api/alerts");

        var alert = Assert.Single(alerts!, alert => alert.AircraftIdentifier == "C0FFEE");
        Assert.Equal("unlawful-interference", alert.Kind);
        Assert.Equal("HIJ001", alert.Callsign);
    }
}
