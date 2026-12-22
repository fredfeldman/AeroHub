using System.ComponentModel;
using System.Diagnostics;
using AeroHub.Contracts;
using AeroHub.Core;
using AeroHub.Decoders.Acars;
using AeroHub.Infrastructure.ExternalDecoders;
using AeroHub.Infrastructure.Imports;

namespace AeroHub.Infrastructure;

/// <summary>
/// Supervises the external decoders. dumphfdl, dumpvdl2 and acarsdec are launched as real
/// processes with JSON output on stdout; every line goes through <see cref="DumpDecoderJsonAdapter"/>
/// (or <see cref="AcarsdecJsonAdapter"/> for acarsdec) and the same mapper the sample imports use. A decoder that exits on its own is restarted
/// with a growing delay until it reaches its restart limit. The scenario simulation is kept
/// for exercising the UI without a decoder installed.
/// </summary>
public sealed class ExternalDecoderProcessManager : IExternalDecoderProcessManager, IDisposable
{
    /// <summary>Added to every dumphfdl/dumpvdl2 launch so the decoder writes one JSON frame per line to stdout.</summary>
    public const string JsonOutputArgument = "--output decoded:json:file:path=-";

    /// <summary>
    /// Added to an acarsdec launch (4.x syntax) unless its arguments already write JSON to
    /// stdout, as acarsdec 3.x does with <c>-o 4</c>.
    /// </summary>
    public const string AcarsdecJsonOutputArgument = "--output json:file:path=-";

    private const int MaximumDiagnostics = 200;
    private const int MaximumArgumentLength = 2000;
    private const int MaximumOutputLineLength = ImportRules.MaximumDecoderRecordBytes;
    private const int DuplicateWindow = 500;
    private static readonly TimeSpan DuplicateMaxAge = TimeSpan.FromMinutes(2);
    private static readonly TimeSpan StableRunTime = TimeSpan.FromSeconds(60);
    private static readonly TimeSpan StatePublishInterval = TimeSpan.FromSeconds(1);
    private static readonly HashSet<string> LaunchableDecoders = new(StringComparer.OrdinalIgnoreCase) { "acarsdec", "dumphfdl", "dumpvdl2" };

    private readonly IClock _clock;
    private readonly IMessageBus? _messageBus;
    private readonly IAcarsMessageParser? _acarsMessageParser;
    private readonly IAircraftTrackStore? _aircraftTrackStore;
    private readonly IMessageSequence? _messageSequence;
    private readonly ISettingsStore? _settingsStore;
    private readonly object _gate = new();
    private readonly List<ExternalDecoderDiagnostic> _diagnostics = [];
    private readonly Dictionary<string, ExternalDecoderProcessSnapshot> _processes = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, RunningDecoder> _running = new(StringComparer.OrdinalIgnoreCase);
    private int _diagnosticSequence;

