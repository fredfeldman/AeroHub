using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text.Json.Serialization;
using AeroHub.Api.Services;
using AeroHub.Contracts;
using AeroHub.Core;
using Microsoft.AspNetCore.SignalR.Client;
using Microsoft.Extensions.DependencyInjection;
using Xunit.Abstractions;

namespace AeroHub.Api.Tests;

/// <summary>
/// A fact that only runs when <c>AEROHUB_SOAK_SECONDS</c> is set, so the normal test run and
/// CI stay fast. Example: <c>$env:AEROHUB_SOAK_SECONDS = 600; dotnet test --filter Category=Soak</c>.
/// </summary>
public sealed class SoakFactAttribute : FactAttribute
{
    public const string DurationVariable = "AEROHUB_SOAK_SECONDS";

    public SoakFactAttribute()
    {
        if (!int.TryParse(Environment.GetEnvironmentVariable(DurationVariable), out var seconds) || seconds <= 0)
        {
            Skip = $"Soak test; set {DurationVariable} to a duration in seconds to run it.";
        }
    }

    public static TimeSpan Duration =>
        TimeSpan.FromSeconds(int.TryParse(Environment.GetEnvironmentVariable(DurationVariable), out var seconds) ? seconds : 0);
}

/// <summary>
/// Runs the real API in-process with a live hub client under a busy-sky load: a few hundred
/// aircraft updating every second plus a steady message stream, all persisted to SQLite. Fails
/// if memory keeps growing after warm-up, the track store stops pruning, or the client falls
/// behind or disconnects.
/// </summary>
[Trait("Category", "Soak")]
public sealed class SoakTests(ITestOutputHelper output) : IDisposable
{
    private const int AircraftCount = 400;
    private const int MessagesPerSecond = 20;
    private const long AllowedManagedGrowthBytes = 64L * 1024 * 1024;

    private readonly AeroHubApiFactory _factory = new();

