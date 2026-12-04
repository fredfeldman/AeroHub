using System.Net;
using AeroHub.Api.Services;
using AeroHub.Contracts;
using AeroHub.Decoders.Acars;
using AeroHub.Infrastructure;
using AeroHub.Infrastructure.Imports;

namespace AeroHub.Api.Tests;

public class ExternalDecoderDuplicateTests
{
    private static readonly ImportSourceDefinition Source = new("dumpvdl2-live", "dumpvdl2", "external-decoders", "live", "application/json");

    [Fact]
    public async Task The_same_canned_text_from_two_aircraft_is_two_messages()
    {
        var bus = new InMemoryMessageBus();
        var mapper = CreateMapper(bus);

        var first = await mapper.MapAsync(Record("N123AB", "M01A"), Context(1), CancellationToken.None);
        var second = await mapper.MapAsync(Record("N456CD", "M01A"), Context(2), CancellationToken.None);

        Assert.True(first.Accepted);
        Assert.True(second.Accepted);
        Assert.Equal(2, bus.GetRecent(10).Count);
    }

    [Fact]
    public async Task A_retransmission_from_the_same_aircraft_is_still_a_duplicate()
    {
        var mapper = CreateMapper(new InMemoryMessageBus());

        await mapper.MapAsync(Record("N123AB", "M01A"), Context(1), CancellationToken.None);
        var again = await mapper.MapAsync(Record("N123AB", "M01A"), Context(2), CancellationToken.None);

        Assert.False(again.Accepted);
        Assert.Equal(ExternalDecoderImportMapper.DuplicateRecordCode, again.Code);
    }

    private static ExternalDecoderImportMapper CreateMapper(InMemoryMessageBus bus)
    {
        var clock = new SystemClock();
        return new ExternalDecoderImportMapper(bus, clock, new AcarsMessageParser(), new InMemoryAircraftTrackStore(clock), new MessageSequence(), "dumpvdl2", duplicateWindow: 500);
    }

    private static ExternalDecoderRecord Record(string aircraft, string messageNumber) => new(
        "_d", AviationMessageKind.Acars, "VDL2", "dumpvdl2", "application/json", null, null, "Downlink", true, null, 136.975,
        AircraftIdentifier: aircraft, MessageReference: messageNumber);

    private static ImportRecordContext Context(int line) => new(Source, "dumpvdl2:stdout", line);
}

public class RecentBufferTests
{
    [Fact]
    public void Keeps_only_the_newest_items_in_order_and_counts_the_rest()
    {
        var buffer = new RecentBuffer<int>(3);

        foreach (var item in Enumerable.Range(1, 10))
        {
            buffer.Add(item);
        }

        var (items, skipped) = buffer.Drain();

        Assert.Equal([8, 9, 10], items);
        Assert.Equal(7, skipped);
        Assert.Empty(buffer.Drain().Items);
    }
}

public class NonFiniteInputTests(AeroHubApiFactory factory) : IClassFixture<AeroHubApiFactory>
{
    [Fact]
    public async Task A_nan_slant_correction_is_refused_and_wefax_state_still_works()
    {
        using var client = factory.CreateClient();

        using var refused = await client.PostAsync("/api/wefax/controls?isInverted=false&slantCorrection=NaN", null);
        using var state = await client.GetAsync("/api/wefax/state");

        Assert.Equal(HttpStatusCode.BadRequest, refused.StatusCode);
        Assert.Equal(HttpStatusCode.OK, state.StatusCode);
    }
}
