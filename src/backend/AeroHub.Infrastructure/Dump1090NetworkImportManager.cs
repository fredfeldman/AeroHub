using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using AeroHub.Contracts;
using AeroHub.Core;
using AeroHub.Infrastructure.Alerts;
using AeroHub.Infrastructure.Imports;

namespace AeroHub.Infrastructure;

public sealed class Dump1090NetworkImportManager : IDump1090NetworkImportManager, IDisposable
{
    private static readonly TimeSpan MaximumReceiverClockSkew = TimeSpan.FromSeconds(30);
    private const string ImportId = "dump1090-network";
    private const int MaximumDiagnostics = 200;
    private const string AdapterName = "Dump1090NetworkImportManager";
    private const string AdapterVersion = "0.1.0";
    private static readonly JsonSerializerOptions JsonOptions = CreateJsonOptions();

    private readonly IHttpClientFactory _httpClientFactory;
    private readonly IClock _clock;
    private readonly IAircraftTrackStore _aircraftTrackStore;
    private readonly IAircraftRegistryLookup _aircraftRegistryLookup;
    private readonly IAircraftAlertMonitor? _alertMonitor;
    private readonly ISettingsStore? _settingsStore;

    private readonly object _gate = new();

    // Serializes connect/disconnect so two concurrent calls cannot start two poll loops.
    // The poll loop never takes this lock, so StopLoop can safely wait for it while held.
    private readonly object _lifecycleGate = new();
    private readonly List<ImportDiagnostic> _diagnostics = [];
    private Dump1090ConnectionSnapshot _snapshot;
    private CancellationTokenSource? _loopCts;
    private Task? _loopTask;
    private int _diagnosticSequence;

    // Poll-loop only: when each quarantine reason was last summarised, so a feed that keeps
    // sending the same bad entries every second doesn't flood the diagnostics list and hub.
    private readonly Dictionary<string, DateTimeOffset> _lastQuarantineSummaryAtUtc = new(StringComparer.Ordinal);

    public static readonly TimeSpan QuarantineSummaryInterval = TimeSpan.FromMinutes(1);
    private const int MaximumHexesInSummary = 10;

    public Dump1090NetworkImportManager(
        IHttpClientFactory httpClientFactory,
        IClock clock,
        IAircraftTrackStore aircraftTrackStore,
        IAircraftRegistryLookup aircraftRegistryLookup,
        ISettingsStore? settingsStore = null,
        IAircraftAlertMonitor? alertMonitor = null)
    {
        _httpClientFactory = httpClientFactory;
        _clock = clock;
        _aircraftTrackStore = aircraftTrackStore;
        _aircraftRegistryLookup = aircraftRegistryLookup;
        _settingsStore = settingsStore;
        _alertMonitor = alertMonitor;

        var dump1090Settings = _settingsStore?.GetSettings().Dump1090;

        _snapshot = new Dump1090ConnectionSnapshot(
            ImportId,
            SourceState.Offline,
            dump1090Settings?.Host,
            dump1090Settings?.Port ?? 8080,
            dump1090Settings?.JsonPath ?? "/data/aircraft.json",
            dump1090Settings?.PollIntervalSeconds ?? 5,
            0,
            0,
            null,
            null);

        if (_settingsStore is not null && dump1090Settings is { AutoConnect: true } && !string.IsNullOrWhiteSpace(dump1090Settings.Host))
        {
            try
            {
                _ = ConnectAsync(new Dump1090ConnectionRequest(
                    dump1090Settings.Host,
                    dump1090Settings.Port,
                    dump1090Settings.JsonPath,
                    dump1090Settings.PollIntervalSeconds));
            }
            catch (InvalidOperationException exception)
            {
                // Invalid saved settings must never stop the backend from starting.
                UpdateSnapshot(snapshot => snapshot with { State = SourceState.Failed, LastError = exception.Message });
                AddDiagnostic("Warning", "DUMP1090_AUTOCONNECT_FAILED", $"Saved dump1090 settings could not be used: {exception.Message}");
            }
        }
    }

