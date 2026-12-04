using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;
using System.Text;
using AeroHub.Contracts;
using AeroHub.Infrastructure;
using AeroHub.Infrastructure.Hardware;

namespace AeroHub.Api.Tests;

public class RtlTcpProtocolTests
{
    [Fact]
    public void The_greeting_names_the_tuner_and_gain_steps()
    {
        var info = RtlTcpProtocol.ParseHeader(FakeRtlTcpServer.Greeting(tunerType: 5, gainCount: 29));

        Assert.Equal("R820T, 29 gain steps", info.Describe());
    }

    [Fact]
    public void Anything_but_an_rtl_tcp_greeting_is_rejected()
    {
        Assert.Throws<InvalidDataException>(() => RtlTcpProtocol.ParseHeader(Encoding.ASCII.GetBytes("HTTP/1.1 200")));
    }

    [Fact]
    public void Tune_commands_are_five_big_endian_bytes_in_client_order()
    {
        var commands = RtlTcpProtocol.TuneCommands(2_400_000, 1090, 40.2);

        Assert.Equal(new byte[] { 0x02, 0x00, 0x24, 0x9F, 0x00 }, commands[0]);
        Assert.Equal(new byte[] { 0x01, 0x40, 0xF8, 0x14, 0x80 }, commands[1]);
        Assert.Equal(new byte[] { 0x03, 0, 0, 0, 1 }, commands[2]);
        Assert.Equal(new byte[] { 0x04, 0, 0, 0x01, 0x92 }, commands[3]);
        Assert.Equal(new byte[] { 0x03, 0, 0, 0, 0 }, Assert.Single(RtlTcpProtocol.TuneCommands(2_400_000, 1090, null), command => command[0] == 0x03));
        Assert.DoesNotContain(RtlTcpProtocol.TuneCommands(2_400_000, 1090, null), command => command[0] == 0x04);
    }

    [Fact]
    public void Levels_reflect_power_and_clipping()
    {
        var quiet = RtlTcpProtocol.MeasureLevel(Enumerable.Repeat((byte)128, 1024).ToArray());
        var fullScale = RtlTcpProtocol.MeasureLevel(Enumerable.Range(0, 1024).Select(index => index % 2 == 0 ? (byte)255 : (byte)0).ToArray());

        Assert.True(quiet.PowerDbfs < -40);
        Assert.Equal(0, quiet.ClippedFraction);
        Assert.Equal(10 * Math.Log10(2), fullScale.PowerDbfs, 3);
        Assert.Equal(1, fullScale.ClippedFraction);
    }
}

public sealed class RtlTcpSourceTests
{
    // The fake server runs on the thread pool, which a busy CI runner can starve for seconds.
    private static readonly TimeSpan SlowRunnerTimeout = TimeSpan.FromSeconds(30);

    [Fact]
    public async Task Starting_rtl_tcp_handshakes_tunes_and_measures_the_stream()
    {
        await using var server = FakeRtlTcpServer.Start();
        using var manager = new HardwareSourceManager(new SystemClock()) { ConnectTimeout = SlowRunnerTimeout };

        var started = await manager.StartAsync(Request(server.Port, gainDb: 40.2));

        Assert.Equal(SourceState.Online, started.State);
        Assert.Equal("R820T, 29 gain steps", started.DeviceInfo);
        Assert.Equal($"127.0.0.1:{server.Port}", started.Endpoint);
        await WaitUntil(() => server.Commands.Count == 4);
        Assert.Equal([(0x02, 1_024_000u), (0x01, 1_090_000_000u), (0x03, 1u), (0x04, 402u)], server.Commands.ToArray());

        await WaitUntil(() => Rtl(manager).Metrics.BuffersReceived > 0);
        var streaming = Rtl(manager);
        Assert.NotNull(streaming.Metrics.SignalLevelDbfs);
        Assert.True(streaming.Metrics.SignalLevelDbfs < 0);
        Assert.False(streaming.Metrics.IsClipping);

        var stopped = await manager.StopAsync("rtl-tcp-local");

        Assert.Equal(SourceState.Offline, stopped.State);
    }

    [Fact]
    public async Task Stopping_straight_after_starting_always_succeeds()
    {
        // The stop can land before the background reader has picked up the stream.
        await using var server = FakeRtlTcpServer.Start();
        using var manager = new HardwareSourceManager(new SystemClock()) { ConnectTimeout = SlowRunnerTimeout };

        for (var attempt = 0; attempt < 25; attempt++)
        {
            Assert.Equal(SourceState.Online, (await manager.StartAsync(Request(server.Port))).State);
            Assert.Equal(SourceState.Offline, (await manager.StopAsync("rtl-tcp-local")).State);
        }
    }

