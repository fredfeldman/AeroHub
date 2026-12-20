using AeroHub.Contracts;
using AeroHub.Core;
using AeroHub.Decoders.Acars;
using AeroHub.Infrastructure;
using AeroHub.Infrastructure.ExternalDecoders;

namespace AeroHub.Api.Tests;

public class DumpDecoderJsonAdapterTests
{
    // Shapes follow dumphfdl 1.4 / dumpvdl2 2.x `--output decoded:json` output.
    public const string HfdlAcarsFrame = """{"hfdl":{"app":{"name":"dumphfdl","ver":"1.4.1"},"station":"KDFW-HF","t":{"sec":1788796800,"usec":250000},"freq":8942000,"bit_rate":1800,"sig_level":-28.4,"noise_level":-45.1,"slot":"S","lpdu":{"err":false,"src":{"type":"Aircraft","id":12,"ac_info":{"icao":"A1B2C3"}},"dst":{"type":"Ground station","id":2,"name":"San Francisco, California"},"type":{"id":13,"name":"Unnumbered data"},"hfnpdu":{"err":false,"type":{"id":255,"name":"Enveloped data"},"acars":{"err":false,"crc_ok":true,"more":false,"reg":".N800HF","mode":"2","label":"H1","blk_id":"5","ack":"!","flight":"UA0123","msg_num":"D01","msg_num_seq":"A","msg_text":"#DFB REQUEST WX KSFO"}}}}}""";

    public const string HfdlSquitter = """{"hfdl":{"app":{"name":"dumphfdl","ver":"1.4.1"},"t":{"sec":1788796801,"usec":0},"freq":8942000,"spdu":{"err":false,"src":{"type":"Ground station","id":2,"name":"San Francisco, California"}}}}""";

    public const string Vdl2AcarsFrame = """{"vdl2":{"app":{"name":"dumpvdl2","ver":"2.3.0"},"t":{"sec":1788796802,"usec":0},"freq":136975000,"idx":0,"sig_level":-21.3,"noise_level":-47.9,"avlc":{"src":{"addr":"AB12CD","type":"Aircraft","status":"Airborne"},"dst":{"addr":"10916D","type":"Ground station"},"cr":"Command","frame_type":"I","acars":{"err":false,"crc_ok":true,"more":false,"reg":"","mode":"2","label":"2L","blk_id":"3","ack":"!","flight":"DL0456","msg_num":"M12","msg_text":"POS OUT 1450Z OFF 1503Z"}}}}""";

    [Fact]
    public void Hfdl_acars_frames_become_records()
    {
        var line = DumpDecoderJsonAdapter.Convert(HfdlAcarsFrame);

        Assert.Equal(DumpDecoderLineKind.Message, line.Kind);
        Assert.Equal("1.4.1", line.Version);
        var record = line.Record!;
        Assert.Equal("H1 #DFB REQUEST WX KSFO", record.Payload);
        Assert.Equal("HFDL", record.Transport);
        Assert.Equal("dumphfdl", record.SourceApp);
        Assert.Equal(8.942, record.FrequencyMHz);
        Assert.Equal("N800HF", record.AircraftIdentifier);
        Assert.Equal("KDFW-HF", record.Station);
        Assert.Equal("air-to-ground", record.Direction);
        Assert.True(record.IsValid);
        Assert.Equal(DateTimeOffset.FromUnixTimeSeconds(1788796800).AddMilliseconds(250), record.OriginalTimestampUtc);
    }

    [Fact]
    public void Vdl2_frames_without_a_registration_use_the_aircraft_address()
    {
        var record = DumpDecoderJsonAdapter.Convert(Vdl2AcarsFrame).Record!;

        Assert.Equal("2L POS OUT 1450Z OFF 1503Z", record.Payload);
        Assert.Equal("VDL2", record.Transport);
        Assert.Equal(136.975, record.FrequencyMHz);
        Assert.Equal("AB12CD", record.AircraftIdentifier);
    }

    [Fact]
    public void Frames_without_acars_and_noise_are_told_apart()
    {
        Assert.Equal(DumpDecoderLineKind.NoMessage, DumpDecoderJsonAdapter.Convert(HfdlSquitter).Kind);
        Assert.Equal(DumpDecoderLineKind.Malformed, DumpDecoderJsonAdapter.Convert("Found 1 device(s):").Kind);
        Assert.Equal(DumpDecoderLineKind.Malformed, DumpDecoderJsonAdapter.Convert("""{"adsb":{}}""").Kind);
    }

