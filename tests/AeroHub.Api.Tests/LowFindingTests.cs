using System.Net.Http;
using AeroHub.Contracts;
using AeroHub.Core;
using AeroHub.Infrastructure;
using AeroHub.Infrastructure.ExternalDecoders;
using AeroHub.Infrastructure.Imports;
using Microsoft.Extensions.DependencyInjection;

namespace AeroHub.Api.Tests;

public class BoundedLineReaderTests
{
    [Fact]
    public async Task Reads_lines_with_any_terminator_and_a_last_line_without_one()
    {
        var reader = new BoundedLineReader(new StringReader("one\r\ntwo\nthree\r\rfour"), 100);

        Assert.Equal("one", await reader.ReadLineAsync());
        Assert.Equal("two", await reader.ReadLineAsync());
        Assert.Equal("three", await reader.ReadLineAsync());
        Assert.Equal(string.Empty, await reader.ReadLineAsync());
        Assert.Equal("four", await reader.ReadLineAsync());
        Assert.Null(await reader.ReadLineAsync());
    }

    [Fact]
    public async Task Keeps_only_one_character_past_the_limit_of_an_overlong_line()
    {
        var reader = new BoundedLineReader(new StringReader(new string('x', 50_000) + "\nnext\n"), 10);

        var longLine = await reader.ReadLineAsync();

        Assert.Equal(11, longLine!.Length);
        Assert.Equal("next", await reader.ReadLineAsync());
    }

    [Fact]
    public async Task A_crlf_split_across_reads_is_one_terminator()
    {
        // 8192 is the reader's buffer: the \r ends one read and the \n starts the next.
        var reader = new BoundedLineReader(new StringReader(new string('a', 8191) + "\r\nb\n"), 10_000);

        Assert.Equal(8191, (await reader.ReadLineAsync())!.Length);
        Assert.Equal("b", await reader.ReadLineAsync());
        Assert.Null(await reader.ReadLineAsync());
    }
}

public class ReportedAgeTests
{
    [Theory]
    [InlineData(1e308, 86_400)]
    [InlineData(double.NaN, 0)]
    [InlineData(-5, 0)]
    [InlineData(12.5, 12.5)]
    public void Ages_are_clamped_instead_of_throwing(double seconds, double expected)
    {
        Assert.Equal(expected, ReportedAge.FromSeconds(seconds).TotalSeconds);
    }

    [Fact]
    public void Unusable_unix_times_are_null()
    {
        Assert.Null(ReportedAge.FromUnixSeconds(1e20));
        Assert.Null(ReportedAge.FromUnixSeconds(-1));
        Assert.Equal(DateTimeOffset.UnixEpoch.AddSeconds(1_700_000_000), ReportedAge.FromUnixSeconds(1_700_000_000));
    }
}

public class RadioSondeFrameTests
{
    private static readonly DateTimeOffset Now = new(2026, 9, 11, 14, 0, 0, TimeSpan.Zero);
    private static readonly ImportRecordContext Context = new(new ImportSourceDefinition("sondes", "Sondes", "radiosonde", "sondes.ndjson", "application/x-ndjson"), "test", 1);

    [Fact]
    public async Task Frames_without_a_number_are_told_apart_by_time()
    {
        var clock = new FixedClock(Now);
        var mapper = new RadioSondeImportMapper(clock, new InMemorySondeTrackStore(clock));

        var first = await mapper.MapAsync(Frame(null, Now.AddSeconds(-2)), Context, default);
        var second = await mapper.MapAsync(Frame(null, Now.AddSeconds(-1)), Context, default);
        var repeat = await mapper.MapAsync(Frame(null, Now.AddSeconds(-1)), Context, default);
        var untimed = await mapper.MapAsync(Frame(null, null), Context, default);
        var untimedAgain = await mapper.MapAsync(Frame(null, null), Context, default);

        Assert.True(first.Accepted);
        Assert.True(second.Accepted);
        Assert.False(repeat.Accepted);
        Assert.Equal("IMPORT_DUPLICATE_RECORD", repeat.Code);
        Assert.True(untimed.Accepted);

        // Not quarantined as a duplicate; a frame with neither number nor time can't be matched.
        Assert.NotEqual("IMPORT_DUPLICATE_RECORD", untimedAgain.Code);
    }

