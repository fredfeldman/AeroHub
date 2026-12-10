using System.Globalization;
using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using AeroHub.Contracts;
using AeroHub.Core;

namespace AeroHub.Infrastructure;

public sealed class DroneAwareRemoteIdFeedManager : IRemoteIdFeedManager, IDisposable
{
    private const string ImportId = "droneaware-remote-id";
    private const int MaximumDiagnostics = 200;
    private const int MaximumCorrelatedIdentities = 10000;
    private const int MaximumSseEventCharacters = 64 * 1024;
    private const int MaximumSnapshotBytes = 8 * 1024 * 1024;
    private static readonly TimeSpan StaleAfter = TimeSpan.FromSeconds(120);
    private static readonly TimeSpan FutureClockTolerance = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan CorrelationLifetime = TimeSpan.FromMinutes(15);

    // A node that vanishes without closing the connection (power or Wi-Fi lost) leaves the
    // stream open and silent; past this long without a line, even a ping, it reconnects.
    public static readonly TimeSpan DefaultEventIdleTimeout = TimeSpan.FromSeconds(60);

    // Unix times above this are in milliseconds: as seconds it would be the year 5138.
    private const double MillisecondTimestampThreshold = 100_000_000_000;

    private readonly IHttpClientFactory _httpClientFactory;
    private readonly IClock _clock;
    private readonly IRemoteIdObservationStore _observationStore;
    private readonly IAircraftTrackStore _aircraftTrackStore;
    private readonly ISettingsStore _settingsStore;
    private readonly object _gate = new();
    private readonly SemaphoreSlim _lifecycleGate = new(1, 1);
    private readonly TimeSpan _eventIdleTimeout;
    private readonly List<RemoteIdFeedDiagnostic> _diagnostics = [];
    private readonly Dictionary<string, CorrelatedIdentity> _identitiesByMac = new(StringComparer.OrdinalIgnoreCase);
    private RemoteIdFeedSnapshot _snapshot;
    private CancellationTokenSource? _loopCts;
    private Task? _loopTask;
    private long _diagnosticSequence;
    private bool _disposed;

    public DroneAwareRemoteIdFeedManager(
        IHttpClientFactory httpClientFactory,
        IClock clock,
        IRemoteIdObservationStore observationStore,
        IAircraftTrackStore aircraftTrackStore,
        ISettingsStore settingsStore,
        TimeSpan? eventIdleTimeout = null)
    {
        _eventIdleTimeout = eventIdleTimeout ?? DefaultEventIdleTimeout;
        _httpClientFactory = httpClientFactory;
        _clock = clock;
        _observationStore = observationStore;
        _aircraftTrackStore = aircraftTrackStore;
        _settingsStore = settingsStore;
        var settings = settingsStore.GetSettings().RemoteIdFeed ?? new RemoteIdFeedSettings();
        _snapshot = new RemoteIdFeedSnapshot(
            ImportId,
            SourceState.Offline,
            settings.BaseUrl,
            settings.SnapshotPath,
            settings.EventsPath,
            0,
            0,
            null,
            null,
            null);

        if (settings.AutoConnect && !string.IsNullOrWhiteSpace(settings.BaseUrl))
        {
            _ = AutoConnectAsync(settings);
        }
    }

    /// <summary>
    /// Reconnects to the saved feed at startup. Nobody awaits it, so a saved address that is
    /// no longer accepted is reported on the feed's status rather than lost.
    /// </summary>
    private async Task AutoConnectAsync(RemoteIdFeedSettings settings)
    {
        try
        {
            await ConnectAsync(new RemoteIdFeedConnectRequest(settings.BaseUrl!, settings.SnapshotPath, settings.EventsPath));
        }
        catch (Exception exception) when (exception is not ObjectDisposedException)
        {
            SetSnapshot(GetStatus() with { State = SourceState.Failed, LastError = exception.Message });
            AddDiagnostic("Error", "REMOTE_ID_FEED_AUTOCONNECT_FAILED", $"Could not reconnect to the saved DroneAware feed: {exception.Message}");
        }
    }

