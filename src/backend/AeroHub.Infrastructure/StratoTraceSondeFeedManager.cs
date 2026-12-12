using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using AeroHub.Contracts;
using AeroHub.Core;
using AeroHub.Infrastructure.Imports;

namespace AeroHub.Infrastructure;

/// <summary>
/// Live radiosonde telemetry from StratoTrace. StratoTrace serves the latest frame of every sonde
/// it is decoding at <c>GET /api/sondes</c> and each new frame as a <c>sonde</c> server-sent event at
/// <c>GET /events</c>, both in the radiosonde import record format. The snapshot is read on
/// connect and after every reconnect, so sondes heard while AeroHub was away still appear.
/// </summary>
public sealed class StratoTraceSondeFeedManager : ISondeFeedManager, IDisposable
{
    public const string FeedId = "stratotrace-sonde-feed";
    public const string SnapshotPath = "/api/sondes";
    public const string EventsPath = "/events";
    public const string SnapshotClientName = "stratotrace-sonde-snapshot";
    public const string EventsClientName = "stratotrace-sonde-events";

    private const int MaximumDiagnostics = 200;
    private const int MaximumEventCharacters = 16 * 1024;
    private const int MaximumSnapshotBytes = 4 * 1024 * 1024;

    /// <summary>A stream silent for this long is treated as dead; StratoTrace pings every 15 s.</summary>
    private static readonly TimeSpan SilenceTimeout = TimeSpan.FromSeconds(45);

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    private readonly IHttpClientFactory _httpClientFactory;
    private readonly IClock _clock;
    private readonly ISondeTrackStore _sondeTrackStore;
    private readonly ISettingsStore _settingsStore;
    private readonly object _gate = new();
    private readonly SemaphoreSlim _lifecycleGate = new(1, 1);
    private readonly List<SondeFeedDiagnostic> _diagnostics = [];
    private SondeFeedSnapshot _snapshot;
    private CancellationTokenSource? _loopCts;
    private Task? _loopTask;
    private long _diagnosticSequence;
    private bool _disposed;

    public StratoTraceSondeFeedManager(
        IHttpClientFactory httpClientFactory,
        IClock clock,
        ISondeTrackStore sondeTrackStore,
        ISettingsStore settingsStore)
    {
        _httpClientFactory = httpClientFactory;
        _clock = clock;
        _sondeTrackStore = sondeTrackStore;
        _settingsStore = settingsStore;
        var settings = settingsStore.GetSettings().SondeFeed ?? new SondeFeedSettings();
        _snapshot = new SondeFeedSnapshot(FeedId, SourceState.Offline, settings.BaseUrl, 0, 0, null, null, null);

        if (settings.AutoConnect && !string.IsNullOrWhiteSpace(settings.BaseUrl))
        {
            _ = ConnectAsync(new SondeFeedConnectRequest(settings.BaseUrl)).ContinueWith(
                task => AddDiagnostic("Warning", "SONDE_FEED_AUTOCONNECT_FAILED", $"Could not reconnect to the saved StratoTrace feed: {task.Exception?.GetBaseException().Message}"),
                TaskContinuationOptions.OnlyOnFaulted);
        }
    }

    public event EventHandler<SondeFeedSnapshot>? StateChanged;

    public event EventHandler<SondeFeedDiagnostic>? DiagnosticReceived;

    public SondeFeedSnapshot GetStatus()
    {
        lock (_gate)
        {
            return _snapshot;
        }
    }

    public IReadOnlyList<SondeFeedDiagnostic> GetDiagnostics(int limit)
    {
        var boundedLimit = Math.Clamp(limit, 1, MaximumDiagnostics);

        lock (_gate)
        {
            return _diagnostics.OrderByDescending(item => item.OccurredAtUtc).ThenByDescending(item => item.Id, StringComparer.Ordinal).Take(boundedLimit).ToArray();
        }
    }