    public ExternalDecoderProcessManager(
        IClock clock,
        IMessageBus? messageBus = null,
        IAcarsMessageParser? acarsMessageParser = null,
        IAircraftTrackStore? aircraftTrackStore = null,
        IMessageSequence? messageSequence = null,
        ISettingsStore? settingsStore = null)
    {
        _clock = clock;
        _messageBus = messageBus;
        _acarsMessageParser = acarsMessageParser;
        _aircraftTrackStore = aircraftTrackStore;
        _messageSequence = messageSequence;
        _settingsStore = settingsStore;

        var saved = _settingsStore?.GetSettings().ExternalDecoders ?? [];

        foreach (var (id, name) in new[] { ("acarsdec", "acarsdec VHF ACARS decoder"), ("dumphfdl", "dumphfdl HFDL decoder"), ("dumpvdl2", "dumpvdl2 VDL2 decoder"), ("dump1090", "dump1090 ADS-B decoder") })
        {
            var settings = saved.FirstOrDefault(entry => string.Equals(entry.ProcessId, id, StringComparison.OrdinalIgnoreCase));
            var canLaunch = LaunchableDecoders.Contains(id);

            _processes[id] = new ExternalDecoderProcessSnapshot(
                id, name, SourceState.Offline, id, null, 0, 3, null, null, null,
                CanLaunch: canLaunch,
                ExecutablePath: canLaunch ? (string.IsNullOrWhiteSpace(settings?.ExecutablePath) ? id : settings.ExecutablePath) : null,
                Arguments: canLaunch ? settings?.Arguments ?? string.Empty : null);
        }

        foreach (var settings in saved.Where(entry => entry.AutoStart && LaunchableDecoders.Contains(entry.ProcessId)))
        {
            try
            {
                _ = StartAsync(settings.ProcessId, new ExternalDecoderStartRequest(settings.ExecutablePath, settings.Arguments));
            }
            catch (InvalidOperationException exception)
            {
                AddDiagnostic(settings.ProcessId, "Error", "EXTERNAL_DECODER_AUTOSTART_FAILED", $"Could not auto-start {settings.ProcessId}: {exception.Message}");
            }
        }
    }

    public event EventHandler<ExternalDecoderDiagnostic>? DiagnosticReceived;

    public event EventHandler<ExternalDecoderProcessSnapshot>? ProcessStateChanged;

    /// <summary>Delay before the first automatic restart; it doubles for each further one.</summary>
    public TimeSpan RestartDelay { get; init; } = TimeSpan.FromSeconds(2);

    /// <summary>
    /// Tests only: lets a .cmd/.bat stand-in run as a decoder. Windows runs batch files through
    /// cmd.exe, which would interpret the free-form arguments as shell commands.
    /// </summary>
    public bool AllowBatchFiles { get; init; }

    public IReadOnlyList<ExternalDecoderProcessSnapshot> GetProcesses()
    {
        lock (_gate)
        {
            return _processes.Values.OrderBy(process => process.Id).ToArray();
        }
    }

    public IReadOnlyList<ExternalDecoderDiagnostic> GetDiagnostics(int limit)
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

    public Task<ExternalDecoderProcessSnapshot> StartAsync(string processId, ExternalDecoderStartRequest request, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var current = GetProcess(processId);

        if (!current.CanLaunch)
        {
            throw new InvalidOperationException($"{current.Id} is not launched by AeroHub; connect to it from the Imports panel instead.");
        }

        if (_messageBus is null || _acarsMessageParser is null || _aircraftTrackStore is null || _messageSequence is null)
        {
            throw new InvalidOperationException("Launching decoders needs the message pipeline, which this instance was created without.");
        }

        var executablePath = string.IsNullOrWhiteSpace(request.ExecutablePath) ? current.ExecutablePath ?? current.Id : request.ExecutablePath.Trim();
        var arguments = request.Arguments is null ? current.Arguments ?? string.Empty : request.Arguments.Trim();
        ValidateArguments(arguments);
        var resolvedPath = ResolveExecutable(current.Id, executablePath, AllowBatchFiles);
        var running = new RunningDecoder(resolvedPath, arguments, executablePath);

        lock (_gate)
        {
            if (_running.ContainsKey(current.Id))
            {
                throw new InvalidOperationException($"{current.Id} is already running.");
            }

            _running[current.Id] = running;
        }

        SetProcess(GetProcess(current.Id) with
        {
            State = SourceState.Starting,
            ExecutablePath = executablePath,
            Arguments = arguments,
            RestartCount = 0,
            LastError = null,
            LinesRead = 0,
            MessagesPublished = 0,
            FramesWithoutMessages = 0,
        });
        PersistSettings(current.Id, executablePath, arguments, autoStart: true);

        // A Stop may have removed this run while the state above was being recorded. The
        // supervisor is only started while the run is still registered, under the same lock
        // Stop removes it with, so Stop either finds the supervisor to wait for or there is none.
        lock (_gate)
        {
            if (_running.TryGetValue(current.Id, out var registered) && ReferenceEquals(registered, running))
            {
                running.Supervisor = Task.Run(() => SuperviseAsync(current.Id, running));
                return Task.FromResult(GetProcess(current.Id));
            }
        }

        // Stopped before it began: undo the "Starting" state and the auto-start that Stop's own
        // updates may have run ahead of.
        PersistSettings(current.Id, executablePath, arguments, autoStart: false);
        SetProcess(GetProcess(current.Id) with { State = SourceState.Offline, ProcessId = null, LastStoppedAtUtc = _clock.UtcNow });
        return Task.FromResult(GetProcess(current.Id));
    }