    [Fact]
    public async Task A_server_that_is_not_rtl_tcp_fails_the_start()
    {
        await using var server = FakeRtlTcpServer.Start(greeting: Encoding.ASCII.GetBytes("SSH-2.0-Open"));
        using var manager = new HardwareSourceManager(new SystemClock()) { ConnectTimeout = SlowRunnerTimeout };

        var failed = await manager.StartAsync(Request(server.Port));

        Assert.Equal(SourceState.Failed, failed.State);
        Assert.Contains("RTL0", failed.LastError);
        Assert.Contains(manager.GetDiagnostics(10), diagnostic => diagnostic.Code == "HARDWARE_SOURCE_CONNECT_FAILED");
    }

    [Fact]
    public async Task Nothing_listening_fails_the_start()
    {
        var unusedPort = FakeRtlTcpServer.FreePort();
        using var manager = new HardwareSourceManager(new SystemClock()) { ConnectTimeout = SlowRunnerTimeout };

        var failed = await manager.StartAsync(Request(unusedPort));

        Assert.Equal(SourceState.Failed, failed.State);
        Assert.Contains($"127.0.0.1:{unusedPort}", failed.LastError);
    }

    [Fact]
    public async Task A_dropped_connection_is_reconnected()
    {
        await using var server = FakeRtlTcpServer.Start();
        using var manager = new HardwareSourceManager(new SystemClock()) { ConnectTimeout = SlowRunnerTimeout, ReconnectDelay = TimeSpan.FromMilliseconds(20) };

        await manager.StartAsync(Request(server.Port));
        await WaitUntil(() => server.Connections == 1 && server.Commands.Count == 3);
        server.DropClients();
        await WaitUntil(() => server.Connections == 2 && Rtl(manager).State == SourceState.Online && Rtl(manager).Metrics.ReconnectCount == 1);

        Assert.Contains(manager.GetDiagnostics(20), diagnostic => diagnostic.Code == "HARDWARE_SOURCE_DISCONNECTED");
        Assert.Contains(manager.GetDiagnostics(20), diagnostic => diagnostic.Code == "HARDWARE_SOURCE_RECONNECTED");
        await manager.StopAsync("rtl-tcp-local");
    }

    [Fact]
    public async Task Stopping_while_connecting_leaves_the_source_offline_not_failed()
    {
        // Accepts the connection but never sends the greeting, so the start waits.
        var silent = new TcpListener(IPAddress.Loopback, 0);
        silent.Start();

        try
        {
            using var manager = new HardwareSourceManager(new SystemClock()) { ConnectTimeout = SlowRunnerTimeout };
            var start = manager.StartAsync(Request(((IPEndPoint)silent.LocalEndpoint).Port));
            using var accepted = await silent.AcceptTcpClientAsync();
            await WaitUntil(() => Rtl(manager).State == SourceState.Starting);

            await manager.StopAsync("rtl-tcp-local");
            await start;

            Assert.Equal(SourceState.Offline, Rtl(manager).State);
            Assert.DoesNotContain(manager.GetDiagnostics(20), diagnostic => diagnostic.Code == "HARDWARE_SOURCE_CONNECT_FAILED");
        }
        finally
        {
            silent.Stop();
        }
    }

