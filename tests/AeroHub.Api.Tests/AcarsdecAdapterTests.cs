using AeroHub.Contracts;
using AeroHub.Core;
using AeroHub.Decoders.Acars;
using AeroHub.Infrastructure;
using AeroHub.Infrastructure.ExternalDecoders;
using AeroHub.Infrastructure.Imports;

namespace AeroHub.Api.Tests;

public class AcarsdecJsonAdapterTests
{
    // Shapes follow acarsdec 4.x `--output json` (fmt_json in output.c).
    public const string DownlinkMessage = """{"timestamp":1788800400.125,"station_id":"AEROHUB-VHF","channel":0,"freq":136.800,"level":-31.4,"noise":-47.2,"error":0,"mode":"2","label":"H1","block_id":"4","ack":false,"tail":"N812VA","flight":"UA0812","msgno":"D21A","text":"#DFB REQUEST WX KORD","end":true,"app":{"name":"acarsdec","ver":"4.1"}}""";

    [Fact]
    public void Downlink_messages_become_vhf_acars_records()
    {
        var line = AcarsdecJsonAdapter.Convert(DownlinkMessage);

        Assert.Equal(DumpDecoderLineKind.Message, line.Kind);
        Assert.Equal("4.1", line.Version);
        var record = line.Record!;
        Assert.Equal("H1 #DFB REQUEST WX KORD", record.Payload);
        Assert.Equal("VHF ACARS", record.Transport);
        Assert.Equal("acarsdec", record.SourceApp);
        Assert.Equal(136.8, record.FrequencyMHz);
        Assert.Equal("N812VA", record.AircraftIdentifier);
        Assert.Equal("D21A", record.MessageReference);
        Assert.Equal("AEROHUB-VHF", record.Station);
        Assert.Equal("air-to-ground", record.Direction);
        Assert.Equal("NAK", record.AcknowledgementState);
        Assert.True(record.IsValid);
        Assert.Equal(DateTimeOffset.FromUnixTimeMilliseconds(1788800400125), record.OriginalTimestampUtc);
    }

    [Fact]
    public void Acarsdec_3_registrations_lose_their_leading_dots_and_uplinks_are_ground_to_air()
    {
        var record = AcarsdecJsonAdapter.Convert("""{"timestamp":1788800425.75,"channel":2,"freq":136.65,"level":-35,"error":0,"mode":"2","label":"_d","block_id":"A","ack":"5","tail":".N201AA"}""").Record!;

        Assert.Equal("_d", record.Payload);
        Assert.Equal("N201AA", record.AircraftIdentifier);
        Assert.Equal("ground-to-air", record.Direction);
        Assert.Equal("ACK 5", record.AcknowledgementState);
        Assert.Equal("_d", record.Label);
        Assert.Equal("A", record.BlockId);
        Assert.Null(record.SourceVersion);
    }

    [Fact]
    public void The_del_label_is_spelled_out()
    {
        var record = AcarsdecJsonAdapter.Convert("{\"label\":\"_\\u007f\",\"block_id\":\"B\",\"tail\":\"N201AA\"}").Record!;

        Assert.Equal("_DEL", record.Label);
        Assert.Equal("_DEL", record.Payload);
    }

    [Fact]
    public void Route_records_noise_and_unexpected_types_are_told_apart()
    {
        Assert.Equal(DumpDecoderLineKind.NoMessage, AcarsdecJsonAdapter.Convert("""{"flight":"UA0812","depa":"KORD","dsta":"KSFO"}""").Kind);
        Assert.Equal(DumpDecoderLineKind.Malformed, AcarsdecJsonAdapter.Convert("Found 1 device(s):").Kind);
        Assert.Equal(DumpDecoderLineKind.Malformed, AcarsdecJsonAdapter.Convert("""{"channel":0,"freq":136.8}""").Kind);
        Assert.Equal(DumpDecoderLineKind.Malformed, AcarsdecJsonAdapter.Convert("[1,2]").Kind);

        // Wrong JSON types are ignored field by field, not a reason to drop the message.
        var record = AcarsdecJsonAdapter.Convert("""{"label":"SQ","freq":"x","timestamp":true,"tail":7,"ack":3}""").Record!;
        Assert.Equal("SQ", record.Payload);
        Assert.Null(record.FrequencyMHz);
        Assert.Null(record.OriginalTimestampUtc);
        Assert.Null(record.AircraftIdentifier);
        Assert.Null(record.AcknowledgementState);
        Assert.Null(record.Direction);
    }

    [Theory]
    [InlineData("--rtlsdr 0 136.800", ExternalDecoderProcessManager.AcarsdecJsonOutputArgument)]
    [InlineData("-o 4 -r 0 136.800", "")]
    [InlineData("-o4 -r 0 136.800", "")]
    [InlineData("--output json:file --rtlsdr 0 136.800", "")]
    [InlineData("--output json:file:path=- --rtlsdr 0 136.800", "")]
    // Logging to a file still needs JSON on stdout for AeroHub.
    [InlineData("--output json:file:path=acars.json --rtlsdr 0 136.800", ExternalDecoderProcessManager.AcarsdecJsonOutputArgument)]
    [InlineData("-o 2 -r 0 136.800", ExternalDecoderProcessManager.AcarsdecJsonOutputArgument)]
    public void Acarsdec_gets_a_json_output_option_unless_it_already_writes_json_to_stdout(string arguments, string expected)
    {
        Assert.Equal(expected, ExternalDecoderProcessManager.OutputArgumentFor("acarsdec", arguments));
    }

