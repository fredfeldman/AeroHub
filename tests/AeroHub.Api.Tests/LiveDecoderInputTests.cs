using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using AeroHub.Contracts;
using AeroHub.Core;
using AeroHub.Decoders.Acars;
using AeroHub.Infrastructure;

namespace AeroHub.Api.Tests;

public class LiveDecoderInputTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 27, 12, 0, 0, TimeSpan.Zero);

    private readonly InMemoryMessageBus _bus = new();
    private readonly InMemoryAircraftTrackStore _tracks = new(new TestClock());
    private readonly LiveDecoderInput _input;

    public LiveDecoderInputTests()
    {
        _input = new LiveDecoderInput(_bus, new TestClock(), new AcarsMessageParser(), _tracks, new TestRegistry(), new MessageSequence());
    }

    [Fact]
    public async Task Messages_are_published_once_with_their_link_and_source()
    {
        var message = new LiveDecoderMessage(Now, "VDL2", 136.975, "N321QA", "H1", "3", "M01A", "air-to-ground", "TEST MESSAGE");

        var first = await _input.AcceptAsync(new LiveDecoderBatch("Decoder Test", "Decoder Test, copy 1", [message]));
        var second = await _input.AcceptAsync(new LiveDecoderBatch("Decoder Test", "Decoder Test, copy 2", [message]));

        Assert.Equal((1, 0), (first.AcceptedMessages, first.DuplicateMessages));
        Assert.Equal((0, 1), (second.AcceptedMessages, second.DuplicateMessages));
        var published = Assert.Single(_bus.GetRecent(10));
        Assert.Equal("VDL2", published.Transport);
        Assert.Equal("N321QA", published.AircraftIdentifier);
        Assert.Equal("H1", published.Acars?.Label);
        Assert.Equal("Decoder Test, copy 1", published.Provenance.SourceName);
    }

    [Fact]
    public async Task Positions_keep_the_time_the_aircraft_reported()
    {
        var result = await SendAsync(Position(-1, 41.5, hex: "a1b2c3"), Position(-6, 41.0, hex: "a1b2c3"));

        Assert.Equal(2, result.AcceptedPositions);
        var track = Assert.Single(_tracks.GetCurrentTracks());
        Assert.Equal("A1B2C3", track.AircraftIdentifier);
        Assert.Equal(Now.AddMinutes(-1), track.UpdatedAtUtc);
        Assert.Equal(41.5, track.Latitude);
        Assert.Equal("ADS-C over HFDL", track.SourceType);
        Assert.Equal("B738", track.AircraftType);
    }

    [Fact]
    public async Task An_older_position_is_skipped()
    {
        await SendAsync(Position(-1, 41.5, hex: "A1B2C3"));
        var result = await SendAsync(Position(-5, 41.0, hex: "A1B2C3"));

        Assert.Equal((0, 1), (result.AcceptedPositions, result.SkippedPositions));
        Assert.Equal(41.5, Assert.Single(_tracks.GetCurrentTracks()).Latitude);
    }

    [Fact]
    public async Task An_approximate_position_never_replaces_a_precise_one()
    {
        var rough = Position(-3, 41.1, hex: "A1B2C3") with { IsApproximate = true };
        Assert.Equal(1, (await SendAsync(rough)).AcceptedPositions);
        Assert.Equal(1, (await SendAsync(rough with { AtUtc = Now.AddMinutes(-2.5) })).AcceptedPositions);
        Assert.Equal(1, (await SendAsync(Position(-2, 41.123, hex: "A1B2C3"))).AcceptedPositions);
        Assert.Equal(1, (await SendAsync(rough with { AtUtc = Now })).SkippedPositions);
        Assert.Equal(41.123, Assert.Single(_tracks.GetCurrentTracks()).Latitude);
    }

    [Fact]
    public async Task A_registration_joins_the_track_that_has_its_address()
    {
        await SendAsync(Position(-3, 41, hex: "A1B2C3", registration: "D-ABCD"));
        await SendAsync(Position(-1, 42, registration: "DABCD"));
        await SendAsync(Position(-1, 50, registration: "N999ZZ"));

        Assert.Equal(["A1B2C3", "N999ZZ"], _tracks.GetCurrentTracks().Select(track => track.AircraftIdentifier));
        Assert.Equal(42, _tracks.GetCurrentTracks()[0].Latitude);
    }

    [Fact]
    public async Task Bad_records_are_rejected_and_the_rest_kept()
    {
        var result = await _input.AcceptAsync(new LiveDecoderBatch(
            null,
            null,
            [null, new LiveDecoderMessage(Now, "VDL2", 136.9, null, null, null, null, null, "no label")],
            [null, Position(0, 91, hex: "A1B2C3"), Position(60, 41, hex: "A1B2C3"), Position(0, 41), Position(0, 41, hex: "A1B2C3")]));

        Assert.Equal(6, result.RejectedRecords);
        Assert.Equal(6, result.Problems.Count);
        Assert.Equal(1, result.AcceptedPositions);
    }

    [Fact]
    public async Task An_oversized_batch_is_refused()
    {
        var positions = Enumerable.Repeat<LiveDecoderPosition?>(null, LiveDecoderInput.MaximumRecordsPerBatch + 1).ToArray();
        await Assert.ThrowsAsync<InvalidOperationException>(() => SendAsync(positions));
    }

    [Fact]
    public async Task The_endpoint_feeds_the_aircraft_and_message_lists()
    {
        using var factory = new AeroHubApiFactory();
        using var client = factory.CreateClient();
        var json = new JsonSerializerOptions(JsonSerializerDefaults.Web) { Converters = { new JsonStringEnumConverter() } };
        var now = DateTimeOffset.UtcNow;

        var response = await client.PostAsJsonAsync("/api/live/decoders", new LiveDecoderBatch(
            "Decoder Test",
            "Decoder Test",
            [new LiveDecoderMessage(now, "HFDL", 8.9757, "N321QA", "H1", "3", "M01A", "air-to-ground", "TEST")],
            [Position(0, 41, hex: "A1B2C3") with { AtUtc = now }]));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var tracks = await client.GetFromJsonAsync<AircraftTrackSnapshot[]>("/api/aircraft", json);
        var messages = await client.GetFromJsonAsync<NormalizedAviationMessage[]>("/api/messages/recent", json);
        Assert.Contains(tracks!, track => track.AircraftIdentifier == "A1B2C3");
        Assert.Contains(messages!, message => message.Transport == "HFDL" && message.AircraftIdentifier == "N321QA");
    }

    private Task<LiveDecoderBatchResult> SendAsync(params LiveDecoderPosition?[] positions) =>
        _input.AcceptAsync(new LiveDecoderBatch("Decoder Test", "Decoder Test", null, positions));

    private static LiveDecoderPosition Position(double minutes, double latitude, string? hex = null, string? registration = null) =>
        new(Now.AddMinutes(minutes), "HFDL", "ADS-C", hex, registration, null, latitude, -87, 35000);

    private sealed class TestClock : IClock
    {
        public DateTimeOffset UtcNow => Now;
    }

    private sealed class TestRegistry : IAircraftRegistryLookup
    {
        public bool TryLookup(string hexAddress, out AircraftRegistryEntry entry)
        {
            entry = new AircraftRegistryEntry(null, "B738", null);
            return true;
        }
    }
}
