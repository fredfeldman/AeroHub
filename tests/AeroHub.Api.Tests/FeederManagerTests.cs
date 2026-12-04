using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Text;
using AeroHub.Contracts;
using AeroHub.Infrastructure;
using AeroHub.Infrastructure.Feeders;

namespace AeroHub.Api.Tests;

public class SbsFormatterTests
{
    private static readonly DateTimeOffset UpdatedAt = new(2026, 12, 3, 14, 5, 6, 789, TimeSpan.Zero);

    [Fact]
    public void A_track_becomes_identification_position_and_velocity_lines()
    {
        var lines = SbsFormatter.FormatTrack(FeederTestTracks.Create("a1b2c3", UpdatedAt, callsign: "AAL123 "), UpdatedAt.AddSeconds(1));

        Assert.Equal(
        [
            "MSG,1,1,1,A1B2C3,1,2026/12/03,14:05:06.789,2026/12/03,14:05:07.789,AAL123,,,,,,,,,,,\r\n",
            "MSG,3,1,1,A1B2C3,1,2026/12/03,14:05:06.789,2026/12/03,14:05:07.789,,34000,,,33.10410,-96.70830,,,0,0,0,0\r\n",
            "MSG,4,1,1,A1B2C3,1,2026/12/03,14:05:06.789,2026/12/03,14:05:07.789,,,432.5,88.2,,,,,0,0,0,0\r\n",
        ], lines);
        Assert.All(lines, line => Assert.Equal(22, line.TrimEnd().Split(',').Length));
    }

    [Fact]
    public void A_squawk_adds_a_surveillance_line_and_an_emergency_sets_the_flag()
    {
        var normal = SbsFormatter.FormatTrack(FeederTestTracks.Create("A1B2C3", UpdatedAt) with { Squawk = "1200" }, UpdatedAt);
        var emergency = SbsFormatter.FormatTrack(FeederTestTracks.Create("A1B2C3", UpdatedAt) with { Squawk = "7700" }, UpdatedAt);

        Assert.Equal("MSG,6,1,1,A1B2C3,1,2026/12/03,14:05:06.789,2026/12/03,14:05:06.789,,,,,,,,1200,0,0,0,0\r\n", normal[^1]);
        Assert.Equal("MSG,6,1,1,A1B2C3,1,2026/12/03,14:05:06.789,2026/12/03,14:05:06.789,,,,,,,,7700,0,-1,0,0\r\n", emergency[^1]);
        Assert.All(emergency, line => Assert.EndsWith(",0,-1,0,0\r\n", line));
        Assert.All(emergency, line => Assert.Equal(22, line.TrimEnd().Split(',').Length));
    }

    [Fact]
    public void A_status_only_update_sends_just_the_squawk_line_stamped_now()
    {
        var heardAt = UpdatedAt.AddMinutes(2);

        var lines = SbsFormatter.FormatTrack(FeederTestTracks.Create("A1B2C3", UpdatedAt, callsign: "AAL123") with { Squawk = "7600" }, heardAt, statusOnly: true);

        var line = Assert.Single(lines);
        Assert.Equal("MSG,6,1,1,A1B2C3,1,2026/12/03,14:07:06.789,2026/12/03,14:07:06.789,,,,,,,,7600,0,-1,0,0\r\n", line);
    }

    [Fact]
    public void Lines_stay_valid_csv_under_a_comma_decimal_culture()
    {
        var original = CultureInfo.CurrentCulture;

        try
        {
            CultureInfo.CurrentCulture = new CultureInfo("de-DE");
            var position = SbsFormatter.FormatTrack(FeederTestTracks.Create("A1B2C3", UpdatedAt), UpdatedAt)[0];

            Assert.Contains(",33.10410,-96.70830,", position);
            Assert.Contains("2026/12/03,14:05:06.789", position);
        }
        finally
        {
            CultureInfo.CurrentCulture = original;
        }
    }

    [Fact]
    public void Tracks_without_an_icao_address_are_not_sent_and_callsigns_cannot_break_the_csv()
    {
        Assert.Empty(SbsFormatter.FormatTrack(FeederTestTracks.Create("DRONE-1581F5FJ", UpdatedAt), UpdatedAt));

        var identification = SbsFormatter.FormatTrack(FeederTestTracks.Create("A1B2C3", UpdatedAt, callsign: "AB,C\r\nD"), UpdatedAt)[0];

        Assert.Contains(",ABCD,", identification);
        Assert.Equal(22, identification.TrimEnd().Split(',').Length);
    }
}