    [Fact]
    public void Other_decoders_always_get_their_own_output_option()
    {
        Assert.Equal(ExternalDecoderProcessManager.JsonOutputArgument, ExternalDecoderProcessManager.OutputArgumentFor("dumpvdl2", "-o 4"));
    }
}

public class AcarsdecImportTests
{
    [Fact]
    public async Task Sample_import_publishes_vhf_acars_and_quarantines_repeats_and_noise()
    {
        var clock = new SystemClock();
        var bus = new InMemoryMessageBus();
        var manager = new FileNdjsonImportManager(bus, clock, new AcarsMessageParser(), new InMemoryAircraftTrackStore(clock), new EmptyRegistry());

        var result = await manager.StartImportAsync(FileNdjsonImportManager.AcarsdecImportId);
        var messages = bus.GetRecent(10);
        var diagnostics = manager.GetDiagnostics(20);

        Assert.Equal(4, result.AcceptedRecords);
        Assert.Equal(3, result.RejectedRecords);
        Assert.All(messages, message => Assert.Equal("VHF ACARS", message.Transport));
        Assert.All(messages, message => Assert.Equal("acarsdec", message.Provenance.SourceApp));
        Assert.Contains(messages, message => message.AircraftIdentifier == "N812VA" && message.FrequencyMHz == 136.8);
        var uplink = Assert.Single(messages, message => message.AircraftIdentifier == "N201AA");
        Assert.Equal("_d", uplink.Acars?.Label);
        Assert.DoesNotContain(uplink.Warnings, warning => warning.Code == "ACARS_MISSING_LABEL");
        Assert.Contains(diagnostics, diagnostic => diagnostic.Code == "IMPORT_DUPLICATE_RECORD");
        Assert.Contains(diagnostics, diagnostic => diagnostic.Code == "IMPORT_NO_MESSAGE");
        Assert.Contains(diagnostics, diagnostic => diagnostic.Code == "IMPORT_SCHEMA_MISMATCH");
    }

    [Fact]
    public async Task Repeated_uplinks_are_kept_but_a_retransmitted_block_is_not()
    {
        var (manager, bus) = CreateManager();
        string Uplink(string blockId, double timestamp) =>
            $$"""{"timestamp":{{timestamp}},"freq":136.65,"mode":"2","label":"_d","block_id":"{{blockId}}","ack":"5","tail":"N201AA"}""";

        var result = await Upload(manager, Uplink("A", 1788800400), Uplink("B", 1788800440), Uplink("B", 1788800441));

        Assert.Equal(2, result.AcceptedRecords);
        Assert.Equal(1, result.RejectedRecords);
        Assert.Equal(2, bus.GetRecent(10).Count);
    }

    [Fact]
    public async Task Uploaded_lines_with_a_large_libacars_payload_are_accepted()
    {
        var (manager, bus) = CreateManager();
        var report = string.Join(',', Enumerable.Repeat("""{"basic_report":{"lat":41.9,"lon":-87.6,"alt":35000}}""", 80));
        var libacars = "{\"arinc622\":{\"adsc\":{\"tags\":[" + report + "]}}}";
        var line = $$"""{"timestamp":1788800400,"freq":136.8,"mode":"2","label":"H1","block_id":"3","tail":"N812VA","msgno":"D22A","text":"/ADS.N812VA07EE","libacars":{{libacars}}}""";
        Assert.True(line.Length > ImportRules.MaximumRecordBytes);

        var result = await Upload(manager, line);

        Assert.Equal(1, result.AcceptedRecords);
        Assert.Single(bus.GetRecent(10));
    }

    private static (FileNdjsonImportManager Manager, InMemoryMessageBus Bus) CreateManager()
    {
        var clock = new SystemClock();
        var bus = new InMemoryMessageBus();
        return (new FileNdjsonImportManager(bus, clock, new AcarsMessageParser(), new InMemoryAircraftTrackStore(clock), new EmptyRegistry()), bus);
    }

    private static Task<ImportReplayResult> Upload(FileNdjsonImportManager manager, params string[] lines)
    {
        var content = new MemoryStream(System.Text.Encoding.UTF8.GetBytes(string.Join('\n', lines)));
        return manager.ImportFileAsync(FileNdjsonImportManager.AcarsdecImportId, content, "acars.json");
    }

    private sealed class EmptyRegistry : IAircraftRegistryLookup
    {
        public bool TryLookup(string hexAddress, out AircraftRegistryEntry entry)
        {
            entry = default;
            return false;
        }
    }
}