    private static RadioSondeImportRecord Frame(int? sequence, DateTimeOffset? time) =>
        new("S1234567", "RS41", 33.1, -96.6, 12000, 5, -40, 20, 200, sequence, true, null, null, 403.0, null, null, null, null, time);
}

public class OperatorInputTests
{
    [Fact]
    public async Task A_missing_feeder_or_source_id_is_an_operator_error()
    {
        using var feeders = new FeederManager(new SystemClock());
        var hardware = new HardwareSourceManager(new SystemClock());

        await Assert.ThrowsAsync<InvalidOperationException>(() => feeders.StartFeederAsync(new FeederStartRequest(null!)));
        await Assert.ThrowsAsync<InvalidOperationException>(() => hardware.StartAsync(new HardwareSourceStartRequest(null!, "decoder", 2_400_000, 2_400_000, 1090, false)));
    }

    [Theory]
    [InlineData(500_000)]
    [InlineData(double.NaN)]
    public async Task Rtl_tcp_refuses_sample_rates_the_dongle_cannot_use(double sampleRate)
    {
        var hardware = new HardwareSourceManager(new SystemClock());

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            hardware.StartAsync(new HardwareSourceStartRequest(HardwareSourceManager.RtlTcpSourceId, "decoder", sampleRate, 200_000, 1090, false)));

        Assert.Contains("Sample rate", error.Message);
    }
}

public class SquawkOrderingTests
{
    [Fact]
    public void An_older_status_report_does_not_replace_a_newer_one()
    {
        var now = DateTimeOffset.UtcNow;
        var tracks = new InMemoryAircraftTrackStore(new FixedClock(now));
        Assert.True(tracks.Upsert(TrackFixtures.Track("A1B2C3", now.AddSeconds(-10)) with { Squawk = "1200" }));

        Assert.True(tracks.UpdateStatus("A1B2C3", "7700", null, now.AddSeconds(-1)));
        Assert.False(tracks.UpdateStatus("A1B2C3", "1200", null, now.AddSeconds(-5)));

        Assert.Equal("7700", tracks.GetCurrentTracks().Single().Squawk);
    }

    [Fact]
    public void A_position_older_than_the_last_status_report_keeps_that_status()
    {
        var now = DateTimeOffset.UtcNow;
        var tracks = new InMemoryAircraftTrackStore(new FixedClock(now));
        Assert.True(tracks.Upsert(TrackFixtures.Track("A1B2C3", now.AddSeconds(-10)) with { Squawk = "1200" }));
        Assert.True(tracks.UpdateStatus("A1B2C3", "7700", null, now.AddSeconds(-1)));

        // A newer position, but heard with an older squawk than the report above.
        Assert.True(tracks.Upsert(TrackFixtures.Track("A1B2C3", now.AddSeconds(-3)) with { Squawk = "1200" }));

        Assert.Equal("7700", tracks.GetCurrentTracks().Single().Squawk);
    }
}

public class TrackPersistenceTests
{
    [Fact]
    public async Task Tracks_and_positions_reach_sqlite_once_flushed()
    {
        using var directory = new TestDirectory();
        var now = DateTimeOffset.UtcNow;
        using var recordStore = new SqliteRecordStore(Path.Combine(directory.Path, "aerohub.db"));
        using var tracks = new InMemoryAircraftTrackStore(new FixedClock(now), recordStore);

        for (var second = 0; second < 50; second++)
        {
            tracks.Upsert(TrackFixtures.Track("A1B2C3", now.AddSeconds(second - 60)));
        }

        await tracks.FlushAsync();

        Assert.Equal(50, recordStore.GetPositionHistory("A1B2C3", 500).Count);
        Assert.Equal(now.AddSeconds(-11), recordStore.GetCurrentTracks(now, TimeSpan.FromHours(1)).Single().UpdatedAtUtc);
    }