public sealed class FeederManagerTests : IDisposable
{
    private readonly InMemoryAircraftTrackStore _tracks = new(new SystemClock());
    private readonly FeederManager _manager;

    public FeederManagerTests()
    {
        _manager = new FeederManager(new SystemClock(), _tracks) { OutboundRetryDelay = TimeSpan.FromMilliseconds(20) };
    }

    public void Dispose() => _manager.Dispose();

    [Fact]
    public async Task The_sbs_server_streams_track_updates_to_connected_readers()
    {
        var port = FakeRtlTcpServer.FreePort();
        var started = await _manager.StartFeederAsync(new FeederStartRequest(FeederManager.SbsServerId, "127.0.0.1", port));
        Assert.Equal(SourceState.Online, started.State);

        using var reader = new TcpClient();
        await reader.ConnectAsync(IPAddress.Loopback, port);
        await WaitUntil(() => _manager.GetDiagnostics(20).Any(diagnostic => diagnostic.Code == "FEEDER_CLIENT_CONNECTED"));

        _tracks.Upsert(FeederTestTracks.Create("A1B2C3", DateTimeOffset.UtcNow, callsign: "AAL123"));
        var received = await ReadLinesAsync(reader, 3);

        Assert.StartsWith("MSG,1,1,1,A1B2C3,", received[0]);
        Assert.StartsWith("MSG,3,1,1,A1B2C3,", received[1]);
        Assert.Contains(",33.10410,-96.70830,", received[1]);
        await WaitUntil(() => Feeder(FeederManager.SbsServerId) is { FramesSent: 3, ConnectedClients: 1 });

        var stopped = await _manager.StopFeederAsync(FeederManager.SbsServerId);
        Assert.Equal(SourceState.Offline, stopped.State);
    }

    [Fact]
    public async Task A_reader_connecting_after_the_last_position_gets_only_the_squawk_when_it_changes()
    {
        // The position is heard while no feeder runs; then a reader connects and the squawk changes.
        Assert.True(_tracks.Upsert(FeederTestTracks.Create("A1B2C3", DateTimeOffset.UtcNow, callsign: "AAL123") with { Squawk = "1200" }));

        var port = FakeRtlTcpServer.FreePort();
        await _manager.StartFeederAsync(new FeederStartRequest(FeederManager.SbsServerId, "127.0.0.1", port));
        using var reader = new TcpClient();
        await reader.ConnectAsync(IPAddress.Loopback, port);
        await WaitUntil(() => _manager.GetDiagnostics(20).Any(diagnostic => diagnostic.Code == "FEEDER_CLIENT_CONNECTED"));

        Assert.True(_tracks.UpdateStatus("A1B2C3", "7600", null));
        var received = await ReadLinesAsync(reader, 1);

        Assert.StartsWith("MSG,6,1,1,A1B2C3,", received[0]);
        Assert.Contains(",7600,", received[0]);
        await WaitUntil(() => Feeder(FeederManager.SbsServerId) is { FramesSent: 1 });
    }

    [Fact]
    public async Task The_outbound_push_connects_and_sends_track_updates()
    {
        var receiver = new TcpListener(IPAddress.Loopback, 0);
        receiver.Start();

        try
        {
            var port = ((IPEndPoint)receiver.LocalEndpoint).Port;
            await _manager.StartFeederAsync(new FeederStartRequest(FeederManager.SbsOutboundId, "127.0.0.1", port));
            using var connection = await receiver.AcceptTcpClientAsync();
            await WaitUntil(() => _manager.GetDiagnostics(20).Any(diagnostic => diagnostic.Code == "FEEDER_CONNECTED"));

            _tracks.Upsert(FeederTestTracks.Create("4CA2D6", DateTimeOffset.UtcNow));
            var received = await ReadLinesAsync(connection, 2);

            Assert.StartsWith("MSG,3,1,1,4CA2D6,", received[0]);
            Assert.StartsWith("MSG,4,1,1,4CA2D6,", received[1]);
            await WaitUntil(() => Feeder(FeederManager.SbsOutboundId) is { State: SourceState.Online, FramesSent: 2 });
        }
        finally
        {
            receiver.Stop();
        }
    }