    public async Task<ExternalDecoderProcessSnapshot> StopAsync(string processId, CancellationToken cancellationToken = default)
    {
        var current = GetProcess(processId);
        RunningDecoder? running;

        lock (_gate)
        {
            _running.Remove(current.Id, out running);
        }

        if (running is not null)
        {
            running.Cancellation.Cancel();
            running.Kill();

            try
            {
                // Not the request's token: once the decoder is killed, the state below must be
                // recorded even if the caller has gone away.
                await running.Supervisor.WaitAsync(TimeSpan.FromSeconds(10), CancellationToken.None);
            }
            catch (TimeoutException)
            {
                AddDiagnostic(current.Id, "Warning", "EXTERNAL_DECODER_STOP_SLOW", $"{current.Id} did not exit within 10 seconds of being stopped.");
            }

            running.Cancellation.Dispose();
            AddDiagnostic(current.Id, "Info", "EXTERNAL_DECODER_STOPPED", $"Stopped {current.Id}.");
        }

        if (current.CanLaunch)
        {
            PersistSettings(current.Id, current.ExecutablePath ?? current.Id, current.Arguments ?? string.Empty, autoStart: false);
        }

        SetProcess(GetProcess(current.Id) with { State = SourceState.Offline, ProcessId = null, LastStoppedAtUtc = _clock.UtcNow });
        return GetProcess(current.Id);
    }

    public Task<ExternalDecoderSimulationResult> SimulateAsync(string processId, string scenario, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        if (!_processes.ContainsKey(processId))
        {
            throw new InvalidOperationException($"Unknown external decoder process '{processId}'.");
        }

        lock (_gate)
        {
            if (_running.ContainsKey(processId))
            {
                throw new InvalidOperationException($"{processId} is running; stop it before simulating scenarios.");
            }
        }

        var normalizedScenario = scenario.Trim().ToLowerInvariant();
        var current = GetProcess(processId);
        var updated = normalizedScenario switch
        {
            "start" => current with
            {
                State = SourceState.Online,
                DetectedVersion = $"{current.Id} sample-1",
                LastStartedAtUtc = _clock.UtcNow,
                LastError = null
            },
            "crash" => current with
            {
                State = SourceState.Degraded,
                RestartCount = Math.Min(current.RestartLimit, current.RestartCount + 1),
                LastError = "Process exited unexpectedly."
            },
            "timeout" => current with
            {
                State = SourceState.Degraded,
                LastError = "No decoder output arrived before timeout."
            },
            "malformed-output" => current with
            {
                State = SourceState.Degraded,
                LastError = "Decoder output failed the adapter contract."
            },
            "restart-limit" => current with
            {
                State = SourceState.Failed,
                RestartCount = current.RestartLimit,
                LastStoppedAtUtc = _clock.UtcNow,
                LastError = "Restart limit reached."
            },
            _ => throw new InvalidOperationException($"Unknown external decoder scenario '{scenario}'.")
        };

        SetProcess(updated);
        AddScenarioDiagnostic(processId, normalizedScenario);

        return Task.FromResult(new ExternalDecoderSimulationResult(processId, normalizedScenario, updated.State, updated.RestartCount, updated.LastError));
    }