    public async Task<SondeFeedSnapshot> ConnectAsync(SondeFeedConnectRequest request, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var baseUri = ValidateBaseUri(request.BaseUrl);
        var baseUrl = baseUri.ToString().TrimEnd('/');

        await _lifecycleGate.WaitAsync(cancellationToken);
        try
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            StopLoop();
            SetSnapshot(GetStatus() with { State = SourceState.Starting, BaseUrl = baseUrl, LastError = null });

            var settings = _settingsStore.GetSettings();
            _settingsStore.UpdateSettings(settings with { SondeFeed = new SondeFeedSettings(baseUrl, AutoConnect: true) });

            var cts = new CancellationTokenSource();
            _loopCts = cts;
            _loopTask = Task.Run(() => RunFeedLoopAsync(baseUri, cts.Token));
            AddDiagnostic("Info", "SONDE_FEED_CONNECTING", $"Connecting to the StratoTrace feed at {baseUrl}.");
            return GetStatus();
        }
        finally
        {
            _lifecycleGate.Release();
        }
    }

    public async Task<SondeFeedSnapshot> DisconnectAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        await _lifecycleGate.WaitAsync(cancellationToken);
        try
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            StopLoop();
            var settings = _settingsStore.GetSettings();
            _settingsStore.UpdateSettings(settings with
            {
                SondeFeed = (settings.SondeFeed ?? new SondeFeedSettings()) with { AutoConnect = false }
            });
            SetSnapshot(GetStatus() with { State = SourceState.Offline, LastError = null });
            AddDiagnostic("Info", "SONDE_FEED_DISCONNECTED", "Disconnected from the StratoTrace feed.");
            return GetStatus();
        }
        finally
        {
            _lifecycleGate.Release();
        }
    }

    private async Task RunFeedLoopAsync(Uri baseUri, CancellationToken cancellationToken)
    {
        var retryDelay = TimeSpan.FromSeconds(1);
        string? lastFailure = null;

        while (!cancellationToken.IsCancellationRequested)
        {
            var session = Stopwatch.StartNew();
            try
            {
                var count = await ReadSnapshotAsync(new Uri(baseUri, SnapshotPath.TrimStart('/')), cancellationToken);
                SetSnapshot(GetStatus() with { State = SourceState.Online, ConnectedAtUtc = _clock.UtcNow, LastError = null });
                AddDiagnostic("Info", "SONDE_FEED_CONNECTED", $"Connected to StratoTrace; {count} sonde(s) in its snapshot.");
                lastFailure = null;
                await ReadEventStreamAsync(new Uri(baseUri, EventsPath.TrimStart('/')), cancellationToken);
                cancellationToken.ThrowIfCancellationRequested();
                throw new IOException("The StratoTrace event stream ended.");
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception exception)
            {
                if (session.Elapsed >= TimeSpan.FromSeconds(30))
                {
                    retryDelay = TimeSpan.FromSeconds(1);
                }

                var message = Describe(exception);
                SetSnapshot(GetStatus() with { State = SourceState.Degraded, LastError = message });

                // StratoTrace being closed is normal; say so once rather than at every retry.
                if (message != lastFailure)
                {
                    AddDiagnostic("Warning", "SONDE_FEED_RECONNECTING", $"StratoTrace feed: {message} Retrying.");
                    lastFailure = message;
                }

                try
                {
                    await Task.Delay(retryDelay, cancellationToken);
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    break;
                }

                retryDelay = TimeSpan.FromSeconds(Math.Min(retryDelay.TotalSeconds * 2, 30));
            }
        }
    }

    private static string Describe(Exception exception) => exception switch
    {
        HttpRequestException { StatusCode: HttpStatusCode.NotFound } =>
            "The address answered but is not a StratoTrace feed (404). Check the port.",
        HttpRequestException { StatusCode: { } status } => $"StratoTrace answered {(int)status} {status}.",
        HttpRequestException when HasSocketError(exception) =>
            "Could not connect. Is StratoTrace running with \"Share decoded sondes with AeroHub\" on?",
        HttpRequestException http => http.Message,
        IOException when HasSocketError(exception) =>
            "StratoTrace dropped the connection: it was closed, or sharing with AeroHub was turned off.",
        TaskCanceledException or TimeoutException => "StratoTrace stopped responding.",
        JsonException => "StratoTrace sent a snapshot that is not valid JSON.",
        _ => exception.Message,
    };

    /// <summary>The connection was refused somewhere down the chain (HttpClient wraps the connect callback's error).</summary>
    private static bool HasSocketError(Exception exception)
    {
        for (Exception? current = exception; current is not null; current = current.InnerException)
        {
            if (current is System.Net.Sockets.SocketException)
            {
                return true;
            }
        }

        return false;
    }

    private async Task<int> ReadSnapshotAsync(Uri uri, CancellationToken cancellationToken)
    {
        using var response = await _httpClientFactory.CreateClient(SnapshotClientName)
            .GetAsync(uri, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
        response.EnsureSuccessStatusCode();

        await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
        var bytes = await ReadBoundedAsync(stream, MaximumSnapshotBytes, cancellationToken);
        using var document = JsonDocument.Parse(bytes);
        if (document.RootElement.ValueKind != JsonValueKind.Array)
        {
            throw new JsonException("The StratoTrace snapshot is not a JSON array.");
        }

        var index = 0;
        foreach (var element in document.RootElement.EnumerateArray())
        {
            cancellationToken.ThrowIfCancellationRequested();
            index++;
            Process(element, $"{uri}#[{index}]", fromSnapshot: true);
        }

        return index;
    }

    private async Task ReadEventStreamAsync(Uri uri, CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, uri);
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("text/event-stream"));
        using var response = await _httpClientFactory.CreateClient(EventsClientName)
            .SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
        response.EnsureSuccessStatusCode();

        await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
        using var reader = new StreamReader(stream, Encoding.UTF8);
        var data = new StringBuilder();
        var eventName = "message";
        var oversized = false;

        while (true)
        {
            using var silence = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            silence.CancelAfter(SilenceTimeout);
            string? line;
            try
            {
                line = await ReadBoundedLineAsync(reader, silence.Token);
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                throw new TimeoutException("No data or keep-alive from StratoTrace.");
            }

            if (line is null)
            {
                return;
            }

            if (line.Length == 0)
            {
                if (!oversized && data.Length > 0 && eventName is "sonde" or "message")
                {
                    ProcessEventData(data.ToString(), uri);
                }

                data.Clear();
                eventName = "message";
                oversized = false;
                continue;
            }

            if (line.StartsWith(':') || oversized)
            {
                continue;
            }

            if (line.StartsWith("event:", StringComparison.Ordinal))
            {
                eventName = line[6..].Trim();
            }
            else if (line.StartsWith("data:", StringComparison.Ordinal))
            {
                var content = line.Length > 5 && line[5] == ' ' ? line[6..] : line[5..];
                if (data.Length + content.Length > MaximumEventCharacters || line == OversizedLine)
                {
                    data.Clear();
                    oversized = true;
                    AddDiagnostic("Warning", "SONDE_FEED_EVENT_OVERSIZED", "An oversized StratoTrace event was discarded.", uri.AbsoluteUri);
                    continue;
                }

                if (data.Length > 0)
                {
                    data.Append('\n');
                }

                data.Append(content);
            }
        }
    }

    /// <summary>Stands in for a line longer than the event limit, so it is discarded whole.</summary>
    private const string OversizedLine = "data:\u0000oversized";

    private static async Task<string?> ReadBoundedLineAsync(StreamReader reader, CancellationToken cancellationToken)
    {
        var line = new StringBuilder();
        var buffer = new char[1];
        var oversized = false;

        while (true)
        {
            var read = await reader.ReadAsync(buffer.AsMemory(), cancellationToken);
            if (read == 0)
            {
                return line.Length == 0 && !oversized ? null : oversized ? OversizedLine : line.ToString();
            }

            var character = buffer[0];
            if (character == '\n')
            {
                return oversized ? OversizedLine : line.ToString();
            }

            if (character == '\r' || oversized)
            {
                continue;
            }

            if (line.Length >= MaximumEventCharacters)
            {
                line.Clear();
                oversized = true;
                continue;
            }

            line.Append(character);
        }
    }

    private void ProcessEventData(string data, Uri uri)
    {
        try
        {
            using var document = JsonDocument.Parse(data);
            Process(document.RootElement, $"{uri}#event", fromSnapshot: false);
        }
        catch (JsonException exception)
        {
            Reject("SONDE_FEED_INVALID_JSON", $"An invalid StratoTrace event was discarded: {exception.Message}", uri.AbsoluteUri);
        }
    }

    private void Process(JsonElement element, string rawReference, bool fromSnapshot)
    {
        RadioSondeImportRecord? record;
        try
        {
            record = element.Deserialize<RadioSondeImportRecord>(Json);
        }
        catch (JsonException exception)
        {
            Reject("SONDE_FEED_SCHEMA_MISMATCH", $"A StratoTrace record did not match the radiosonde format: {exception.Message}", rawReference);
            return;
        }

        if (string.IsNullOrWhiteSpace(record?.Serial))
        {
            Reject("SONDE_FEED_SCHEMA_MISMATCH", "A StratoTrace record had no serial number and was discarded.", rawReference);
            return;
        }

        var serial = record.Serial.Trim();
        if (!ImportRules.IsValidCoordinate(record.Lat, record.Lon) || record.Lat is null || record.Lon is null)
        {
            Reject("SONDE_FEED_INVALID_POSITION", $"Radiosonde {serial} had invalid coordinates and was discarded.", rawReference);
            return;
        }

        var receivedAtUtc = _clock.UtcNow;
        if (ImportRules.IsTooFarInFuture(record.OriginalTimestampUtc, receivedAtUtc))
        {
            Reject("SONDE_FEED_TIMESTAMP_IN_FUTURE", $"Radiosonde {serial} frame is timed {record.OriginalTimestampUtc:O}, too far ahead of this computer's clock. Check the clock on both computers.", rawReference);
            return;
        }

        if (record.CrcValid == false)
        {
            Reject("SONDE_FEED_CRC_INVALID", $"Radiosonde {serial} frame failed CRC and was discarded.", rawReference);
            return;
        }

        var track = new SondeTelemetrySnapshot(
            serial,
            record.OriginalTimestampUtc?.ToUniversalTime() ?? receivedAtUtc,
            record.Lat,
            record.Lon,
            record.AltitudeMeters,
            FeedId,
            ParserConfidence.Observed,
            string.IsNullOrWhiteSpace(record.SondeType) ? null : record.SondeType.Trim(),
            record.AscentRateMetersPerSecond,
            record.TemperatureCelsius,
            record.HumidityPercent,
            record.PressureHpa,
            "StratoTrace live radiosonde telemetry",
            $"radiosonde-{serial}",
            false,
            new IngestionProvenance(
                IngestionPath.ExternalProcess,
                FeedId,
                "StratoTrace sonde feed",
                record.SourceApp ?? "StratoTrace",
                record.SourceFormat ?? "application/x-ndjson; domain=radiosonde",
                nameof(StratoTraceSondeFeedManager),
                record.SourceVersion ?? "unknown",
                record.OriginalTimestampUtc,
                receivedAtUtc,
                rawReference),
            FrameSequence: record.FrameSequence,
            CrcValid: true,
            BurstKill: record.BurstKill ?? false,
            BatteryVoltage: record.BatteryVoltage,
            FrequencyMHz: record.FrequencyMHz,
            Rssi: record.Rssi);

        // Not newer than the track already held: the snapshot repeats frames received before a
        // reconnect, and a sonde can send the same frame twice. Neither is an error.
        if (!_sondeTrackStore.Upsert(track))
        {
            if (!fromSnapshot)
            {
                SetSnapshot(GetStatus() with { LastFrameAtUtc = receivedAtUtc });
            }

            return;
        }

        var snapshot = GetStatus();
        SetSnapshot(snapshot with { AcceptedFrames = snapshot.AcceptedFrames + 1, LastFrameAtUtc = receivedAtUtc, LastError = null });
    }

    private static Uri ValidateBaseUri(string? baseUrl)
    {
        if (!Uri.TryCreate(baseUrl?.Trim(), UriKind.Absolute, out var uri)
            || uri.Scheme is not ("http" or "https")
            || !string.IsNullOrEmpty(uri.UserInfo)
            || uri.Query.Length > 0
            || uri.Fragment.Length > 0
            || uri.AbsolutePath != "/")
        {
            throw new InvalidOperationException("The StratoTrace feed address must be like http://localhost:5158: HTTP or HTTPS, with no path, credentials, query or fragment.");
        }

        if (IPAddress.TryParse(uri.Host, out var address) && !DroneAwareLanHttpHandlerFactory.IsPermittedAddress(address, allowLoopback: true))
        {
            throw new InvalidOperationException("The StratoTrace feed must be on this computer or a private LAN address.");
        }

        return new Uri(uri.GetLeftPart(UriPartial.Authority) + "/", UriKind.Absolute);
    }

    private static async Task<byte[]> ReadBoundedAsync(Stream stream, int maximumBytes, CancellationToken cancellationToken)
    {
        using var buffer = new MemoryStream();
        var chunk = new byte[81920];
        while (true)
        {
            var read = await stream.ReadAsync(chunk.AsMemory(), cancellationToken);
            if (read == 0)
            {
                return buffer.ToArray();
            }

            if (buffer.Length + read > maximumBytes)
            {
                throw new InvalidDataException($"The StratoTrace snapshot exceeded {maximumBytes} bytes.");
            }

            buffer.Write(chunk, 0, read);
        }
    }

    private void Reject(string code, string message, string rawReference)
    {
        var snapshot = GetStatus();
        SetSnapshot(snapshot with { RejectedFrames = snapshot.RejectedFrames + 1 });
        AddDiagnostic("Warning", code, message, rawReference);
    }

    private void SetSnapshot(SondeFeedSnapshot snapshot)
    {
        lock (_gate)
        {
            _snapshot = snapshot;
        }

        StateChanged?.Invoke(this, snapshot);
    }

    private void AddDiagnostic(string severity, string code, string message, string? rawReference = null)
    {
        var diagnostic = new SondeFeedDiagnostic(
            $"sonde-feed-{Interlocked.Increment(ref _diagnosticSequence)}",
            _clock.UtcNow,
            severity,
            code,
            message,
            rawReference);

        lock (_gate)
        {
            _diagnostics.Add(diagnostic);
            if (_diagnostics.Count > MaximumDiagnostics)
            {
                _diagnostics.RemoveRange(0, _diagnostics.Count - MaximumDiagnostics);
            }
        }

        DiagnosticReceived?.Invoke(this, diagnostic);
    }

    private void StopLoop()
    {
        var cts = _loopCts;
        var task = _loopTask;
        _loopCts = null;
        _loopTask = null;
        if (cts is null)
        {
            return;
        }

        cts.Cancel();
        try
        {
            task?.GetAwaiter().GetResult();
        }
        catch (OperationCanceledException)
        {
        }
        finally
        {
            cts.Dispose();
        }
    }

    public void Dispose()
    {
        _lifecycleGate.Wait();
        try
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            StopLoop();
        }
        finally
        {
            _lifecycleGate.Release();
        }
    }
}
