using System.Net;
using System.Net.Sockets;
using System.Threading.Channels;
using AeroHub.Contracts;

namespace AeroHub.Infrastructure.Feeders;

/// <summary>A batch of SBS-1 lines for one track update.</summary>
internal readonly record struct SbsChunk(byte[] Bytes, int Lines);

/// <summary>
/// Where SBS-1 lines go. Sending never blocks the track update that produced the lines:
/// each connection has a bounded queue, and lines that don't fit (a slow client, or no
/// connection at all) are counted as dropped.
/// </summary>
internal abstract class SbsOutput(Func<DateTimeOffset> now, Action<string, string, string> report) : IAsyncDisposable
{
    protected const int QueueCapacity = 4096;
    private long _linesSent;
    private long _bytesSent;
    private long _linesDropped;
    private long _lastSentTicks;

    public long LinesSent => Interlocked.Read(ref _linesSent);

    public long BytesSent => Interlocked.Read(ref _bytesSent);

    public long LinesDropped => Interlocked.Read(ref _linesDropped);

    public DateTimeOffset? LastSentAtUtc => Interlocked.Read(ref _lastSentTicks) is var ticks and > 0 ? new DateTimeOffset(ticks, TimeSpan.Zero) : null;

    public abstract int ConnectedClients { get; }

    public SourceState State { get; protected set; } = SourceState.Starting;

    public string? LastError { get; protected set; }

    protected Action<string, string, string> Report { get; } = report;

    public abstract Task StartAsync(CancellationToken cancellationToken);

    public abstract void Send(SbsChunk chunk);

    public abstract ValueTask DisposeAsync();

    protected void CountSent(SbsChunk chunk)
    {
        Interlocked.Add(ref _linesSent, chunk.Lines);
        Interlocked.Add(ref _bytesSent, chunk.Bytes.Length);
        Interlocked.Exchange(ref _lastSentTicks, now().UtcTicks);
    }

    protected void CountDropped(SbsChunk chunk) => Interlocked.Add(ref _linesDropped, chunk.Lines);

    protected static Channel<SbsChunk> CreateQueue() => Channel.CreateBounded<SbsChunk>(new BoundedChannelOptions(QueueCapacity)
    {
        FullMode = BoundedChannelFullMode.Wait,
        SingleReader = true,
    });
}

/// <summary>Serves SBS-1 on a local port, as dump1090 does on 30003, to any number of readers (up to a limit).</summary>
internal sealed class SbsServerOutput(string host, int port, Func<DateTimeOffset> now, Action<string, string, string> report) : SbsOutput(now, report)
{
    private const int MaximumClients = 16;
    private readonly CancellationTokenSource _stop = new();
    private readonly List<Client> _clients = [];
    private readonly object _lifecycle = new();
    private TcpListener? _listener;
    private Task _acceptLoop = Task.CompletedTask;

    public override int ConnectedClients
    {
        get
        {
            lock (_clients)
            {
                return _clients.Count;
            }
        }
    }

    public override Task StartAsync(CancellationToken cancellationToken)
    {
        var address = string.Equals(host, "localhost", StringComparison.OrdinalIgnoreCase)
            ? IPAddress.Loopback
            : IPAddress.TryParse(host, out var parsed) ? parsed : throw new InvalidOperationException($"'{host}' is not an IP address to listen on (use 127.0.0.1, or 0.0.0.0 for every interface).");

        // Under the same lock as DisposeAsync: a feeder stopped while it was starting must not
        // be left holding the port with nothing to close it.
        lock (_lifecycle)
        {
            if (_stop.IsCancellationRequested)
            {
                return Task.CompletedTask;
            }

            try
            {
                _listener = new TcpListener(address, port);
                _listener.Start();
            }
            catch (SocketException exception)
            {
                throw new InvalidOperationException($"Could not listen on {host}:{port}: {exception.Message}", exception);
            }

            State = SourceState.Online;
            _acceptLoop = AcceptAsync(_listener, _stop.Token);
        }

        return Task.CompletedTask;
    }