    [Fact]
    public void Disposing_the_track_store_saves_what_is_still_queued()
    {
        using var directory = new TestDirectory();
        var databasePath = Path.Combine(directory.Path, "aerohub.db");
        var now = DateTimeOffset.UtcNow;

        using (var recordStore = new SqliteRecordStore(databasePath))
        {
            using var tracks = new InMemoryAircraftTrackStore(new FixedClock(now), recordStore);
            tracks.Upsert(TrackFixtures.Track("A1B2C3", now));
        }

        using var reopened = new SqliteRecordStore(databasePath);
        Assert.Single(reopened.GetCurrentTracks(now, TimeSpan.FromHours(1)));
    }

    [Fact]
    public void A_repeated_export_replaces_the_previous_one_and_leaves_no_staging_folder()
    {
        using var directory = new TestDirectory();
        var now = DateTimeOffset.UtcNow;
        using var recordStore = new SqliteRecordStore(Path.Combine(directory.Path, "aerohub.db"));
        recordStore.SaveTrack(TrackFixtures.Track("A1B2C3", now));

        var first = recordStore.ExportSnapshot("manual-snapshot", now);
        recordStore.SaveTrack(TrackFixtures.Track("D4E5F6", now));
        var second = recordStore.ExportSnapshot("manual-snapshot", now);

        Assert.Equal(first.ExportPath, second.ExportPath);
        Assert.Equal(2, File.ReadAllLines(Path.Combine(second.ExportPath, "aircraft-tracks.jsonl")).Length);
        Assert.Equal([second.ExportPath], Directory.GetDirectories(Path.GetDirectoryName(second.ExportPath)!));
    }

    [Fact]
    public void The_jsonl_store_skips_a_half_written_last_line()
    {
        using var directory = new TestDirectory();
        var now = DateTimeOffset.UtcNow;
        new JsonlRecordStore(directory.Path).SavePosition(new AircraftPositionSample("A1B2C3", now, 44.8, -93.2, 34000, 430, 88));
        var positionsFile = Directory.GetFiles(directory.Path, "*position*.jsonl", SearchOption.AllDirectories).Single();
        File.AppendAllText(positionsFile, "{\"aircraftIdentifier\":\"A1B2");

        var reopened = new JsonlRecordStore(directory.Path);

        Assert.Single(reopened.GetPositionHistory("A1B2C3", 10));
    }
}

public class PhotoClientTests(AeroHubApiFactory factory) : IClassFixture<AeroHubApiFactory>
{
    [Fact]
    public void The_photo_client_identifies_itself_and_sends_no_borrowed_referer()
    {
        using var client = factory.Services.GetRequiredService<IHttpClientFactory>().CreateClient("planespotters");

        Assert.StartsWith("AeroHub/", client.DefaultRequestHeaders.UserAgent.ToString());
        Assert.Null(client.DefaultRequestHeaders.Referrer);
    }
}

internal static class TrackFixtures
{
    public static AircraftTrackSnapshot Track(string identifier, DateTimeOffset updatedAtUtc) => new(
        identifier,
        updatedAtUtc,
        44.881,
        -93.221,
        34000,
        "test-source",
        ParserConfidence.Observed,
        "AAL123",
        432.5,
        88.2,
        "Imported ADS-B/readsb",
        $"adsb-{identifier}",
        false,
        new IngestionProvenance(IngestionPath.ImportedDecodedData, "test-source", "Test source", "readsb", "application/x-ndjson", "LowFindingTests", "0.1.0", updatedAtUtc, updatedAtUtc, "test:1"));
}

internal sealed class FixedClock(DateTimeOffset utcNow) : IClock
{
    public DateTimeOffset UtcNow { get; } = utcNow;
}

internal sealed class TestDirectory : IDisposable
{
    public string Path { get; } = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "aerohub-low-tests", Guid.NewGuid().ToString("N"));

    public TestDirectory() => Directory.CreateDirectory(Path);

    public void Dispose()
    {
        try
        {
            Directory.Delete(Path, recursive: true);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
        }
    }
}