    /// <summary>
    /// Builds the poll URL from operator input. The host must be a plain DNS name or IP
    /// address and the path must be an absolute path, so input such as
    /// <c>host@evil.example</c> or a path of <c>@evil.example/x</c> cannot redirect the request.
    /// </summary>
    public static bool TryBuildPollUri(string? host, int port, string? jsonPath, out Uri uri, out string error)
    {
        uri = null!;
        host = host?.Trim();
        jsonPath = string.IsNullOrWhiteSpace(jsonPath) ? "/data/aircraft.json" : jsonPath.Trim();

        if (string.IsNullOrWhiteSpace(host))
        {
            error = "A dump1090 host is required.";
            return false;
        }

        var bareHost = host.StartsWith('[') && host.EndsWith(']') ? host[1..^1] : host;

        if (Uri.CheckHostName(bareHost) == UriHostNameType.Unknown)
        {
            error = "Host must be a DNS name or IP address.";
            return false;
        }

        if (port is < 1 or > 65535)
        {
            error = "Port must be between 1 and 65535.";
            return false;
        }

        if (!jsonPath.StartsWith('/') || jsonPath.StartsWith("//", StringComparison.Ordinal) || jsonPath.Contains('\\'))
        {
            error = "JSON path must be an absolute path starting with '/'.";
            return false;
        }

        try
        {
            // A single-slash absolute path resolves against the base URI without touching
            // its authority, so the request always goes to the validated host and port.
            var baseUri = new UriBuilder(Uri.UriSchemeHttp, bareHost, port).Uri;
            uri = new Uri(baseUri, jsonPath);
            error = string.Empty;
            return true;
        }
        catch (UriFormatException exception)
        {
            error = $"Invalid dump1090 address: {exception.Message}";
            return false;
        }
    }

    public event EventHandler<ImportDiagnostic>? DiagnosticReceived;

    public event EventHandler<Dump1090ConnectionSnapshot>? ConnectionStateChanged;

    public Dump1090ConnectionSnapshot GetStatus()
    {
        lock (_gate)
        {
            return _snapshot;
        }
    }

    public IReadOnlyList<ImportDiagnostic> GetDiagnostics(int limit)
    {
        var boundedLimit = Math.Clamp(limit, 1, MaximumDiagnostics);

        lock (_gate)
        {
            return _diagnostics
                .OrderByDescending(diagnostic => diagnostic.OccurredAtUtc)
                .Take(boundedLimit)
                .ToArray();
        }
    }

    public Task<Dump1090ConnectionSnapshot> ConnectAsync(Dump1090ConnectionRequest request, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        if (!TryBuildPollUri(request.Host, request.Port, request.JsonPath, out var pollUri, out var error))
        {
            throw new InvalidOperationException(error);
        }

        var host = request.Host.Trim();
        var pollIntervalSeconds = Math.Clamp(request.PollIntervalSeconds, 1, 3600);
        var jsonPath = pollUri.PathAndQuery;

        lock (_lifecycleGate)
        {
            StopLoop();

            UpdateSnapshot(snapshot => snapshot with
            {
                State = SourceState.Starting,
                Host = host,
                Port = request.Port,
                JsonPath = jsonPath,
                PollIntervalSeconds = pollIntervalSeconds,
                LastError = null
            });

            PersistSettings(new Dump1090Settings(host, request.Port, jsonPath, pollIntervalSeconds, AutoConnect: true));

            var loopCts = new CancellationTokenSource();
            _loopCts = loopCts;
            _loopTask = Task.Run(() => RunPollLoopAsync(pollUri, pollIntervalSeconds, loopCts.Token));
        }

        return Task.FromResult(GetStatus());
    }

    public Task<Dump1090ConnectionSnapshot> DisconnectAsync(CancellationToken cancellationToken = default)
    {
        lock (_lifecycleGate)
        {
            StopLoop();
            UpdateSnapshot(snapshot => snapshot with { State = SourceState.Offline });

            // An explicit disconnect means "don't reconnect on the next start".
            var saved = _settingsStore?.GetSettings().Dump1090;

            if (saved is { AutoConnect: true })
            {
                PersistSettings(saved with { AutoConnect = false });
            }
        }

        AddDiagnostic("Info", "DUMP1090_DISCONNECTED", "Disconnected from dump1090.");
        return Task.FromResult(GetStatus());
    }

    private void PersistSettings(Dump1090Settings dump1090Settings)
    {
        if (_settingsStore is null)
        {
            return;
        }

        _settingsStore.UpdateSettings(current => current with { Dump1090 = dump1090Settings });
    }

    private async Task RunPollLoopAsync(Uri uri, int pollIntervalSeconds, CancellationToken cancellationToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(pollIntervalSeconds));

        try
        {
            await PollOnceAsync(uri, cancellationToken);

            while (await timer.WaitForNextTickAsync(cancellationToken))
            {
                await PollOnceAsync(uri, cancellationToken);
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // Expected when disconnecting.
        }
        catch (Exception exception)
        {
            // Safety net: never let the loop die silently while the status still says Online.
            UpdateSnapshot(snapshot => snapshot with { State = SourceState.Failed, LastError = exception.Message });
            AddDiagnostic("Error", "DUMP1090_POLL_LOOP_FAILED", $"dump1090 polling stopped unexpectedly: {exception.Message}");
        }
    }