    [Fact]
    public async Task The_chosen_gain_is_remembered_and_auto_is_saved_as_auto()
    {
        var directory = Directory.CreateTempSubdirectory("aerohub-rtl-gain-").FullName;

        try
        {
            await using var server = FakeRtlTcpServer.Start();
            var settings = new JsonSettingsStore(directory);

            using (var manager = new HardwareSourceManager(new SystemClock(), settings) { ConnectTimeout = SlowRunnerTimeout })
            {
                await manager.StartAsync(Request(server.Port, gainDb: 29.7));
                await manager.StopAsync("rtl-tcp-local");
            }

            using (var reloaded = new HardwareSourceManager(new SystemClock(), new JsonSettingsStore(directory)) { ConnectTimeout = SlowRunnerTimeout })
            {
                Assert.Equal(29.7, Rtl(reloaded).GainDb);
                await reloaded.StartAsync(Request(server.Port, gainDb: null));
                await reloaded.StopAsync("rtl-tcp-local");
            }

            var saved = new JsonSettingsStore(directory).GetSettings().HardwareSources.Single(source => source.SourceId == "rtl-tcp-local");
            Assert.Null(saved.GainDb);
            Assert.True(saved.AgcEnabled);
            Assert.Null(Rtl(new HardwareSourceManager(new SystemClock(), new JsonSettingsStore(directory))).GainDb);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    private static HardwareSourceStartRequest Request(int port, double? gainDb = null) =>
        new("rtl-tcp-local", "wideband-rf-monitor", 1_024_000, 200_000, 1090, true, "127.0.0.1", port, gainDb);

    private static HardwareSourceSnapshot Rtl(HardwareSourceManager manager) => manager.GetSources().Single(source => source.Id == "rtl-tcp-local");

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

/// <summary>
/// A minimal rtl_tcp: greets each client, records the 5-byte commands it sends, and streams
/// a low-level noise-like IQ signal until the client goes away.
/// </summary>
internal sealed class FakeRtlTcpServer : IAsyncDisposable
{
    private readonly TcpListener _listener;
    private readonly byte[] _greeting;
    private readonly CancellationTokenSource _stop = new();
    private readonly List<TcpClient> _clients = [];
    private readonly Task _acceptLoop;
    private int _connections;

    private FakeRtlTcpServer(byte[] greeting)
    {
        _greeting = greeting;
        _listener = new TcpListener(IPAddress.Loopback, 0);
        _listener.Start();
        _acceptLoop = AcceptAsync();
    }

    public int Port => ((IPEndPoint)_listener.LocalEndpoint).Port;

    public int Connections => Volatile.Read(ref _connections);

    public System.Collections.Concurrent.ConcurrentQueue<(byte Command, uint Parameter)> Commands { get; } = new();

    public static FakeRtlTcpServer Start(byte[]? greeting = null) => new(greeting ?? Greeting(5, 29));

    public static byte[] Greeting(uint tunerType, uint gainCount)
    {
        var header = new byte[12];
        Encoding.ASCII.GetBytes("RTL0").CopyTo(header, 0);
        BinaryPrimitives.WriteUInt32BigEndian(header.AsSpan(4), tunerType);
        BinaryPrimitives.WriteUInt32BigEndian(header.AsSpan(8), gainCount);
        return header;
    }

    public static int FreePort()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        return port;
    }

    public void DropClients()
    {
        lock (_clients)
        {
            foreach (var client in _clients)
            {
                client.Client.LingerState = new LingerOption(true, 0);
                client.Dispose();
            }

            _clients.Clear();
        }
    }

    public async ValueTask DisposeAsync()
    {
        _stop.Cancel();
        _listener.Stop();
        DropClients();

        try
        {
            await _acceptLoop;
        }
        catch (Exception exception) when (exception is OperationCanceledException or SocketException or ObjectDisposedException)
        {
        }
    }

    private async Task AcceptAsync()
    {
        while (!_stop.IsCancellationRequested)
        {
            var client = await _listener.AcceptTcpClientAsync(_stop.Token);
            Interlocked.Increment(ref _connections);

            lock (_clients)
            {
                _clients.Add(client);
            }

            _ = ServeAsync(client);
        }
    }

    private async Task ServeAsync(TcpClient client)
    {
        try
        {
            var stream = client.GetStream();
            await stream.WriteAsync(_greeting, _stop.Token);
            _ = ReadCommandsAsync(stream);
            var iq = new byte[16 * 1024];
            var random = new Random(7);

            for (var index = 0; index < iq.Length; index++)
            {
                iq[index] = (byte)(128 + random.Next(-20, 21));
            }

            while (!_stop.IsCancellationRequested)
            {
                await stream.WriteAsync(iq, _stop.Token);
                await Task.Delay(5, _stop.Token);
            }
        }
        catch (Exception exception) when (exception is IOException or SocketException or ObjectDisposedException or OperationCanceledException)
        {
            // Client went away or the test is over.
        }
    }

    private async Task ReadCommandsAsync(NetworkStream stream)
    {
        var command = new byte[5];

        try
        {
            while (true)
            {
                await stream.ReadExactlyAsync(command, _stop.Token);
                Commands.Enqueue((command[0], BinaryPrimitives.ReadUInt32BigEndian(command.AsSpan(1))));
            }
        }
        catch (Exception exception) when (exception is IOException or SocketException or ObjectDisposedException or OperationCanceledException or EndOfStreamException)
        {
        }
    }
}