    public override void Send(SbsChunk chunk)
    {
        lock (_clients)
        {
            foreach (var client in _clients)
            {
                if (!client.Queue.Writer.TryWrite(chunk))
                {
                    CountDropped(chunk);
                }
            }
        }
    }

    public override async ValueTask DisposeAsync()
    {
        lock (_lifecycle)
        {
            _stop.Cancel();
            _listener?.Stop();
        }

        Client[] clients;

        lock (_clients)
        {
            clients = [.. _clients];
            _clients.Clear();
        }

        foreach (var client in clients)
        {
            client.Close();
        }

        try
        {
            await _acceptLoop.WaitAsync(TimeSpan.FromSeconds(5));
        }
        catch (Exception exception) when (exception is OperationCanceledException or SocketException or ObjectDisposedException or TimeoutException)
        {
        }
    }

    private async Task AcceptAsync(TcpListener listener, CancellationToken token)
    {
        while (!token.IsCancellationRequested)
        {
            TcpClient tcpClient;

            try
            {
                tcpClient = await listener.AcceptTcpClientAsync(token);
            }
            catch (Exception exception) when (exception is OperationCanceledException or SocketException or ObjectDisposedException)
            {
                return;
            }

            var remote = tcpClient.Client.RemoteEndPoint?.ToString() ?? "unknown";
            var client = new Client(tcpClient, CreateQueue());

            lock (_clients)
            {
                if (_clients.Count >= MaximumClients)
                {
                    client.Close();
                    Report("Warning", "FEEDER_CLIENT_REJECTED", $"Refused SBS client {remote}: already serving {MaximumClients} clients.");
                    continue;
                }

                _clients.Add(client);
            }

            Report("Info", "FEEDER_CLIENT_CONNECTED", $"SBS client {remote} connected.");
            _ = ServeAsync(client, remote, token);

            // Readers don't send anything, so without a read a reader that disconnects while no
            // aircraft are flowing would stay listed (and count toward the limit) until the next
            // write failed. When the peer closes, closing the client ends ServeAsync too.
            _ = SbsSockets.WatchForCloseAsync(tcpClient, token).ContinueWith(_ => client.Close(), TaskScheduler.Default);
        }
    }

    private async Task ServeAsync(Client client, string remote, CancellationToken token)
    {
        try
        {
            var stream = client.TcpClient.GetStream();

            await foreach (var chunk in client.Queue.Reader.ReadAllAsync(token))
            {
                await stream.WriteAsync(chunk.Bytes, token);
                CountSent(chunk);
            }
        }
        catch (Exception exception) when (exception is IOException or SocketException or ObjectDisposedException or OperationCanceledException or InvalidOperationException)
        {
        }
        finally
        {
            bool removed;

            lock (_clients)
            {
                removed = _clients.Remove(client);
            }

            client.Close();

            if (removed && !token.IsCancellationRequested)
            {
                Report("Info", "FEEDER_CLIENT_DISCONNECTED", $"SBS client {remote} disconnected.");
            }
        }
    }

    private sealed record Client(TcpClient TcpClient, Channel<SbsChunk> Queue)
    {
        public void Close()
        {
            Queue.Writer.TryComplete();
            TcpClient.Dispose();
        }
    }
}

/// <summary>
/// Pushes SBS-1 to a receiver's SBS input. Reconnects with a growing delay (up to a minute)
/// whenever the connection drops; lines produced while disconnected are dropped rather than
/// queued, so a reconnect never replays stale positions.
/// </summary>
internal sealed class SbsOutboundOutput(string host, int port, Func<DateTimeOffset> now, Action<string, string, string> report) : SbsOutput(now, report)
{
    private static readonly TimeSpan ConnectTimeout = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan MaximumRetryDelay = TimeSpan.FromSeconds(60);
    private readonly CancellationTokenSource _stop = new();
    private Channel<SbsChunk> _queue = CreateQueue();
    private Task _run = Task.CompletedTask;
    private volatile bool _connected;

    public TimeSpan RetryDelay { get; init; } = TimeSpan.FromSeconds(2);

