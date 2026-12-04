using System.Collections.Concurrent;
using System.Text.Json.Serialization;
using AeroHub.Api.Services;
using AeroHub.Contracts;
using AeroHub.Core;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.SignalR.Client;
using Microsoft.Extensions.DependencyInjection;

namespace AeroHub.Api.Tests;

public class CoalescingBufferTests
{
    [Fact]
    public void Keeps_only_the_latest_value_per_key()
    {
        var buffer = new CoalescingBuffer<int>();

        buffer.Add("a", 1);
        buffer.Add("b", 10);
        buffer.Add("a", 2);
        buffer.Add("a", 3);

        Assert.Equal(2, buffer.Count);
        Assert.Equal([3, 10], buffer.Drain().Order());
    }

    [Fact]
    public void Drain_empties_the_buffer()
    {
        var buffer = new CoalescingBuffer<int>();
        buffer.Add("a", 1);

        Assert.Single(buffer.Drain());
        Assert.Empty(buffer.Drain());
        Assert.Equal(0, buffer.Count);
    }

    [Fact]
    public void Concurrent_adds_are_not_lost()
    {
        var buffer = new CoalescingBuffer<int>();

        Parallel.For(0, 1000, i => buffer.Add($"key-{i}", i));

        Assert.Equal(1000, buffer.Drain().Count);
    }
}

/// <summary>
/// A batch interval long enough that the burst below lands in a few flushes even on a slow CI
/// machine, where each track update (with its SQLite write) can take longer than the default
/// 250 ms window divided by the number of aircraft.
/// </summary>
public sealed class SlowAircraftBatchApiFactory : AeroHubApiFactory
{
    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        base.ConfigureWebHost(builder);
        builder.UseSetting("SignalR:AircraftBatchIntervalMilliseconds", "2000");
    }
}

public class AircraftBatchBroadcastTests(SlowAircraftBatchApiFactory factory) : IClassFixture<SlowAircraftBatchApiFactory>
{
    [Fact]
    public async Task A_burst_of_track_updates_reaches_clients_as_coalesced_batches()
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

        var batches = new ConcurrentQueue<List<AircraftTrackSnapshot>>();
        connection.On<List<AircraftTrackSnapshot>>(SignalRMessageBroadcaster.AircraftBatchEvent, batch => batches.Enqueue(batch));

        await connection.StartAsync();

        try
        {
            var store = factory.Services.GetRequiredService<IAircraftTrackStore>();
            var clock = factory.Services.GetRequiredService<IClock>();
            var start = clock.UtcNow;
            const int aircraftCount = 20;
            const int updatesPerAircraft = 10;

            for (var update = 1; update <= updatesPerAircraft; update++)
            {
                for (var aircraft = 0; aircraft < aircraftCount; aircraft++)
                {
                    store.Upsert(CreateTrack($"BC{aircraft:X4}", start.AddSeconds(update), altitudeFeet: update * 100));
                }
            }

            var deadline = DateTime.UtcNow.AddSeconds(10);

            while (DateTime.UtcNow < deadline && LatestAltitudes(batches).Count(pair => pair.Value == updatesPerAircraft * 100) < aircraftCount)
            {
                await Task.Delay(50);
            }

            var latest = LatestAltitudes(batches);
            var delivered = batches.Sum(batch => batch.Count(track => track.AircraftIdentifier.StartsWith("BC", StringComparison.Ordinal)));

            Assert.Equal(aircraftCount, latest.Count);
            Assert.All(latest.Values, altitude => Assert.Equal(updatesPerAircraft * 100, altitude));
            // 200 updates went in; coalescing must send far fewer (one per aircraft per flush).
            Assert.True(delivered < aircraftCount * updatesPerAircraft, $"Expected coalescing, but {delivered} track updates were sent.");
        }
        finally
        {
            await connection.DisposeAsync();
        }
    }

    private static Dictionary<string, double?> LatestAltitudes(IEnumerable<List<AircraftTrackSnapshot>> batches)
    {
        var latest = new Dictionary<string, double?>();

        foreach (var track in batches.ToArray().SelectMany(batch => batch).Where(track => track.AircraftIdentifier.StartsWith("BC", StringComparison.Ordinal)))
        {
            latest[track.AircraftIdentifier] = track.AltitudeFeet;
        }

        return latest;
    }

    private static AircraftTrackSnapshot CreateTrack(string hex, DateTimeOffset updatedAtUtc, double altitudeFeet) => new(
        hex,
        updatedAtUtc,
        32.9,
        -96.7,
        altitudeFeet,
        "test",
        ParserConfidence.Observed,
        null,
        null,
        null,
        "Test",
        $"adsb-{hex}",
        false,
        new IngestionProvenance(IngestionPath.ImportedDecodedData, "test", "test", "test", "application/json", "test", "1", null, updatedAtUtc, hex));
}