    [Fact]
    public async Task An_unreachable_receiver_leaves_the_push_degraded_and_drops_lines()
    {
        var port = FakeRtlTcpServer.FreePort();

        await _manager.StartFeederAsync(new FeederStartRequest(FeederManager.SbsOutboundId, "127.0.0.1", port));
        await WaitUntil(() => Feeder(FeederManager.SbsOutboundId).State == SourceState.Degraded);
        _tracks.Upsert(FeederTestTracks.Create("A1B2C3", DateTimeOffset.UtcNow));
        await WaitUntil(() => Feeder(FeederManager.SbsOutboundId).FramesDropped == 2);

        Assert.Contains($"127.0.0.1:{port}", Feeder(FeederManager.SbsOutboundId).LastError);
        Assert.Contains(_manager.GetDiagnostics(20), diagnostic => diagnostic.Code == "FEEDER_DISCONNECTED");
    }

    [Fact]
    public async Task Beast_feeders_are_listed_but_cannot_start()
    {
        var beast = Feeder("flightaware-beast-outbound");

        var exception = await Assert.ThrowsAsync<InvalidOperationException>(() => _manager.StartFeederAsync(new FeederStartRequest(beast.Id)));

        Assert.False(beast.IsAvailable);
        Assert.Contains("raw Mode S", exception.Message);
    }

    [Fact]
    public async Task A_port_already_in_use_fails_the_server_start()
    {
        var occupied = new TcpListener(IPAddress.Loopback, 0);
        occupied.Start();

        try
        {
            var port = ((IPEndPoint)occupied.LocalEndpoint).Port;

            var exception = await Assert.ThrowsAsync<InvalidOperationException>(() => _manager.StartFeederAsync(new FeederStartRequest(FeederManager.SbsServerId, "127.0.0.1", port)));

            Assert.Contains($"127.0.0.1:{port}", exception.Message);
            Assert.Equal(SourceState.Failed, Feeder(FeederManager.SbsServerId).State);
        }
        finally
        {
            occupied.Stop();
        }
    }

    [Fact]
    public async Task Sending_current_aircraft_needs_a_running_feeder_and_recent_tracks()
    {
        await Assert.ThrowsAsync<InvalidOperationException>(() => _manager.SendTestFrameAsync(FeederManager.SbsServerId));

        await _manager.StartFeederAsync(new FeederStartRequest(FeederManager.SbsServerId, "127.0.0.1", FakeRtlTcpServer.FreePort()));
        var empty = await Assert.ThrowsAsync<InvalidOperationException>(() => _manager.SendTestFrameAsync(FeederManager.SbsServerId));
        Assert.Contains("no aircraft", empty.Message);

        _tracks.Upsert(FeederTestTracks.Create("A1B2C3", DateTimeOffset.UtcNow));
        await _manager.SendTestFrameAsync(FeederManager.SbsServerId);

        Assert.Contains(_manager.GetDiagnostics(20), diagnostic => diagnostic.Code == "FEEDER_SNAPSHOT_SENT" && diagnostic.Message.Contains("1 current aircraft"));
    }

    private FeederStatusSnapshot Feeder(string id) => _manager.GetFeeders().Single(feeder => feeder.Id == id);

    private static async Task<string[]> ReadLinesAsync(TcpClient client, int count)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        using var reader = new StreamReader(client.GetStream(), Encoding.ASCII, leaveOpen: true);
        var lines = new List<string>();

        while (lines.Count < count)
        {
            lines.Add(await reader.ReadLineAsync(timeout.Token) ?? throw new EndOfStreamException());
        }

        return [.. lines];
    }

    private static async Task WaitUntil(Func<bool> condition)
    {
        var deadline = DateTime.UtcNow.AddSeconds(15);

        while (!condition())
        {
            if (DateTime.UtcNow > deadline)
            {
                throw new TimeoutException("Condition was not met within 15 seconds.");
            }

            await Task.Delay(25);
        }
    }
}

internal static class FeederTestTracks
{
    public static AircraftTrackSnapshot Create(string hex, DateTimeOffset updatedAtUtc, string? callsign = null) => new(
        hex,
        updatedAtUtc,
        33.1041,
        -96.7083,
        34000,
        "test",
        ParserConfidence.Observed,
        callsign,
        432.5,
        88.2,
        "Test",
        $"adsb-{hex}",
        false,
        new IngestionProvenance(IngestionPath.ImportedDecodedData, "test", "test", "test", "application/json", "test", "1", null, updatedAtUtc, hex));
}