    private async Task PollOnceAsync(Uri uri, CancellationToken cancellationToken)
    {
        try
        {
            var client = _httpClientFactory.CreateClient("dump1090");
            var response = await client.GetFromJsonAsync<Dump1090AircraftJsonResponse>(uri, JsonOptions, cancellationToken);

            var (accepted, rejected) = ApplyAircraftResponse(response, uri);
            var polledAtUtc = _clock.UtcNow;

            UpdateSnapshot(snapshot => snapshot with
            {
                State = SourceState.Online,
                AcceptedRecords = snapshot.AcceptedRecords + accepted,
                RejectedRecords = snapshot.RejectedRecords + rejected,
                LastPolledAtUtc = polledAtUtc,
                LastError = null
            });
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception)
        {
            // Any per-poll failure (network, bad JSON, a store or subscriber throwing) degrades
            // the connection and is retried on the next tick instead of killing the loop.
            UpdateSnapshot(snapshot => snapshot with
            {
                State = SourceState.Degraded,
                LastError = exception.Message
            });
            AddDiagnostic("Warning", "DUMP1090_POLL_FAILED", $"Failed to poll dump1090 at {uri}: {exception.Message}");
        }
    }

    private (int Accepted, int Rejected) ApplyAircraftResponse(Dump1090AircraftJsonResponse? response, Uri uri)
    {
        var accepted = 0;
        var rejected = 0;

        if (response?.Aircraft is null)
        {
            return (accepted, rejected);
        }

        var quarantined = new Dictionary<string, QuarantineGroup>(StringComparer.Ordinal);

        void Quarantine(string code, string label, string hex, string rawReference)
        {
            rejected++;

            if (!quarantined.TryGetValue(code, out var group))
            {
                quarantined[code] = group = new QuarantineGroup(label, rawReference);
            }

            group.Hexes.Add(hex);
        }

        var receivedAtUtc = _clock.UtcNow;

        // Ages are counted back from dump1090's own "now", the moment it wrote the file. Counted
        // from when AeroHub fetched it instead, an unchanged position gets a slightly different
        // time on every poll and is saved again as a new track point. dump1090's clock is only
        // trusted when it roughly agrees with ours.
        var observedAtUtc = ReportedAge.FromUnixSeconds(response.Now) is { } fileWrittenAtUtc
            && (fileWrittenAtUtc - receivedAtUtc).Duration() <= MaximumReceiverClockSkew
                ? fileWrittenAtUtc
                : receivedAtUtc;

        foreach (var entry in response.Aircraft)
        {
            var rawReference = $"{uri}#{entry.Hex ?? "unknown"}";

            if (entry.Hex is not { Length: 6 } hex)
            {
                Quarantine("IMPORT_SCHEMA_MISMATCH", "missing a six-character hex address", entry.Hex ?? "(none)", rawReference);
                continue;
            }

            hex = hex.ToUpperInvariant();
            _aircraftRegistryLookup.TryLookup(hex, out var registryEntry);
            var hasPosition = ImportRules.IsValidCoordinate(entry.Lat, entry.Lon);

            var squawk = AircraftAlertRules.NormalizeSquawk(entry.Squawk);
            var emergency = AircraftAlertRules.NormalizeEmergency(entry.Emergency);

            // A squawk matters even when the position is missing, stale or unchanged, so the
            // alert monitor hears every aircraft, not only those that make a new track point,
            // and a known track takes the new squawk without waiting for a newer position.
            // Only then: a new track point already carries the squawk to every subscriber.
            void ReportStatusWithoutNewPosition()
            {
                var heardAtUtc = observedAtUtc - ReportedAge.FromSeconds(entry.Seen ?? entry.SeenPos);
                _aircraftTrackStore.UpdateStatus(hex, squawk, emergency, heardAtUtc);
                _alertMonitor?.Observe(new AircraftStatusReport(
                    hex,
                    heardAtUtc,
                    squawk,
                    emergency,
                    string.IsNullOrWhiteSpace(entry.Flight) ? null : entry.Flight.Trim(),
                    string.IsNullOrWhiteSpace(entry.Registration) ? registryEntry.Registration : entry.Registration.Trim(),
                    hasPosition && entry.SeenPos is not > 900 ? entry.Lat : null,
                    hasPosition && entry.SeenPos is not > 900 ? entry.Lon : null,
                    ParseAltBaro(entry.AltBaroRaw)));
            }

            if (entry.SeenPos is > 900)
            {
                ReportStatusWithoutNewPosition();
                Quarantine("IMPORT_ADSB_STALE", "a stale position", hex, rawReference);
                continue;
            }

            if (!hasPosition)
            {
                ReportStatusWithoutNewPosition();
                Quarantine("IMPORT_ADSB_INVALID_POSITION", "invalid coordinates", hex, rawReference);
                continue;
            }

            var updatedAtUtc = observedAtUtc - ReportedAge.FromSeconds(entry.SeenPos);
            var track = new AircraftTrackSnapshot(
                hex,
                updatedAtUtc,
                entry.Lat,
                entry.Lon,
                ParseAltBaro(entry.AltBaroRaw),
                ImportId,
                ParserConfidence.Observed,
                string.IsNullOrWhiteSpace(entry.Flight) ? null : entry.Flight.Trim(),
                entry.Gs,
                entry.Track,
                "Imported ADS-B/dump1090 (network)",
                $"adsb-{hex}",
                false,
                new IngestionProvenance(
                    IngestionPath.ImportedDecodedData,
                    ImportId,
                    "dump1090 network connection",
                    "dump1090",
                    "application/json; domain=dump1090-aircraft",
                    AdapterName,
                    AdapterVersion,
                    ReportedAge.FromUnixSeconds(response.Now),
                    receivedAtUtc,
                    rawReference),
                EmitterCategory: string.IsNullOrWhiteSpace(entry.Category) ? null : entry.Category,
                AircraftType: string.IsNullOrWhiteSpace(entry.AircraftType) ? registryEntry.IcaoTypeCode : entry.AircraftType,
                Registration: string.IsNullOrWhiteSpace(entry.Registration) ? registryEntry.Registration : entry.Registration.Trim(),
                OperatorName: registryEntry.Operator,
                IsMilitary: registryEntry.IsMilitary,
                Squawk: squawk,
                Emergency: emergency);

            // dump1090 re-sends every aircraft on every poll, so a position that is not newer
            // than the stored track is simply "no new data", not a fault worth reporting.
            if (_aircraftTrackStore.Upsert(track))
            {
                accepted++;
            }
            else
            {
                ReportStatusWithoutNewPosition();
            }
        }

        foreach (var (code, group) in quarantined)
        {
            if (_lastQuarantineSummaryAtUtc.TryGetValue(code, out var lastAtUtc) && receivedAtUtc - lastAtUtc < QuarantineSummaryInterval)
            {
                continue;
            }

            _lastQuarantineSummaryAtUtc[code] = receivedAtUtc;
            var listed = string.Join(", ", group.Hexes.Take(MaximumHexesInSummary));
            var more = group.Hexes.Count > MaximumHexesInSummary ? $" and {group.Hexes.Count - MaximumHexesInSummary} more" : string.Empty;
            AddDiagnostic(
                "Warning",
                code,
                $"{group.Hexes.Count} dump1090 aircraft with {group.Label} were quarantined: {listed}{more}.",
                group.FirstRawReference);
        }

        return (accepted, rejected);
    }