    [SoakFact]
    public async Task Api_stays_bounded_under_sustained_load()
    {
        var duration = SoakFactAttribute.Duration;
        var warmUp = TimeSpan.FromSeconds(Math.Min(30, duration.TotalSeconds / 4));
        var server = _factory.Server;
        var batches = 0L;
        var tracksReceived = 0L;
        var messagesReceived = 0L;
        var disconnected = new ConcurrentQueue<Exception?>();

        await using var connection = new HubConnectionBuilder()
            .WithUrl(new Uri(server.BaseAddress, "/hubs/aerohub"), options =>
            {
                options.HttpMessageHandlerFactory = _ => server.CreateHandler();
                options.Transports = Microsoft.AspNetCore.Http.Connections.HttpTransportType.LongPolling;
            })
            .AddJsonProtocol(options => options.PayloadSerializerOptions.Converters.Add(new JsonStringEnumConverter()))
            .Build();

        connection.On<List<AircraftTrackSnapshot>>(SignalRMessageBroadcaster.AircraftBatchEvent, batch =>
        {
            Interlocked.Increment(ref batches);
            Interlocked.Add(ref tracksReceived, batch.Count);
        });
        connection.On<NormalizedAviationMessage>("message.received", _ => Interlocked.Increment(ref messagesReceived));
        connection.Closed += exception =>
        {
            disconnected.Enqueue(exception);
            return Task.CompletedTask;
        };

        await connection.StartAsync();

        var store = _factory.Services.GetRequiredService<IAircraftTrackStore>();
        var bus = _factory.Services.GetRequiredService<IMessageBus>();
        var clock = _factory.Services.GetRequiredService<IClock>();
        var sequence = _factory.Services.GetRequiredService<IMessageSequence>();
        var stopwatch = Stopwatch.StartNew();
        long? baselineBytes = null;
        var peakBytes = 0L;
        var second = 0;
        var messagesPublished = 0L;

        while (stopwatch.Elapsed < duration)
        {
            var tickStart = stopwatch.Elapsed;
            var now = clock.UtcNow;
            second++;

            for (var aircraft = 0; aircraft < AircraftCount; aircraft++)
            {
                store.Upsert(CreateTrack(aircraft, second, now));
            }

            for (var message = 0; message < MessagesPerSecond; message++)
            {
                await bus.PublishAsync(CreateMessage(sequence.Next(), now));
                messagesPublished++;
            }

            if (baselineBytes is null && stopwatch.Elapsed >= warmUp)
            {
                baselineBytes = MeasureManagedBytes();
                output.WriteLine($"Baseline after {warmUp.TotalSeconds:0}s warm-up: {baselineBytes / 1024 / 1024} MB managed.");
            }

            if (second % 30 == 0)
            {
                var managed = MeasureManagedBytes();
                peakBytes = Math.Max(peakBytes, managed);
                output.WriteLine(
                    $"{stopwatch.Elapsed:mm\\:ss} managed={managed / 1024 / 1024}MB ws={Environment.WorkingSet / 1024 / 1024}MB " +
                    $"tracks={store.GetCurrentTracks().Count} batches={Interlocked.Read(ref batches)} " +
                    $"tracksRx={Interlocked.Read(ref tracksReceived)} msgsRx={Interlocked.Read(ref messagesReceived)}/{messagesPublished}");
            }

            var remaining = TimeSpan.FromSeconds(1) - (stopwatch.Elapsed - tickStart);

            if (remaining > TimeSpan.Zero)
            {
                await Task.Delay(remaining);
            }
        }

        // Let the last batch and messages drain.
        await Task.Delay(TimeSpan.FromSeconds(2));

        var finalBytes = MeasureManagedBytes();
        var growth = finalBytes - (baselineBytes ?? finalBytes);
        var updatesSent = (long)second * AircraftCount;

        output.WriteLine(
            $"Done after {second}s: final managed={finalBytes / 1024 / 1024}MB peak={peakBytes / 1024 / 1024}MB growth={growth / 1024 / 1024}MB, " +
            $"{updatesSent} track updates coalesced into {Interlocked.Read(ref tracksReceived)} sent in {Interlocked.Read(ref batches)} batches.");

        Assert.Empty(disconnected);
        Assert.Equal(AircraftCount, store.GetCurrentTracks().Count);
        Assert.True(growth < AllowedManagedGrowthBytes, $"Managed memory grew {growth / 1024 / 1024} MB after warm-up.");
        Assert.True(Interlocked.Read(ref tracksReceived) <= updatesSent, "More track updates were sent than produced.");
        Assert.True(Interlocked.Read(ref messagesReceived) >= messagesPublished * 0.99, $"Client received {messagesReceived} of {messagesPublished} messages.");
    }

    public void Dispose() => _factory.Dispose();

    private static long MeasureManagedBytes()
    {
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();
        return GC.GetTotalMemory(forceFullCollection: true);
    }

    private static AircraftTrackSnapshot CreateTrack(int index, int second, DateTimeOffset now)
    {
        var hex = $"5{index:X5}";
        var angle = (index * 7 + second) * Math.PI / 180;
        return new AircraftTrackSnapshot(
            hex,
            now,
            33.1 + Math.Sin(angle) * (index % 50) / 20,
            -96.7 + Math.Cos(angle) * (index % 50) / 20,
            1000 + index * 50,
            "soak",
            ParserConfidence.Observed,
            $"SOK{index:D3}",
            250,
            (index * 7 + second) % 360,
            "Soak",
            $"adsb-{hex}",
            false,
            new IngestionProvenance(IngestionPath.ImportedDecodedData, "soak", "soak", "soak", "application/json", "soak", "1", null, now, hex));
    }

    private static NormalizedAviationMessage CreateMessage(long sequence, DateTimeOffset now) => new(
        $"soak-{sequence}",
        sequence,
        now,
        AviationMessageKind.Acars,
        $"Soak message {sequence}",
        null,
        $"5{sequence % AircraftCount:X5}",
        "VHF",
        131.55,
        ParserConfidence.Observed,
        new IngestionProvenance(IngestionPath.ImportedDecodedData, "soak", "soak", "soak", "text/plain", "soak", "1", null, now, $"soak-{sequence}"),
        $"SOAK {sequence}",
        []);
}
