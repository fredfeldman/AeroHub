using System.Text.Json;
using System.Text.Json.Serialization;
using AeroHub.Contracts;
using AeroHub.Core;
using AeroHub.Decoders.Acars;
using AeroHub.Infrastructure.ExternalDecoders;
using AeroHub.Infrastructure.Imports;

namespace AeroHub.Infrastructure;

/// <summary>
/// Runs NDJSON imports, from the bundled samples or from a file the operator uploads. Every import shares one pipeline (read lines,
/// enforce the size limit, deserialize, count, record diagnostics, publish state); what a
/// record turns into is up to the domain's <see cref="IImportRecordMapper{TRecord}"/>.
/// </summary>
public sealed class FileNdjsonImportManager(
    IMessageBus messageBus,
    IClock clock,
    IAcarsMessageParser acarsMessageParser,
    IAircraftTrackStore aircraftTrackStore,
    IAircraftRegistryLookup aircraftRegistryLookup,
    IRecordStore? recordStore = null,
    ISondeTrackStore? sondeTrackStore = null,
    IRemoteIdObservationStore? remoteIdObservationStore = null,
    IMessageSequence? messageSequence = null) : IImportManager
{
    public const string AcarsImportId = "local-acars-ndjson";
    public const string AdsbImportId = "local-adsb-readsb-json";
    public const string RemoteIdImportId = "local-remote-id-json";
    public const string DumpHfdlImportId = "sample-dumphfdl-json";
    public const string DumpVdl2ImportId = "sample-dumpvdl2-json";
    public const string AcarsdecImportId = "sample-acarsdec-json";
    public const string SatcomImportId = "sample-satcom-json";
    public const string RadioSondeImportId = "local-radiosonde-json";

    private const int MaximumDiagnostics = 200;
    private const int MaximumDiagnosticsListedPerRun = 50;
    private const int ProgressEveryLines = 5000;

    private static readonly IReadOnlyDictionary<string, ImportSourceDefinition> Sources = new[]
    {
        new ImportSourceDefinition(AcarsImportId, "Local ACARS NDJSON sample", "acars", "local-acars.ndjson", "application/x-ndjson; domain=acars"),
        new ImportSourceDefinition(AdsbImportId, "Local ADS-B readsb sample", "adsb", "local-readsb-aircraft.ndjson", "application/x-ndjson; domain=adsb-readsb"),
        new ImportSourceDefinition(RemoteIdImportId, "Local Remote ID commercial drone sample", "remote-id", "commercial-drone-sample.ndjson", "application/x-ndjson; domain=remote-id"),
        new ImportSourceDefinition(DumpHfdlImportId, "Sample dumphfdl decoded output", "hfdl", "sample-dumphfdl.ndjson", "application/x-ndjson; domain=dumphfdl"),
        new ImportSourceDefinition(DumpVdl2ImportId, "Sample dumpvdl2 decoded output", "vdl2", "sample-dumpvdl2.ndjson", "application/x-ndjson; domain=dumpvdl2"),
        new ImportSourceDefinition(AcarsdecImportId, "Sample acarsdec VHF ACARS output", "acars", "sample-acarsdec.ndjson", "application/x-ndjson; domain=acarsdec"),
        new ImportSourceDefinition(SatcomImportId, "Sample SATCOM Aero decoded output", "satcom", "sample-satcom.ndjson", "application/x-ndjson; domain=satcom-aero"),
        new ImportSourceDefinition(RadioSondeImportId, "Local radiosonde telemetry sample", "radiosonde", "local-radiosonde-telemetry.ndjson", "application/x-ndjson; domain=radiosonde"),
    }.ToDictionary(source => source.Id, StringComparer.OrdinalIgnoreCase);

    private static readonly JsonSerializerOptions JsonOptions = CreateJsonOptions();
    private readonly IMessageSequence _messageSequence = messageSequence ?? new MessageSequence(recordStore);
    private readonly HashSet<string> _runningImports = new(StringComparer.OrdinalIgnoreCase);
    private readonly object _gate = new();
    private readonly List<ImportDiagnostic> _diagnostics = [];
    private readonly Dictionary<string, ImportStateSnapshot> _imports = Sources.Values.ToDictionary(
        source => source.Id,
        source => source.CreateInitialState(),
        StringComparer.OrdinalIgnoreCase);

    private static JsonSerializerOptions CreateJsonOptions()
    {
        var options = new JsonSerializerOptions(JsonSerializerDefaults.Web);
        options.Converters.Add(new JsonStringEnumConverter());
        return options;
    }

    public event EventHandler<ImportDiagnostic>? DiagnosticReceived;

    public event EventHandler<ImportStateSnapshot>? ImportStateChanged;

    public IReadOnlyList<ImportStateSnapshot> GetImports()
    {
        lock (_gate)
        {
            return _imports.Values.OrderBy(import => import.Id).ToArray();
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

    public Task<ImportReplayResult> StartImportAsync(string importId, CancellationToken cancellationToken = default)
    {
        var source = GetSource(importId);

        return RunGuardedAsync(source, async () =>
        {
            var fixturePath = FindFixturePath(source.Domain, source.FileName);
            using var reader = new StreamReader(fixturePath);
            return await RunImportAsync(source, reader, source.RelativePath, cancellationToken);
        });
    }

    public Task<ImportReplayResult> ImportFileAsync(string importId, Stream content, string fileName, CancellationToken cancellationToken = default)
    {
        var source = GetSource(importId);
        var origin = $"upload:{DescribeUploadName(fileName)}";

        return RunGuardedAsync(source, async () =>
        {
            using var reader = new StreamReader(content, leaveOpen: true);
            return await RunImportAsync(source, reader, origin, cancellationToken);
        });
    }

    /// <summary>
    /// Keeps only a short, printable file name for provenance: the browser sends whatever the
    /// operator's file was called, and it ends up in diagnostics and stored records.
    /// </summary>
    public static string DescribeUploadName(string? fileName)
    {
        var name = Path.GetFileName(fileName ?? string.Empty);
        name = new string(name.Where(character => !char.IsControl(character)).ToArray()).Trim();

        if (name.Length == 0)
        {
            return "file";
        }

        return name.Length <= 120 ? name : name[..120];
    }

    private static ImportSourceDefinition GetSource(string importId)
    {
        return Sources.TryGetValue(importId, out var source)
            ? source
            : throw new InvalidOperationException($"Unknown import source '{importId}'.");
    }

    private async Task<ImportReplayResult> RunGuardedAsync(ImportSourceDefinition source, Func<Task<ImportReplayResult>> run)
    {
        var importId = source.Id;

        lock (_gate)
        {
            if (!_runningImports.Add(importId))
            {
                throw new InvalidOperationException($"Import '{importId}' is already running.");
            }
        }

        try
        {
            return await run();
        }
        catch (OperationCanceledException)
        {
            SetTerminalState(importId, SourceState.Offline, "Import was cancelled before it finished.");
            throw;
        }
        catch (Exception exception)
        {
            // Never leave an import stuck in Starting: a missing fixture, a store failure or a
            // throwing subscriber all end the run as Failed with a diagnostic.
            SetTerminalState(importId, SourceState.Failed, exception.Message);
            AddDiagnostic(importId, "Error", "IMPORT_FAILED", $"Import failed: {exception.Message}", null);
            throw;
        }
        finally
        {
            lock (_gate)
            {
                _runningImports.Remove(importId);
            }
        }
    }

    private Task<ImportReplayResult> RunImportAsync(ImportSourceDefinition source, TextReader reader, string origin, CancellationToken cancellationToken)
    {
        // A new mapper per run, so per-run state such as duplicate detection starts empty.
        return source.Id switch
        {
            AcarsImportId => RunNdjsonImportAsync(source, reader, origin, new AcarsImportMapper(messageBus, clock, acarsMessageParser, _messageSequence), cancellationToken),
            AdsbImportId => RunNdjsonImportAsync(source, reader, origin, new AdsbImportMapper(clock, aircraftTrackStore, aircraftRegistryLookup), cancellationToken),
            RemoteIdImportId => RunNdjsonImportAsync(source, reader, origin, new RemoteIdImportMapper(clock, aircraftTrackStore, remoteIdObservationStore), cancellationToken),
            RadioSondeImportId => RunNdjsonImportAsync(
                source,
                reader,
                origin,
                new RadioSondeImportMapper(clock, sondeTrackStore ?? throw new InvalidOperationException("Radiosonde import requires a sonde track store.")),
                cancellationToken),
            DumpHfdlImportId => RunNdjsonImportAsync(source, reader, origin, CreateExternalDecoderMapper("dumphfdl"), cancellationToken),
            DumpVdl2ImportId => RunNdjsonImportAsync(source, reader, origin, CreateExternalDecoderMapper("dumpvdl2"), cancellationToken),
            AcarsdecImportId => RunNdjsonImportAsync(source, reader, origin, new AcarsdecImportMapper(CreateExternalDecoderMapper("acarsdec")), cancellationToken, ImportRules.MaximumDecoderRecordBytes),
            SatcomImportId => RunNdjsonImportAsync(source, reader, origin, CreateExternalDecoderMapper("satcom-import"), cancellationToken),
            _ => throw new InvalidOperationException($"Unknown import source '{source.Id}'.")
        };
    }

    private ExternalDecoderImportMapper CreateExternalDecoderMapper(string sourceApp)
    {
        return new ExternalDecoderImportMapper(messageBus, clock, acarsMessageParser, aircraftTrackStore, _messageSequence, sourceApp);
    }

    private async Task<ImportReplayResult> RunNdjsonImportAsync<TRecord>(
        ImportSourceDefinition source,
        TextReader reader,
        string origin,
        IImportRecordMapper<TRecord> mapper,
        CancellationToken cancellationToken,
        int maximumRecordBytes = ImportRules.MaximumRecordBytes)
    {
        SetState(source.Id, SourceState.Starting, 0, 0, null);

        var importedAtUtc = clock.UtcNow;
        var accepted = 0;
        var rejected = 0;
        var noteworthy = 0; // rejections and records kept with a warning
        var lineNumber = 0;

        // An over-long line is cut at one character past the limit as it is read (and then
        // rejected), so an upload with no newlines is never held as one huge string.
        var lines = new BoundedLineReader(reader, maximumRecordBytes);

        while (await lines.ReadLineAsync(cancellationToken) is { } line)
        {
            lineNumber++;

            if (string.IsNullOrWhiteSpace(line))
            {
                continue;
            }

            var context = new ImportRecordContext(source, origin, lineNumber);
            var outcome = line.Length > maximumRecordBytes
                ? ImportOutcome.Reject("IMPORT_RECORD_OVERSIZED", $"{mapper.RecordLabel} exceeded the maximum size and was quarantined.")
                : await DeserializeAndMapAsync(line, mapper, context, cancellationToken);

            // One diagnostic per accepted line would mean a database write and a hub event for
            // every record of a large upload, and push the real warnings out of the list. Only
            // rejections are listed (the first few per run), then one summary for the run.
            if (outcome.Accepted)
            {
                accepted++;
            }
            else
            {
                rejected++;
            }

            // Rejections, and records kept with a warning, are worth reading; plain accepts aren't.
            if (outcome.Code != ImportOutcome.AcceptedCode)
            {
                if (noteworthy < MaximumDiagnosticsListedPerRun)
                {
                    AddDiagnostic(source.Id, outcome.Severity, outcome.Code, outcome.Message, context.RawReference);
                }

                noteworthy++;
            }

            if (lineNumber % ProgressEveryLines == 0)
            {
                SetState(source.Id, SourceState.Starting, accepted, rejected, null);
            }
        }

        if (noteworthy > MaximumDiagnosticsListedPerRun)
        {
            AddDiagnostic(source.Id, "Warning", "IMPORT_DIAGNOSTICS_NOT_LISTED", $"{noteworthy - MaximumDiagnosticsListedPerRun} more record(s) were quarantined or kept with a warning; only the first {MaximumDiagnosticsListedPerRun} are listed.", origin);
        }

        AddDiagnostic(
            source.Id,
            rejected == 0 ? "Info" : "Warning",
            ImportOutcome.RunCompletedCode,
            $"Imported {accepted} of {accepted + rejected} record(s) from {origin}; {rejected} quarantined.",
            origin);

        SetState(source.Id, SourceState.Online, accepted, rejected, rejected == 0 ? null : $"{rejected} record(s) quarantined");
        return new ImportReplayResult(source.Id, source.SourceFormat, accepted, rejected, importedAtUtc);
    }

    private static async ValueTask<ImportOutcome> DeserializeAndMapAsync<TRecord>(
        string line,
        IImportRecordMapper<TRecord> mapper,
        ImportRecordContext context,
        CancellationToken cancellationToken)
    {
        TRecord? record;

        try
        {
            record = JsonSerializer.Deserialize<TRecord>(line, JsonOptions);
        }
        catch (JsonException exception)
        {
            return ImportOutcome.Reject("IMPORT_JSON_INVALID", $"{mapper.RecordLabel} is not valid JSON: {exception.Message}");
        }

        return await mapper.MapAsync(record, context, cancellationToken);
    }

    private static string FindFixturePath(string domain, string fileName)
    {
        var directory = AppContext.BaseDirectory;

        while (directory is not null)
        {
            var candidate = Path.Combine(directory, "fixtures", "imports", domain, fileName);

            if (File.Exists(candidate))
            {
                return candidate;
            }

            directory = Directory.GetParent(directory)?.FullName;
        }

        throw new FileNotFoundException($"Could not find fixtures/imports/{domain}/{fileName}.");
    }

    private void SetTerminalState(string importId, SourceState state, string lastError)
    {
        ImportStateSnapshot snapshot;

        lock (_gate)
        {
            snapshot = _imports[importId] with { State = state, LastError = lastError };
            _imports[importId] = snapshot;
        }

        ImportStateChanged?.Invoke(this, snapshot);
    }

    private void SetState(string importId, SourceState state, long accepted, long rejected, string? lastError)
    {
        ImportStateSnapshot snapshot;

        lock (_gate)
        {
            snapshot = _imports[importId] with
            {
                State = state,
                AcceptedRecords = accepted,
                RejectedRecords = rejected,
                LastError = lastError
            };
            _imports[importId] = snapshot;
        }

        ImportStateChanged?.Invoke(this, snapshot);
    }

    private void AddDiagnostic(string importId, string severity, string code, string message, string? rawReference)
    {
        var diagnostic = new ImportDiagnostic(
            // Diagnostics are persisted, so their IDs must stay unique across restarts.
            $"import-diagnostic-{Guid.NewGuid():N}",
            clock.UtcNow,
            importId,
            severity,
            code,
            message,
            rawReference);

        lock (_gate)
        {
            _diagnostics.Add(diagnostic);
            recordStore?.SaveImportDiagnostic(diagnostic);

            if (_diagnostics.Count > MaximumDiagnostics)
            {
                _diagnostics.RemoveRange(0, _diagnostics.Count - MaximumDiagnostics);
            }
        }

        DiagnosticReceived?.Invoke(this, diagnostic);
    }
}