    private sealed class QuarantineGroup(string label, string firstRawReference)
    {
        public string Label { get; } = label;

        public string FirstRawReference { get; } = firstRawReference;

        public List<string> Hexes { get; } = [];
    }

    private static double? ParseAltBaro(JsonElement? raw)
    {
        return raw is { ValueKind: JsonValueKind.Number } element && element.TryGetDouble(out var value) ? value : null;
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
            // Expected when stopping the poll loop.
        }
        finally
        {
            cts.Dispose();
        }
    }

    private void UpdateSnapshot(Func<Dump1090ConnectionSnapshot, Dump1090ConnectionSnapshot> update)
    {
        Dump1090ConnectionSnapshot snapshot;

        lock (_gate)
        {
            snapshot = update(_snapshot);
            _snapshot = snapshot;
        }

        ConnectionStateChanged?.Invoke(this, snapshot);
    }

    private void AddDiagnostic(string severity, string code, string message, string? rawReference = null)
    {
        var diagnostic = new ImportDiagnostic(
            $"dump1090-diagnostic-{Interlocked.Increment(ref _diagnosticSequence)}",
            _clock.UtcNow,
            ImportId,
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

    private static JsonSerializerOptions CreateJsonOptions()
    {
        var options = new JsonSerializerOptions(JsonSerializerDefaults.Web);
        options.Converters.Add(new JsonStringEnumConverter());
        return options;
    }

    public void Dispose()
    {
        lock (_lifecycleGate)
        {
            StopLoop();
        }
    }
}