    public void Dispose()
    {
        RunningDecoder[] running;

        lock (_gate)
        {
            running = [.. _running.Values];
            _running.Clear();
        }

        foreach (var decoder in running)
        {
            decoder.Cancellation.Cancel();
            decoder.Kill();
        }
    }

    /// <summary>
    /// Finds the executable the way a shell would (a bare name is looked up on PATH) and
    /// checks that it is the decoder it claims to be, so the endpoint can't launch an
    /// arbitrary program.
    /// </summary>
    public static string ResolveExecutable(string processId, string executablePath, bool allowBatchFiles = false)
    {
        // On Windows only a real program: a .cmd/.bat would run through cmd.exe, where the
        // arguments could chain any other command ("& del ...").
        if (OperatingSystem.IsWindows()
            && Path.HasExtension(executablePath)
            && !Path.GetExtension(executablePath).Equals(".exe", StringComparison.OrdinalIgnoreCase)
            && !(allowBatchFiles && IsBatchFile(executablePath)))
        {
            throw new InvalidOperationException($"The executable for {processId} must be a .exe program (got '{Path.GetFileName(executablePath)}').");
        }

        if (executablePath.IndexOfAny(['\r', '\n', '\0']) >= 0)
        {
            throw new InvalidOperationException("The executable path contains invalid characters.");
        }

        if (!string.Equals(Path.GetFileNameWithoutExtension(executablePath), processId, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException($"The executable for {processId} must be named {processId} (got '{Path.GetFileName(executablePath)}').");
        }

        var hasDirectory = executablePath.Contains(Path.DirectorySeparatorChar) || executablePath.Contains(Path.AltDirectorySeparatorChar);

        if (hasDirectory)
        {
            return File.Exists(executablePath)
                ? Path.GetFullPath(executablePath)
                : throw new InvalidOperationException($"{executablePath} does not exist.");
        }

        var extensions = !OperatingSystem.IsWindows() || Path.HasExtension(executablePath)
            ? [string.Empty]
            : allowBatchFiles ? new[] { ".exe", ".cmd", ".bat" } : [".exe"];

        foreach (var directory in (Environment.GetEnvironmentVariable("PATH") ?? string.Empty).Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            foreach (var extension in extensions)
            {
                var candidate = Path.Combine(directory.Trim('"'), executablePath + extension);

                if (File.Exists(candidate))
                {
                    return candidate;
                }
            }
        }

        throw new InvalidOperationException($"{executablePath} was not found on PATH. Install it or give the full path to the executable.");
    }

    /// <summary>
    /// The option AeroHub adds so the decoder writes JSON lines to stdout. acarsdec's differs
    /// by version, so it isn't added when the operator's arguments already ask for JSON on
    /// stdout (<c>-o 4</c> for 3.x, or a 4.x <c>--output json:file</c> without a path or to <c>-</c>).
    /// </summary>
    public static string OutputArgumentFor(string processId, string arguments)
    {
        if (!IsAcarsdec(processId))
        {
            return JsonOutputArgument;
        }

        var tokens = arguments.Split(' ', StringSplitOptions.RemoveEmptyEntries);

        for (var index = 0; index < tokens.Length; index++)
        {
            var token = tokens[index];
            var next = index + 1 < tokens.Length ? tokens[index + 1] : null;

            if (token == "-o4" || (token == "-o" && next == "4"))
            {
                return string.Empty;
            }

            if (token == "--output" && next is { } output
                && (output == "json:file" || output.StartsWith("json:file:path=-", StringComparison.Ordinal)))
            {
                return string.Empty;
            }
        }

        return AcarsdecJsonOutputArgument;
    }

    private static bool IsAcarsdec(string processId) => string.Equals(processId, "acarsdec", StringComparison.OrdinalIgnoreCase);

    private static string DomainFor(string processId) => processId.ToLowerInvariant() switch
    {
        "acarsdec" => "acars",
        "dumphfdl" => "hfdl",
        _ => "vdl2",
    };

    private static bool IsBatchFile(string path) =>
        Path.GetExtension(path).Equals(".cmd", StringComparison.OrdinalIgnoreCase)
        || Path.GetExtension(path).Equals(".bat", StringComparison.OrdinalIgnoreCase);

    private static void ValidateArguments(string arguments)
    {
        if (arguments.Length > MaximumArgumentLength || arguments.IndexOfAny(['\r', '\n', '\0']) >= 0)
        {
            throw new InvalidOperationException($"Decoder arguments must be a single line of at most {MaximumArgumentLength} characters.");
        }
    }

    private async Task SuperviseAsync(string processId, RunningDecoder running)
    {
        var token = running.Cancellation.Token;
        var restarts = 0;

        while (!token.IsCancellationRequested)
        {
            var runTime = Stopwatch.StartNew();
            string exitDescription;

            try
            {
                exitDescription = await RunOnceAsync(processId, running, token);
            }
            catch (Exception exception) when (exception is Win32Exception or InvalidOperationException or IOException)
            {
                exitDescription = $"Could not run {processId}: {exception.Message}";
            }
            catch (Exception exception)
            {
                exitDescription = $"{processId} output handling failed: {exception.Message}";
            }

            if (token.IsCancellationRequested)
            {
                return;
            }

            // A decoder that ran for a while before exiting gets a fresh set of restarts.
            restarts = runTime.Elapsed >= StableRunTime ? 1 : restarts + 1;
            var limit = GetProcess(processId).RestartLimit;

            if (restarts > limit)
            {
                var failed = UpdateProcessIfCurrent(processId, running, current => current with
                {
                    State = SourceState.Failed,
                    ProcessId = null,
                    RestartCount = limit,
                    LastStoppedAtUtc = _clock.UtcNow,
                    LastError = exitDescription,
                }, unregister: true);

                if (!failed)
                {
                    // Stopped (and maybe started again) meanwhile: that run owns the state now.
                    return;
                }

                AddDiagnostic(processId, "Error", "EXTERNAL_DECODER_RESTART_LIMIT", $"{processId} reached its restart limit. Last exit: {exitDescription}");

                // Don't crash-loop again on every launch of AeroHub; the operator restarts it.
                PersistSettings(processId, running.ExecutablePathAsEntered, running.Arguments, autoStart: false);
                return;
            }

            var delay = RestartDelay * Math.Pow(2, restarts - 1);
            var degraded = UpdateProcessIfCurrent(processId, running, current => current with
            {
                State = SourceState.Degraded,
                ProcessId = null,
                RestartCount = restarts,
                LastStoppedAtUtc = _clock.UtcNow,
                LastError = exitDescription,
            });

            if (!degraded)
            {
                return;
            }

            AddDiagnostic(processId, "Warning", "EXTERNAL_DECODER_CRASH", $"{exitDescription} Restarting in {delay.TotalSeconds:0.#} s ({restarts} of {limit}).");

            try
            {
                await Task.Delay(delay, token);
            }
            catch (OperationCanceledException)
            {
                return;
            }
        }
    }

    private async Task<string> RunOnceAsync(string processId, RunningDecoder running, CancellationToken token)
    {
        var startInfo = new ProcessStartInfo(running.ExecutablePath)
        {
            Arguments = $"{running.Arguments} {OutputArgumentFor(processId, running.Arguments)}".Trim(),
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            RedirectStandardInput = true,
            CreateNoWindow = true,
        };

        using var process = new Process { StartInfo = startInfo };
        process.Start();
        running.Process = process;
        process.StandardInput.Close();

        if (token.IsCancellationRequested)
        {
            running.Kill();
        }

        UpdateProcessIfCurrent(processId, running, current => current with
        {
            State = SourceState.Online,
            ProcessId = process.Id,
            LastStartedAtUtc = _clock.UtcNow,
            LastError = null,
        });
        AddDiagnostic(processId, "Info", "EXTERNAL_DECODER_STARTED", $"Started {processId} (pid {process.Id}): {Path.GetFileName(running.ExecutablePath)} {startInfo.Arguments}");

        var stderr = ReadStandardErrorAsync(processId, process);
        var output = new OutputState(
            running,
            new ExternalDecoderImportMapper(_messageBus!, _clock, _acarsMessageParser!, _aircraftTrackStore!, _messageSequence!, processId, nameof(ExternalDecoderProcessManager), DuplicateWindow, DuplicateMaxAge),
            new ImportSourceDefinition(
                $"live-{processId}",
                $"{processId} live decoder",
                DomainFor(processId),
                "stdout",
                $"application/json; decoder={processId}"));

        using var flushStop = new CancellationTokenSource();
        var flush = FlushCountersAsync(processId, output, flushStop.Token);

        try
        {
            // Bounded: a decoder printing without newlines must not grow one line without limit.
            var reader = new BoundedLineReader(process.StandardOutput, MaximumOutputLineLength);

            while (await reader.ReadLineAsync() is { } line)
            {
                await HandleOutputLineAsync(processId, line, output, token);
            }
        }
        catch
        {
            // Nothing reads the decoder's output after this, so it must not outlive the
            // failure: left running it would hold the SDR and block the restarted copy.
            running.Kill();
            await flushStop.CancelAsync();
            throw;
        }

        await process.WaitForExitAsync();
        await flushStop.CancelAsync();
        await flush;
        PublishCounters(processId, output);
        var lastError = await stderr;
        return $"{processId} exited with code {process.ExitCode}{(lastError is null ? "." : $": {lastError}")}";
    }

    private async Task HandleOutputLineAsync(string processId, string line, OutputState output, CancellationToken token)
    {
        if (string.IsNullOrWhiteSpace(line))
        {
            return;
        }

        output.LinesRead++;
        output.LastOutputAtUtc = _clock.UtcNow;
        var converted = line.Length > MaximumOutputLineLength
            ? new DumpDecoderLine(DumpDecoderLineKind.Malformed, null, null, $"Output line exceeded {MaximumOutputLineLength} characters.")
            : IsAcarsdec(processId) ? AcarsdecJsonAdapter.Convert(line) : DumpDecoderJsonAdapter.Convert(line);

        if (converted.Version is { } version && version != output.Version)
        {
            output.Version = version;
            UpdateProcessIfCurrent(processId, output.Owner, current => current with { DetectedVersion = $"{processId} {version}" });
        }

        switch (converted.Kind)
        {
            case DumpDecoderLineKind.Malformed:
                output.MalformedLines++;

                // A decoder started with the wrong options can print nothing but noise; report
                // the 1st, 10th, 100th... such line rather than every one.
                if (IsPowerOfTen(output.MalformedLines))
                {
                    AddDiagnostic(processId, "Warning", "EXTERNAL_DECODER_MALFORMED_OUTPUT", $"{converted.Problem} ({output.MalformedLines} malformed line(s) so far.)");
                }

                break;
            case DumpDecoderLineKind.NoMessage:
                output.FramesWithoutMessages++;
                break;
            case DumpDecoderLineKind.Message:
                var context = new ImportRecordContext(output.Source, $"{processId}:stdout", (int)Math.Min(output.LinesRead, int.MaxValue));
                ImportOutcome outcome;

                try
                {
                    outcome = await output.Mapper.MapAsync(converted.Record, context, token);
                }
                catch (Exception exception) when (exception is not OperationCanceledException)
                {
                    // Saving or publishing one message failed (a full disk, a locked database,
                    // a throwing subscriber). That frame is lost, but the radio keeps decoding:
                    // treating it as a crash would kill the decoder and, after a few, turn off
                    // its auto-start. Reported as the 1st, 10th, 100th... failure.
                    output.FailedMessages++;

                    if (IsPowerOfTen(output.FailedMessages))
                    {
                        AddDiagnostic(processId, "Error", "EXTERNAL_DECODER_MESSAGE_FAILED", $"Could not store or publish a {processId} message: {exception.Message} ({output.FailedMessages} failure(s) so far.)");
                    }

                    break;
                }

                if (outcome.Accepted)
                {
                    output.MessagesPublished++;
                }
                else if (outcome.Code == ExternalDecoderImportMapper.DuplicateRecordCode)
                {
                    // Retransmissions are routine on a live channel: count them, and report the
                    // 1st, 10th, 100th... rather than every one.
                    output.DuplicateFrames++;

                    if (IsPowerOfTen(output.DuplicateFrames))
                    {
                        AddDiagnostic(processId, "Info", outcome.Code, $"{outcome.Message} ({output.DuplicateFrames} duplicate frame(s) so far.)");
                    }
                }
                else
                {
                    AddDiagnostic(processId, outcome.Severity, outcome.Code, outcome.Message);
                }

                break;
        }

        output.Dirty = true;
    }

    /// <summary>Counters change on every frame; the UI only needs them about once a second.</summary>
    private async Task FlushCountersAsync(string processId, OutputState output, CancellationToken token)
    {
        using var timer = new PeriodicTimer(StatePublishInterval);

        try
        {
            while (await timer.WaitForNextTickAsync(token))
            {
                if (output.Dirty)
                {
                    PublishCounters(processId, output);
                }
            }
        }
        catch (OperationCanceledException)
        {
        }
    }

    private void PublishCounters(string processId, OutputState output)
    {
        output.Dirty = false;
        UpdateProcessIfCurrent(processId, output.Owner, current => current with
        {
            LinesRead = output.LinesRead,
            MessagesPublished = output.MessagesPublished,
            FramesWithoutMessages = output.FramesWithoutMessages,
            LastOutputAtUtc = output.LastOutputAtUtc,
        });
    }

    /// <summary>
    /// Applies a supervisor's update only while that run is still the registered one. After a
    /// stop that timed out, the old supervisor can still be winding down while a new run has
    /// started; its late updates must not overwrite the new run's state.
    /// </summary>
    private bool UpdateProcessIfCurrent(
        string processId,
        RunningDecoder running,
        Func<ExternalDecoderProcessSnapshot, ExternalDecoderProcessSnapshot> update,
        bool unregister = false)
    {
        ExternalDecoderProcessSnapshot updated;

        lock (_gate)
        {
            if (!_running.TryGetValue(processId, out var registered) || !ReferenceEquals(registered, running))
            {
                return false;
            }

            if (unregister)
            {
                _running.Remove(processId);
            }

            updated = update(_processes[processId]);
            _processes[processId] = updated;
        }

        ProcessStateChanged?.Invoke(this, updated);
        return true;
    }

    private async Task<string?> ReadStandardErrorAsync(string processId, Process process)
    {
        string? lastLine = null;
        var reported = 0;

        // At most about 1 KB of a line is held, so a decoder that writes progress with bare
        // carriage returns, or never ends a line, can't grow one string without limit.
        var reader = new BoundedLineReader(process.StandardError, 1024);

        while (await reader.ReadLineAsync() is { } line)
        {
            if (string.IsNullOrWhiteSpace(line))
            {
                continue;
            }

            lastLine = line.Length > 300 ? line[..300] : line;

            // Startup banners and errors are useful; a decoder that logs continuously is not.
            if (reported++ < 20)
            {
                AddDiagnostic(processId, "Info", "EXTERNAL_DECODER_STDERR", lastLine);
            }
        }

        return lastLine;
    }

    private static bool IsPowerOfTen(long value)
    {
        while (value >= 10 && value % 10 == 0)
        {
            value /= 10;
        }

        return value == 1;
    }

    private ExternalDecoderProcessSnapshot GetProcess(string processId)
    {
        lock (_gate)
        {
            return _processes.TryGetValue(processId, out var process)
                ? process
                : throw new InvalidOperationException($"Unknown external decoder process '{processId}'.");
        }
    }

    private void SetProcess(ExternalDecoderProcessSnapshot snapshot)
    {
        lock (_gate)
        {
            _processes[snapshot.Id] = snapshot;
        }

        ProcessStateChanged?.Invoke(this, snapshot);
    }

    private void PersistSettings(string processId, string executablePath, string arguments, bool autoStart)
    {
        if (_settingsStore is null)
        {
            return;
        }

        _settingsStore.UpdateSettings(current => current with
        {
            ExternalDecoders =
            [
                .. (current.ExternalDecoders ?? []).Where(entry => !string.Equals(entry.ProcessId, processId, StringComparison.OrdinalIgnoreCase)),
                new ExternalDecoderSettings(processId, executablePath, arguments, autoStart),
            ],
        });
    }

    private void AddScenarioDiagnostic(string processId, string scenario)
    {
        var (severity, code, message) = scenario switch
        {
            "start" => ("Info", "EXTERNAL_DECODER_STARTED", $"Simulated: external decoder {processId} startup validation succeeded."),
            "crash" => ("Warning", "EXTERNAL_DECODER_CRASH", $"Simulated: external decoder {processId} exited unexpectedly and is eligible for restart."),
            "timeout" => ("Warning", "EXTERNAL_DECODER_TIMEOUT", $"Simulated: external decoder {processId} produced no output before timeout."),
            "malformed-output" => ("Warning", "EXTERNAL_DECODER_MALFORMED_OUTPUT", $"Simulated: external decoder {processId} emitted malformed output."),
            "restart-limit" => ("Error", "EXTERNAL_DECODER_RESTART_LIMIT", $"Simulated: external decoder {processId} reached its restart limit."),
            _ => ("Info", "EXTERNAL_DECODER_EVENT", $"Simulated: external decoder {processId} event: {scenario}.")
        };

        AddDiagnostic(processId, severity, code, message);
    }

    private void AddDiagnostic(string processId, string severity, string code, string message)
    {
        var diagnostic = new ExternalDecoderDiagnostic(
            $"external-decoder-diagnostic-{Interlocked.Increment(ref _diagnosticSequence)}",
            _clock.UtcNow,
            processId,
            severity,
            code,
            message);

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

    private sealed class RunningDecoder(string executablePath, string arguments, string executablePathAsEntered)
    {
        public string ExecutablePath { get; } = executablePath;

        /// <summary>What the operator typed (e.g. a bare name found on PATH), which is what gets saved.</summary>
        public string ExecutablePathAsEntered { get; } = executablePathAsEntered;

        public string Arguments { get; } = arguments;

        public CancellationTokenSource Cancellation { get; } = new();

        public Task Supervisor { get; set; } = Task.CompletedTask;

        public Process? Process { get; set; }

        public void Kill()
        {
            try
            {
                if (Process is { HasExited: false } process)
                {
                    process.Kill(entireProcessTree: true);
                }
            }
            catch (Exception exception) when (exception is InvalidOperationException or Win32Exception or NotSupportedException)
            {
                // Already exited, or never started.
            }
        }
    }

    private sealed class OutputState(RunningDecoder owner, ExternalDecoderImportMapper mapper, ImportSourceDefinition source)
    {
        public RunningDecoder Owner { get; } = owner;

        public ExternalDecoderImportMapper Mapper { get; } = mapper;

        public ImportSourceDefinition Source { get; } = source;

        public volatile bool Dirty;

        public string? Version { get; set; }

        public long LinesRead { get; set; }

        public long MessagesPublished { get; set; }

        public long FramesWithoutMessages { get; set; }

        public long MalformedLines { get; set; }

        public long DuplicateFrames { get; set; }

        public long FailedMessages { get; set; }

        public DateTimeOffset? LastOutputAtUtc { get; set; }
    }
}