    [Fact]
    public void Crc_failures_are_marked_invalid()
    {
        var record = DumpDecoderJsonAdapter.Convert(Vdl2AcarsFrame.Replace("\"crc_ok\":true", "\"crc_ok\":false")).Record!;

        Assert.False(record.IsValid);
    }
}

public sealed class ExternalDecoderProcessTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "aerohub-decoder-tests", Guid.NewGuid().ToString("N"));

    public ExternalDecoderProcessTests()
    {
        Directory.CreateDirectory(_directory);
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(_directory, recursive: true);
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }

    [Fact]
    public async Task A_launched_decoder_publishes_its_acars_frames_and_stops_on_request()
    {
        File.WriteAllLines(Path.Combine(_directory, "frames.ndjson"), [DumpDecoderJsonAdapterTests.HfdlAcarsFrame, DumpDecoderJsonAdapterTests.HfdlSquitter, "not json"]);
        var executable = WriteFakeDecoder("dumphfdl", keepRunning: true);
        var bus = new InMemoryMessageBus();
        using var manager = CreateManager(bus);

        await manager.StartAsync("dumphfdl", new ExternalDecoderStartRequest(executable, "--station-id KDFW-HF"));
        await WaitUntil(() => manager.GetProcesses().Single(process => process.Id == "dumphfdl").LinesRead == 3 && bus.GetRecent(5).Count == 1);

        var message = Assert.Single(bus.GetRecent(5));
        Assert.Equal("N800HF", message.AircraftIdentifier);
        Assert.Contains("for N800HF", message.Summary);
        Assert.Equal(IngestionPath.ExternalProcess, message.Provenance.Path);
        Assert.Equal("dumphfdl:stdout:1", message.Provenance.RawReference);
        var running = manager.GetProcesses().Single(process => process.Id == "dumphfdl");
        Assert.Equal(SourceState.Online, running.State);
        Assert.Equal("dumphfdl 1.4.1", running.DetectedVersion);
        var diagnostics = manager.GetDiagnostics(50);
        Assert.Contains(diagnostics, diagnostic => diagnostic.Code == "EXTERNAL_DECODER_MALFORMED_OUTPUT");
        Assert.Contains(diagnostics, diagnostic => diagnostic.Code == "EXTERNAL_DECODER_STDERR"
            && diagnostic.Message.Contains("--station-id KDFW-HF") && diagnostic.Message.Contains(ExternalDecoderProcessManager.JsonOutputArgument));

        var stopped = await manager.StopAsync("dumphfdl");

        Assert.Equal(SourceState.Offline, stopped.State);
        Assert.Null(stopped.ProcessId);
    }

    [Fact]
    public async Task A_launched_acarsdec_publishes_vhf_acars_with_its_own_output_option()
    {
        File.WriteAllLines(Path.Combine(_directory, "frames.ndjson"), [AcarsdecJsonAdapterTests.DownlinkMessage, "Found 1 device(s):"]);
        var executable = WriteFakeDecoder("acarsdec", keepRunning: true);
        var bus = new InMemoryMessageBus();
        using var manager = CreateManager(bus);

        await manager.StartAsync("acarsdec", new ExternalDecoderStartRequest(executable, "--rtlsdr 0 136.800"));
        await WaitUntil(() => manager.GetProcesses().Single(process => process.Id == "acarsdec").LinesRead == 2 && bus.GetRecent(5).Count == 1);

        var message = Assert.Single(bus.GetRecent(5));
        Assert.Equal("N812VA", message.AircraftIdentifier);
        Assert.Equal("VHF ACARS", message.Transport);
        Assert.Equal("acarsdec:stdout:1", message.Provenance.RawReference);
        Assert.Equal("acarsdec 4.1", manager.GetProcesses().Single(process => process.Id == "acarsdec").DetectedVersion);
        Assert.Contains(manager.GetDiagnostics(50), diagnostic => diagnostic.Code == "EXTERNAL_DECODER_STDERR"
            && diagnostic.Message.Contains(ExternalDecoderProcessManager.AcarsdecJsonOutputArgument)
            && !diagnostic.Message.Contains(ExternalDecoderProcessManager.JsonOutputArgument));

        await manager.StopAsync("acarsdec");
    }

    [Fact]
    public async Task A_decoder_that_keeps_exiting_fails_after_its_restart_limit()
    {
        var executable = WriteFakeDecoder("dumpvdl2", keepRunning: false);
        using var manager = CreateManager(new InMemoryMessageBus());

        await manager.StartAsync("dumpvdl2", new ExternalDecoderStartRequest(executable, string.Empty));
        await WaitUntil(() => manager.GetProcesses().Single(process => process.Id == "dumpvdl2").State == SourceState.Failed);

        var failed = manager.GetProcesses().Single(process => process.Id == "dumpvdl2");
        Assert.Equal(3, failed.RestartCount);
        Assert.Contains("exited with code 3", failed.LastError);
        Assert.Equal(3, manager.GetDiagnostics(50).Count(diagnostic => diagnostic.Code == "EXTERNAL_DECODER_CRASH"));
        Assert.Contains(manager.GetDiagnostics(50), diagnostic => diagnostic.Code == "EXTERNAL_DECODER_RESTART_LIMIT");
    }

    [Fact]
    public async Task A_message_that_cannot_be_stored_or_published_does_not_stop_the_decoder()
    {
        File.WriteAllLines(Path.Combine(_directory, "frames.ndjson"), [DumpDecoderJsonAdapterTests.HfdlAcarsFrame]);
        var executable = WriteFakeDecoder("dumphfdl", keepRunning: true);
        using var manager = CreateManager(new ThrowingMessageBus());

        await manager.StartAsync("dumphfdl", new ExternalDecoderStartRequest(executable, string.Empty));
        await WaitUntil(() => manager.GetDiagnostics(50).Any(diagnostic => diagnostic.Code == "EXTERNAL_DECODER_MESSAGE_FAILED"));

        // Reported, but not treated as a crash: the same process is still running.
        var failure = Assert.Single(manager.GetDiagnostics(50), diagnostic => diagnostic.Code == "EXTERNAL_DECODER_MESSAGE_FAILED");
        Assert.Contains("subscriber failed", failure.Message);
        Assert.DoesNotContain(manager.GetDiagnostics(50), diagnostic => diagnostic.Code == "EXTERNAL_DECODER_CRASH");
        var process = Assert.Single(manager.GetProcesses(), item => item.Id == "dumphfdl");
        Assert.Equal(SourceState.Online, process.State);
        Assert.Equal(0, process.RestartCount);
        await manager.StopAsync("dumphfdl");
    }

    [Fact]
    public async Task A_decoder_that_reaches_its_restart_limit_no_longer_auto_starts()
    {
        var executable = WriteFakeDecoder("dumpvdl2", keepRunning: false);
        var settings = new JsonSettingsStore(Path.Combine(_directory, "settings"));
        var clock = new SystemClock();
        using var manager = new ExternalDecoderProcessManager(clock, new InMemoryMessageBus(), new AcarsMessageParser(), new InMemoryAircraftTrackStore(clock), new MessageSequence(), settings)
        {
            RestartDelay = TimeSpan.FromMilliseconds(20),
            AllowBatchFiles = true,
        };

        await manager.StartAsync("dumpvdl2", new ExternalDecoderStartRequest(executable, "--gain 40"));
        Assert.True(Saved(settings).AutoStart);
        await WaitUntil(() => manager.GetProcesses().Single(process => process.Id == "dumpvdl2").State == SourceState.Failed);

        var saved = Saved(settings);
        Assert.False(saved.AutoStart);
        Assert.Equal(executable, saved.ExecutablePath);
        Assert.Equal("--gain 40", saved.Arguments);

        static ExternalDecoderSettings Saved(JsonSettingsStore store) => store.GetSettings().ExternalDecoders!.Single(entry => entry.ProcessId == "dumpvdl2");
    }

    [Fact]
    public async Task A_stop_whose_request_is_cancelled_still_records_the_decoder_as_stopped()
    {
        var executable = WriteFakeDecoder("dumphfdl", keepRunning: true);
        using var manager = CreateManager(new InMemoryMessageBus());
        await manager.StartAsync("dumphfdl", new ExternalDecoderStartRequest(executable, string.Empty));
        await WaitUntil(() => manager.GetProcesses().Single(process => process.Id == "dumphfdl").ProcessId is not null);

        var stopped = await manager.StopAsync("dumphfdl", new CancellationToken(canceled: true));

        Assert.Equal(SourceState.Offline, stopped.State);
        Assert.Null(stopped.ProcessId);
    }

    [Fact]
    public async Task Only_the_named_decoder_executable_can_be_launched()
    {
        using var manager = CreateManager(new InMemoryMessageBus());
        var other = Path.Combine(_directory, OperatingSystem.IsWindows() ? "calc.exe" : "calc");
        File.WriteAllText(other, string.Empty);

        var wrongName = await Assert.ThrowsAsync<InvalidOperationException>(() => manager.StartAsync("dumphfdl", new ExternalDecoderStartRequest(other)));
        var missing = await Assert.ThrowsAsync<InvalidOperationException>(() => manager.StartAsync("dumphfdl", new ExternalDecoderStartRequest(Path.Combine(_directory, "dumphfdl.exe"))));
        var notLaunchable = await Assert.ThrowsAsync<InvalidOperationException>(() => manager.StartAsync("dump1090", new ExternalDecoderStartRequest()));

        Assert.Contains("must be named dumphfdl", wrongName.Message);

        if (OperatingSystem.IsWindows())
        {
            // A batch file would run through cmd.exe, so its arguments could chain other commands.
            var script = Path.Combine(_directory, "dumphfdl.cmd");
            File.WriteAllText(script, "@echo off");
            var clock = new SystemClock();
            using var production = new ExternalDecoderProcessManager(clock, new InMemoryMessageBus(), new AcarsMessageParser(), new InMemoryAircraftTrackStore(clock), new MessageSequence());
            var batch = await Assert.ThrowsAsync<InvalidOperationException>(() => production.StartAsync("dumphfdl", new ExternalDecoderStartRequest(script, "& calc")));
            Assert.Contains("must be a .exe program", batch.Message);
        }
        Assert.Contains("does not exist", missing.Message);
        Assert.Contains("not launched by AeroHub", notLaunchable.Message);
    }

    private static ExternalDecoderProcessManager CreateManager(IMessageBus bus)
    {
        var clock = new SystemClock();
        return new ExternalDecoderProcessManager(clock, bus, new AcarsMessageParser(), new InMemoryAircraftTrackStore(clock), new MessageSequence())
        {
            RestartDelay = TimeSpan.FromMilliseconds(20),
            AllowBatchFiles = true,
        };
    }

    /// <summary>
    /// Writes a stand-in decoder: it prints its arguments to stderr, replays frames.ndjson to
    /// stdout, then either stays alive (like a real decoder) or exits with code 3.
    /// </summary>
    private string WriteFakeDecoder(string name, bool keepRunning)
    {
        var frames = Path.Combine(_directory, "frames.ndjson");

        if (OperatingSystem.IsWindows())
        {
            var path = Path.Combine(_directory, $"{name}.cmd");
            File.WriteAllLines(path,
            [
                "@echo off",
                "echo args: %* 1>&2",
                $"if exist \"{frames}\" type \"{frames}\"",
                keepRunning ? "ping -n 60 127.0.0.1 >nul" : "exit /b 3",
            ]);
            return path;
        }

        var script = Path.Combine(_directory, name);
        File.WriteAllLines(script,
        [
            "#!/bin/sh",
            "echo \"args: $*\" 1>&2",
            $"[ -f '{frames}' ] && cat '{frames}'",
            keepRunning ? "sleep 60" : "exit 3",
        ]);
        File.SetUnixFileMode(script, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        return script;
    }

    private static bool HasExited(int pid)
    {
        try
        {
            using var process = System.Diagnostics.Process.GetProcessById(pid);
            return process.HasExited;
        }
        catch (ArgumentException)
        {
            return true;
        }
    }

    /// <summary>A bus whose subscriber fails, so every published frame throws.</summary>
    private sealed class ThrowingMessageBus : IMessageBus
    {
        public event EventHandler<NormalizedAviationMessage>? MessageReceived { add { } remove { } }

        public ValueTask PublishAsync(NormalizedAviationMessage message, CancellationToken cancellationToken = default) =>
            throw new InvalidOperationException("subscriber failed");

        public IReadOnlyList<NormalizedAviationMessage> GetRecent(int limit) => [];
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