    public event EventHandler<RemoteIdFeedSnapshot>? StateChanged;

    public event EventHandler<RemoteIdFeedDiagnostic>? DiagnosticReceived;

    public RemoteIdFeedSnapshot GetStatus()
    {
        lock (_gate)
        {
            return _snapshot;
        }
    }

    public IReadOnlyList<RemoteIdFeedDiagnostic> GetDiagnostics(int limit)
    {
        var boundedLimit = Math.Clamp(limit, 1, MaximumDiagnostics);

        lock (_gate)
        {
            return _diagnostics.OrderByDescending(item => item.OccurredAtUtc).Take(boundedLimit).ToArray();
        }
    }

    public async Task<RemoteIdFeedSnapshot> ConnectAsync(RemoteIdFeedConnectRequest request, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var baseUri = ValidateBaseUri(request.BaseUrl);
        var snapshotPath = ValidatePath(request.SnapshotPath, "/api/detections");
        var eventsPath = ValidatePath(request.EventsPath, "/events");

        await _lifecycleGate.WaitAsync(cancellationToken);
        try
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            StopLoop();
            lock (_gate)
            {
                _identitiesByMac.Clear();
            }

            SetSnapshot(GetStatus() with
            {
                State = SourceState.Starting,
                BaseUrl = baseUri.ToString().TrimEnd('/'),
                SnapshotPath = snapshotPath,
                EventsPath = eventsPath,
                LastError = null
            });

            _settingsStore.UpdateSettings(current => current with
            {
                RemoteIdFeed = new RemoteIdFeedSettings(baseUri.ToString().TrimEnd('/'), snapshotPath, eventsPath, AutoConnect: true)
            });

            var cts = new CancellationTokenSource();
            _loopCts = cts;
            _loopTask = Task.Run(() => RunFeedLoopAsync(baseUri, snapshotPath, eventsPath, cts.Token));
            return GetStatus();
        }
        finally
        {
            _lifecycleGate.Release();
        }
    }

    public async Task<RemoteIdFeedSnapshot> DisconnectAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        await _lifecycleGate.WaitAsync(cancellationToken);
        try
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            StopLoop();
            lock (_gate)
            {
                _identitiesByMac.Clear();
            }

            _settingsStore.UpdateSettings(current => current with
            {
                RemoteIdFeed = (current.RemoteIdFeed ?? new RemoteIdFeedSettings()) with { AutoConnect = false }
            });
            SetSnapshot(GetStatus() with { State = SourceState.Offline, LastError = null });
            AddDiagnostic("Info", "REMOTE_ID_FEED_DISCONNECTED", "Disconnected from the DroneAware Remote ID feed.");
            return GetStatus();
        }
        finally
        {
            _lifecycleGate.Release();
        }
    }

    private async Task RunFeedLoopAsync(Uri baseUri, string snapshotPath, string eventsPath, CancellationToken cancellationToken)
    {
        var retryDelay = TimeSpan.FromSeconds(1);

        while (!cancellationToken.IsCancellationRequested)
        {
            var sessionDuration = Stopwatch.StartNew();
            try
            {
                await ReadSnapshotAsync(CombinePath(baseUri, snapshotPath), cancellationToken);
                SetSnapshot(GetStatus() with { State = SourceState.Online, ConnectedAtUtc = _clock.UtcNow, LastError = null });
                await ReadEventStreamAsync(CombinePath(baseUri, eventsPath), cancellationToken);
                cancellationToken.ThrowIfCancellationRequested();
                if (sessionDuration.Elapsed >= TimeSpan.FromSeconds(30))
                {
                    retryDelay = TimeSpan.FromSeconds(1);
                }

                throw new IOException("DroneAware SSE stream ended; reconnecting.");
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception exception)
            {
                SetSnapshot(GetStatus() with { State = SourceState.Degraded, LastError = exception.Message });
                AddDiagnostic("Warning", "REMOTE_ID_FEED_RECONNECTING", $"Remote ID feed connection failed: {exception.Message}");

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

    private async Task ReadSnapshotAsync(Uri uri, CancellationToken cancellationToken)
    {
        using var response = await _httpClientFactory.CreateClient("droneaware-remote-id-snapshot")
            .GetAsync(uri, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
        response.EnsureSuccessStatusCode();

        await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
        var snapshotBytes = await ReadBoundedAsync(stream, MaximumSnapshotBytes, cancellationToken);
        using var document = JsonDocument.Parse(snapshotBytes);
        var root = document.RootElement;

        if (!TryGetProperty(root, "macs", out var macs) || macs.ValueKind != JsonValueKind.Array)
        {
            throw new JsonException("DroneAware snapshot is missing its macs array.");
        }

        var entryNumber = 0;
        var staleEntries = 0;
        foreach (var entry in macs.EnumerateArray())
        {
            cancellationToken.ThrowIfCancellationRequested();
            entryNumber++;
            if (!TryGetProperty(entry, "latest", out var latest) || latest.ValueKind != JsonValueKind.Object)
            {
                continue;
            }

            var sourceMac = ReadString(entry, "mac") ?? ReadString(latest, "mac");
            if (ProcessEvent(latest, sourceMac, $"{uri}#macs[{entryNumber}]", fromSnapshot: true) == EventOutcome.Stale)
            {
                staleEntries++;
            }
        }

        // The snapshot lists every drone the node has heard, however long ago, and it is read
        // again on every reconnect: old entries are skipped, with one note, not one rejection each.
        if (staleEntries > 0)
        {
            AddDiagnostic("Info", "REMOTE_ID_SNAPSHOT_STALE_SKIPPED", $"Skipped {staleEntries} DroneAware snapshot entr{(staleEntries == 1 ? "y" : "ies")} older than {StaleAfter.TotalSeconds:0} s.", uri.AbsoluteUri);
        }
    }

    private async Task ReadEventStreamAsync(Uri uri, CancellationToken cancellationToken)
    {
        // Restarted on every line read, so only a silent stream trips it.
        using var idle = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        idle.CancelAfter(_eventIdleTimeout);
        try
        {
            await ReadEventStreamAsync(uri, idle, cancellationToken);
        }
        catch (OperationCanceledException) when (idle.IsCancellationRequested && !cancellationToken.IsCancellationRequested)
        {
            throw new TimeoutException($"DroneAware SSE stream sent nothing for {_eventIdleTimeout.TotalSeconds:0} s; reconnecting.");
        }
    }

    private async Task ReadEventStreamAsync(Uri uri, CancellationTokenSource idle, CancellationToken stopping)
    {
        var cancellationToken = idle.Token;
        using var request = new HttpRequestMessage(HttpMethod.Get, uri);
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("text/event-stream"));
        using var response = await _httpClientFactory.CreateClient("droneaware-remote-id-events")
            .SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
        response.EnsureSuccessStatusCode();
        idle.CancelAfter(_eventIdleTimeout);

        await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
        using var reader = new StreamReader(stream, Encoding.UTF8, detectEncodingFromByteOrderMarks: true, leaveOpen: false);
        var data = new StringBuilder();
        var discardingOversizedEvent = false;
        var eventName = "message";

        while (true)
        {
            stopping.ThrowIfCancellationRequested();
            var boundedLine = await ReadBoundedLineAsync(reader, MaximumSseEventCharacters, cancellationToken);
            idle.CancelAfter(_eventIdleTimeout);

            if (boundedLine.IsOversized)
            {
                data.Clear();
                discardingOversizedEvent = true;
                AddDiagnostic("Warning", "REMOTE_ID_EVENT_OVERSIZED", "Oversized DroneAware SSE line was discarded.", uri.AbsoluteUri);
                if (boundedLine.EndOfStream)
                {
                    break;
                }

                continue;
            }

            if (boundedLine.Line is null)
            {
                break;
            }

            var line = boundedLine.Line;

            if (line.Length == 0)
            {
                if (!discardingOversizedEvent && !eventName.Equals("ping", StringComparison.OrdinalIgnoreCase))
                {
                    ProcessSseData(data, uri);
                }

                data.Clear();
                discardingOversizedEvent = false;
                eventName = "message";
                continue;
            }

            if (discardingOversizedEvent)
            {
                continue;
            }

            if (line.StartsWith(':'))
            {
                continue;
            }

            if (line.StartsWith("event:", StringComparison.Ordinal))
            {
                eventName = line[6..].Trim();
                continue;
            }

            if (line.StartsWith("data:", StringComparison.Ordinal))
            {
                if (data.Length + line.Length > MaximumSseEventCharacters)
                {
                    data.Clear();
                    discardingOversizedEvent = true;
                    AddDiagnostic("Warning", "REMOTE_ID_EVENT_OVERSIZED", "Oversized DroneAware SSE event was discarded.", uri.AbsoluteUri);
                    continue;
                }

                if (data.Length > 0)
                {
                    data.Append('\n');
                }

                var content = line.Length > 5 && line[5] == ' ' ? line[6..] : line[5..];
                data.Append(content);
            }
        }

        if (!discardingOversizedEvent && !eventName.Equals("ping", StringComparison.OrdinalIgnoreCase))
        {
            ProcessSseData(data, uri);
        }
    }

    private static async Task<BoundedLine> ReadBoundedLineAsync(StreamReader reader, int maximumCharacters, CancellationToken cancellationToken)
    {
        var line = new StringBuilder(Math.Min(maximumCharacters, 256));
        var character = new char[1];
        var oversized = false;

        while (true)
        {
            var read = await reader.ReadAsync(character.AsMemory(), cancellationToken);
            if (read == 0)
            {
                return new BoundedLine(line.Length == 0 ? null : line.ToString(), oversized, EndOfStream: true);
            }

            var current = character[0];
            if (current == '\n')
            {
                return new BoundedLine(oversized ? null : line.ToString(), oversized, EndOfStream: false);
            }

            if (current == '\r' || oversized)
            {
                continue;
            }

            if (line.Length >= maximumCharacters)
            {
                line.Clear();
                oversized = true;
                continue;
            }

            line.Append(current);
        }
    }

    private void ProcessSseData(StringBuilder data, Uri uri)
    {
        if (data.Length == 0)
        {
            return;
        }

        try
        {
            using var document = JsonDocument.Parse(data.ToString());
            var root = document.RootElement;
            ProcessEvent(root, ReadString(root, "mac") ?? ReadString(root, "source_mac"), $"{uri}#event", fromSnapshot: false);
        }
        catch (JsonException exception)
        {
            AddDiagnostic("Warning", "REMOTE_ID_EVENT_INVALID_JSON", $"Invalid DroneAware SSE event was discarded: {exception.Message}", uri.AbsoluteUri);
        }
    }

    private EventOutcome ProcessEvent(JsonElement root, string? sourceMac, string rawReference, bool fromSnapshot)
    {
        var messageType = ReadString(root, "type", "message_type");
        if (string.IsNullOrWhiteSpace(messageType))
        {
            Reject("REMOTE_ID_MESSAGE_TYPE_MISSING", "DroneAware event is missing its Remote ID message type.", rawReference);
            return EventOutcome.Rejected;
        }

        var uasId = ReadString(root, "id", "uas_id");
        uasId = string.IsNullOrWhiteSpace(uasId) ? null : uasId.Trim();
        var idType = ReadString(root, "id_type");
        var receivedAtUtc = _clock.UtcNow;
        // A timestamp that can't be read is ignored rather than taken as stale: the format of
        // an optional field shouldn't drop every report.
        var broadcastAtUtc = ReadTimestamp(root, "t", "timestamp", "observed_at");
        var correlationKey = string.IsNullOrWhiteSpace(sourceMac) ? null : $"{GetFeedScope()}:{sourceMac.Trim()}";

        var latitude = ReadDouble(root, "lat", "latitude");
        var longitude = ReadDouble(root, "lon", "longitude");
        var hasLatitude = HasNonNullProperty(root, "lat", "latitude");
        var hasLongitude = HasNonNullProperty(root, "lon", "longitude");
        var hasPosition = hasLatitude || hasLongitude;
        var age = broadcastAtUtc is { } timestamp ? receivedAtUtc - timestamp : (TimeSpan?)null;
        var rawPayload = root.GetRawText();

        if (hasPosition && (latitude is not >= -90 or > 90 || longitude is not >= -180 or > 180))
        {
            Reject("REMOTE_ID_INVALID_POSITION", "DroneAware location has invalid or incomplete coordinates.", rawReference);
            return EventOutcome.Rejected;
        }

        if (age > StaleAfter && fromSnapshot)
        {
            return EventOutcome.Stale;
        }

        if (age > StaleAfter || age < -FutureClockTolerance)
        {
            Reject("REMOTE_ID_STALE_MESSAGE", "DroneAware message is stale or its timestamp is too far in the future.", rawReference);
            return EventOutcome.Rejected;
        }

        var speed = ReadDouble(root, "speed", "ground_speed");
        var heading = ReadDouble(root, "hdg", "heading");
        var verticalSpeed = ReadDouble(root, "vertical_speed");
        var altitudeGeodetic = ReadDouble(root, "alt", "altitude_geo");
        var altitudeBarometric = ReadDouble(root, "altitude_baro");
        var heightAgl = ReadDouble(root, "height_agl");
        if (speed is < 0 or > 500
            || heading is < 0 or >= 360
            || verticalSpeed is < -300 or > 300
            || altitudeGeodetic is < -1200 or > 100000
            || altitudeBarometric is < -1200 or > 100000
            || heightAgl is < -1000 or > 10000
            || ReadDouble(root, "rssi") is < -150 or > 20
            || ReadDouble(root, "horizontal_accuracy") is < 0 or > 100000
            || ReadDouble(root, "vertical_accuracy") is < 0 or > 100000)
        {
            Reject("REMOTE_ID_INVALID_MEASUREMENT", "DroneAware event contains a measurement outside accepted bounds.", rawReference);
            return EventOutcome.Rejected;
        }

        if (!string.IsNullOrWhiteSpace(uasId) && messageType.Equals("Basic ID", StringComparison.OrdinalIgnoreCase) && correlationKey is not null)
        {
            lock (_gate)
            {
                foreach (var expiredKey in _identitiesByMac
                    .Where(item => item.Value.ExpiresAtUtc <= receivedAtUtc)
                    .Select(item => item.Key)
                    .ToArray())
                {
                    _identitiesByMac.Remove(expiredKey);
                }

                if (_identitiesByMac.Count >= MaximumCorrelatedIdentities && !_identitiesByMac.ContainsKey(correlationKey))
                {
                    var oldest = _identitiesByMac.MinBy(item => item.Value.ExpiresAtUtc).Key;
                    _identitiesByMac.Remove(oldest);
                }

                _identitiesByMac[correlationKey] = new CorrelatedIdentity(uasId.Trim(), idType, ReadString(root, "ua_type"), receivedAtUtc + CorrelationLifetime);
            }
        }

        var trackUasId = uasId;
        CorrelatedIdentity? correlatedIdentity = null;
        if (string.IsNullOrWhiteSpace(trackUasId) && correlationKey is not null)
        {
            lock (_gate)
            {
                if (_identitiesByMac.TryGetValue(correlationKey, out correlatedIdentity))
                {
                    if (correlatedIdentity.ExpiresAtUtc > receivedAtUtc)
                    {
                        trackUasId = correlatedIdentity.UasId;
                    }
                    else
                    {
                        _identitiesByMac.Remove(correlationKey);
                        correlatedIdentity = null;
                    }
                }
            }
        }

        var messageFingerprint = CreateObservationId(GetFeedScope(), sourceMac, messageType, broadcastAtUtc, root);
        var operationType = ReadString(root, "operation_type");
        var provenance = new IngestionProvenance(
            IngestionPath.ExternalProcess,
            ImportId,
            "DroneAware local Remote ID feed",
            "DroneAware Node",
            "application/json; domain=droneaware-remote-id",
            nameof(DroneAwareRemoteIdFeedManager),
            "0.1.0",
            broadcastAtUtc,
            receivedAtUtc,
            rawReference);
        var observation = new RemoteIdObservation(
            messageFingerprint,
            uasId,
            idType,
            ReadString(root, "ua_type"),
            ReadString(root, "operator_id"),
            ReadInt(root, "operator_id_type"),
            operationType,
            ReadString(root, "operation_type_source"),
            messageType,
            broadcastAtUtc,
            receivedAtUtc,
            latitude,
            longitude,
            altitudeBarometric,
            altitudeGeodetic,
            heightAgl,
            heightAgl.HasValue ? "HeightAboveGround" : altitudeGeodetic.HasValue ? "GeodeticWGS84" : null,
            speed,
            heading,
            verticalSpeed,
            ReadDouble(root, "horizontal_accuracy"),
            ReadDouble(root, "vertical_accuracy"),
            ReadDouble(root, "speed_accuracy"),
            ReadDouble(root, "direction_accuracy"),
            ReadDouble(root, "operator_lat"),
            ReadDouble(root, "operator_lon"),
            ReadInt(root, "area_count"),
            ReadDouble(root, "area_radius_m"),
            ReadDouble(root, "area_ceiling"),
            ReadDouble(root, "area_floor"),
            ReadString(root, "self_id"),
            ReadString(root, "authentication_status"),
            ReadBool(root, "authentication_verified"),
            ReadString(root, "radio"),
            ReadDouble(root, "rssi"),
            ReadInt(root, "channel"),
            GetFeedScope(),
            sourceMac,
            ReadString(root, "validation_status"),
            [],
            rawPayload,
            rawReference,
            provenance);

        if (!_observationStore.Add(observation))
        {
            return EventOutcome.Duplicate;
        }

        if (hasPosition && trackUasId is not null)
        {
            var trackUasIdType = idType ?? correlatedIdentity?.UasIdType;
            var serialNumber = trackUasIdType?.Contains("Serial Number", StringComparison.OrdinalIgnoreCase) == true ? trackUasId : null;
            var track = new AircraftTrackSnapshot(
                $"RID:{trackUasId}",
                broadcastAtUtc ?? receivedAtUtc,
                latitude,
                longitude,
                null,
                ImportId,
                ParserConfidence.Observed,
                null,
                speed * 1.943844,
                heading,
                "Remote ID drone",
                $"rid:{GetFeedScope()}:{trackUasId}",
                false,
                provenance,
                AircraftType: "Remote ID UAS",
                RemoteIdSerialNumber: serialNumber,
                RemoteIdOperatorId: ReadString(root, "operator_id"),
                RemoteIdOperationType: operationType,
                RemoteIdUasIdType: trackUasIdType,
                RemoteIdUaType: ReadString(root, "ua_type") ?? correlatedIdentity?.UaType,
                RemoteIdOperationTypeSource: ReadString(root, "operation_type_source"),
                RemoteIdMessageType: messageType,
                RemoteIdAltitudeGeodeticMeters: altitudeGeodetic,
                RemoteIdHeightAboveGroundMeters: heightAgl,
                RemoteIdAltitudeBarometricMeters: altitudeBarometric,
                RemoteIdAltitudeReference: observation.AltitudeReference,
                RemoteIdVerticalSpeedMetersPerSecond: verticalSpeed,
                RemoteIdHorizontalAccuracyMeters: ReadDouble(root, "horizontal_accuracy"),
                RemoteIdVerticalAccuracyMeters: ReadDouble(root, "vertical_accuracy"),
                RemoteIdSpeedAccuracyMetersPerSecond: ReadDouble(root, "speed_accuracy"),
                RemoteIdDirectionAccuracyDegrees: ReadDouble(root, "direction_accuracy"),
                RemoteIdBroadcastAtUtc: broadcastAtUtc,
                RemoteIdRadio: observation.Radio,
                RemoteIdSourceMac: sourceMac,
                RemoteIdChannel: observation.Channel,
                RemoteIdRssi: observation.Rssi,
                RemoteIdReceiverId: GetFeedScope());
            if (!_aircraftTrackStore.Upsert(track))
            {
                AddDiagnostic("Warning", "REMOTE_ID_TRACK_UPDATE_REJECTED", "Remote ID observation was retained, but its position did not replace the current track because it was not newer.", rawReference);
            }
        }

        var snapshot = GetStatus();
        SetSnapshot(snapshot with
        {
            AcceptedObservations = snapshot.AcceptedObservations + 1,
            LastEventAtUtc = receivedAtUtc,
            LastError = null
        });
        return EventOutcome.Accepted;
    }

    private static Uri ValidateBaseUri(string baseUrl)
    {
        if (!Uri.TryCreate(baseUrl, UriKind.Absolute, out var uri)
            || uri.Scheme is not ("http" or "https")
            || !string.IsNullOrEmpty(uri.UserInfo)
            || uri.Query.Length > 0
            || uri.Fragment.Length > 0)
        {
            throw new InvalidOperationException("Remote ID feed URL must be an absolute HTTP or HTTPS URL without credentials, query, or fragment.");
        }

        if (IPAddress.TryParse(uri.Host, out var address) && !DroneAwareLanHttpHandlerFactory.IsPermittedAddress(address))
        {
            throw new InvalidOperationException("Remote ID feed IP addresses must be private LAN addresses.");
        }

        return new Uri(uri.ToString().TrimEnd('/') + "/", UriKind.Absolute);
    }

    private static string ValidatePath(string? path, string fallback)
    {
        var result = string.IsNullOrWhiteSpace(path) ? fallback : path.Trim();
        if (!result.StartsWith('/')
            || result.StartsWith("//", StringComparison.Ordinal)
            || result.Contains('\\')
            || result.Contains('\r')
            || result.Contains('\n'))
        {
            throw new InvalidOperationException("Remote ID feed paths must be absolute local paths beginning with a single slash.");
        }

        return result;
    }

    private static Uri CombinePath(Uri baseUri, string path) => new(baseUri, path.TrimStart('/'));

    private static async Task<byte[]> ReadBoundedAsync(Stream stream, int maximumBytes, CancellationToken cancellationToken)
    {
        using var buffer = new MemoryStream();
        var chunk = new byte[81920];

        while (true)
        {
            var read = await stream.ReadAsync(chunk.AsMemory(), cancellationToken);
            if (read == 0)
            {
                break;
            }

            if (buffer.Length + read > maximumBytes)
            {
                throw new InvalidDataException($"DroneAware snapshot exceeded the {maximumBytes}-byte limit.");
            }

            buffer.Write(chunk, 0, read);
        }

        return buffer.ToArray();
    }

    private string GetFeedScope() => _snapshot.BaseUrl ?? ImportId;

    private static string CreateObservationId(string source, string? mac, string type, DateTimeOffset? timestamp, JsonElement root)
    {
        var canonicalEvent = root.ValueKind == JsonValueKind.Object
            ? string.Join('|', root.EnumerateObject()
                .Where(property => !property.Name.Equals("mac", StringComparison.OrdinalIgnoreCase)
                    && !property.Name.Equals("source_mac", StringComparison.OrdinalIgnoreCase))
                .OrderBy(property => property.Name, StringComparer.Ordinal)
                .Select(property => $"{property.Name}={property.Value.GetRawText()}"))
            : root.GetRawText();
        var identity = $"{source}|{mac}|{type}|{timestamp:O}|{canonicalEvent}";
        return $"{ImportId}:{Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(identity)))}";
    }

    /// <summary>
    /// Reads the first of <paramref name="names"/> that holds a usable time: Unix seconds or
    /// milliseconds (as a number or numeric string), or an ISO 8601 string. A time without an
    /// offset is taken as UTC.
    /// </summary>
    private static DateTimeOffset? ReadTimestamp(JsonElement element, params string[] names)
    {
        foreach (var name in names)
        {
            if (!TryGetProperty(element, name, out var value))
            {
                continue;
            }

            if (ReadDouble(element, name) is { } number)
            {
                var milliseconds = number >= MillisecondTimestampThreshold ? number : number * 1000;
                if (milliseconds >= 0 && milliseconds <= 253402300799999)
                {
                    return DateTimeOffset.FromUnixTimeMilliseconds((long)milliseconds);
                }

                continue;
            }

            if (value.ValueKind == JsonValueKind.String
                && DateTimeOffset.TryParse(value.GetString(), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var parsed))
            {
                return parsed;
            }
        }

        return null;
    }

    private static string? ReadString(JsonElement element, params string[] names)
    {
        foreach (var name in names)
        {
            if (!TryGetProperty(element, name, out var value) || value.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined)
            {
                continue;
            }

            return value.ValueKind == JsonValueKind.String ? value.GetString() : value.ToString();
        }

        return null;
    }

    private static double? ReadDouble(JsonElement element, params string[] names)
    {
        foreach (var name in names)
        {
            if (!TryGetProperty(element, name, out var value))
            {
                continue;
            }

            if (value.ValueKind == JsonValueKind.Number && value.TryGetDouble(out var numeric) && double.IsFinite(numeric))
            {
                return numeric;
            }

            if (value.ValueKind == JsonValueKind.String && double.TryParse(value.GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out numeric) && double.IsFinite(numeric))
            {
                return numeric;
            }
        }

        return null;
    }

    private static int? ReadInt(JsonElement element, params string[] names)
    {
        var number = ReadDouble(element, names);
        return number is >= int.MinValue and <= int.MaxValue && Math.Truncate(number.Value) == number.Value ? (int)number.Value : null;
    }

    private static bool? ReadBool(JsonElement element, params string[] names)
    {
        foreach (var name in names)
        {
            if (!TryGetProperty(element, name, out var value))
            {
                continue;
            }

            if (value.ValueKind is JsonValueKind.True or JsonValueKind.False)
            {
                return value.GetBoolean();
            }

            if (value.ValueKind == JsonValueKind.String && bool.TryParse(value.GetString(), out var parsed))
            {
                return parsed;
            }
        }

        return null;
    }

    private static bool TryGetProperty(JsonElement element, string name, out JsonElement value)
    {
        if (element.ValueKind == JsonValueKind.Object)
        {
            foreach (var property in element.EnumerateObject())
            {
                if (property.Name.Equals(name, StringComparison.OrdinalIgnoreCase))
                {
                    value = property.Value;
                    return true;
                }
            }
        }

        value = default;
        return false;
    }

    private static bool HasNonNullProperty(JsonElement element, params string[] names)
    {
        return names.Any(name => TryGetProperty(element, name, out var value) && value.ValueKind is not JsonValueKind.Null and not JsonValueKind.Undefined);
    }

    private void Reject(string code, string message, string rawReference)
    {
        var snapshot = GetStatus();
        SetSnapshot(snapshot with { RejectedObservations = snapshot.RejectedObservations + 1 });
        AddDiagnostic("Warning", code, message, rawReference);
    }

    private void SetSnapshot(RemoteIdFeedSnapshot snapshot)
    {
        lock (_gate)
        {
            _snapshot = snapshot;
        }

        StateChanged?.Invoke(this, snapshot);
    }

    private void AddDiagnostic(string severity, string code, string message, string? rawReference = null)
    {
        var diagnostic = new RemoteIdFeedDiagnostic(
            $"remote-id-feed-{Interlocked.Increment(ref _diagnosticSequence)}",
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

    private enum EventOutcome
    {
        Accepted,
        Rejected,
        Duplicate,
        Stale,
    }

    private sealed record CorrelatedIdentity(string UasId, string? UasIdType, string? UaType, DateTimeOffset ExpiresAtUtc);
    private readonly record struct BoundedLine(string? Line, bool IsOversized, bool EndOfStream);
}