    public override int ConnectedClients => _connected ? 1 : 0;

    public override Task StartAsync(CancellationToken cancellationToken)
    {
        _run = Task.Run(() => RunAsync(_stop.Token), CancellationToken.None);
        return Task.CompletedTask;
    }

    public override void Send(SbsChunk chunk)
    {
        if (!_connected || !_queue.Writer.TryWrite(chunk))
        {
            CountDropped(chunk);
        }
    }

    public override async ValueTask DisposeAsync()
    {
        _stop.Cancel();
        _queue.Writer.TryComplete();

        try
        {
            await _run.WaitAsync(TimeSpan.FromSeconds(5));
        }
        catch (Exception exception) when (exception is OperationCanceledException or TimeoutException)
        {
        }
    }

    private async Task RunAsync(CancellationToken token)
    {
        var failures = 0;

        while (!token.IsCancellationRequested)
        {
            using var client = new TcpClient { NoDelay = true };

            try
            {
                using (var timeout = CancellationTokenSource.CreateLinkedTokenSource(token))
                {
                    timeout.CancelAfter(ConnectTimeout);
                    await client.ConnectAsync(host, port, timeout.Token);
                }

                failures = 0;
                _queue = CreateQueue();
                _connected = true;
                State = SourceState.Online;
                LastError = null;
                Report("Info", "FEEDER_CONNECTED", $"Connected to {host}:{port}; pushing SBS-1.");
                var stream = client.GetStream();

                // The receiver never sends anything; a read that ends means it closed the
                // connection, which a write would otherwise only notice once aircraft flow again.
                using var connection = CancellationTokenSource.CreateLinkedTokenSource(token);
                var watcher = SbsSockets.WatchForCloseAsync(client, connection.Token)
                    .ContinueWith(_ => connection.Cancel(), CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);

                try
                {
                    await foreach (var chunk in _queue.Reader.ReadAllAsync(connection.Token))
                    {
                        await stream.WriteAsync(chunk.Bytes, connection.Token);
                        CountSent(chunk);
                    }
                }
                catch (OperationCanceledException) when (!token.IsCancellationRequested)
                {
                    throw new IOException("the receiver closed the connection");
                }
                finally
                {
                    connection.Cancel();
                    await watcher.ConfigureAwait(false);
                }
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested)
            {
                return;
            }
            catch (Exception exception) when (exception is SocketException or IOException or OperationCanceledException or ObjectDisposedException)
            {
                var wasConnected = _connected;
                _connected = false;
                _queue.Writer.TryComplete();
                failures++;
                var delay = TimeSpan.FromTicks(Math.Min(MaximumRetryDelay.Ticks, RetryDelay.Ticks * (1L << Math.Min(failures - 1, 10))));
                var reason = exception is OperationCanceledException ? "no answer" : exception.Message;
                State = SourceState.Degraded;
                LastError = $"{(wasConnected ? "Lost" : "Could not reach")} {host}:{port} ({reason}); retrying in {delay.TotalSeconds:0} s.";

                // Report the first failure and every tenth after it, not a warning a minute forever.
                if (wasConnected || failures == 1 || failures % 10 == 0)
                {
                    Report("Warning", "FEEDER_DISCONNECTED", LastError);
                }

                try
                {
                    await Task.Delay(delay, token);
                }
                catch (OperationCanceledException)
                {
                    return;
                }
            }
            finally
            {
                _connected = false;
            }
        }
    }
}

internal static class SbsSockets
{
    /// <summary>
    /// Completes when the peer closes the connection (or it fails, or the token is cancelled).
    /// Anything the peer sends is read and ignored.
    /// </summary>
    public static async Task WatchForCloseAsync(TcpClient client, CancellationToken token)
    {
        var buffer = new byte[256];

        try
        {
            var stream = client.GetStream();

            while (await stream.ReadAsync(buffer, token) > 0)
            {
            }
        }
        catch (Exception exception) when (exception is IOException or SocketException or ObjectDisposedException or OperationCanceledException or InvalidOperationException)
        {
        }
    }
}
