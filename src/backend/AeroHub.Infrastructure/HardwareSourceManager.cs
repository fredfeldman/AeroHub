using System.Diagnostics;
using System.Net.Sockets;
using AeroHub.Contracts;
using AeroHub.Core;
using AeroHub.Infrastructure.Hardware;

namespace AeroHub.Infrastructure;

/// <summary>
/// Owns the hardware input sources. <c>rtl-tcp-local</c> is a real rtl_tcp client: it
/// connects, checks the "RTL0" greeting, tunes the dongle and measures the IQ stream,
/// reconnecting if the server drops. The file/audio source is still simulated, and the
/// scenario simulation is kept for exercising the UI without hardware.
/// </summary>
public sealed class HardwareSourceManager : IHardwareSourceManager, IDisposable
{
    public const string RtlTcpSourceId = "rtl-tcp-local";
    private const double RtlSampleRateGapStartHz = 300_000;
    private const double RtlSampleRateGapEndHz = 900_000;
    public const string DefaultRtlTcpHost = "127.0.0.1";
    public const int DefaultRtlTcpPort = 1234;
    private const int MaximumDiagnostics = 200;
    private const int IqBufferBytes = 16 * 1024;
    private const int MaximumReconnectAttempts = 5;
    private const double ClippingThreshold = 0.01;
    private static readonly TimeSpan StallTimeout = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan MetricsInterval = TimeSpan.FromSeconds(1);
    private readonly Dictionary<string, RtlTcpSession> _sessions = new(StringComparer.OrdinalIgnoreCase);
    private readonly IClock _clock;
    private readonly ISettingsStore? _settingsStore;
    private readonly object _gate = new();
    private readonly List<HardwareSourceDiagnostic> _diagnostics = [];
    private readonly Dictionary<string, HardwareSourceSnapshot> _sources = new(StringComparer.OrdinalIgnoreCase);
    private int _diagnosticSequence;

    public HardwareSourceManager(IClock clock, ISettingsStore? settingsStore = null)
    {
        _clock = clock;
        _settingsStore = settingsStore;

        var defaultSources = new List<HardwareSourceSnapshot>
        {
            CreateSource("file-audio-iq", "File/audio IQ input", "FileAudioInputAdapter", "file-audio", new HardwareSourceCapabilities(48000, 192000, 48000, 0.1, 30000, ["software-level"], true, "timestamped-audio-buffers", true)),
            CreateSource("rtl-tcp-local", "rtl_tcp local SDR", "RtlTcpSourceAdapter", "rtl-tcp", new HardwareSourceCapabilities(225001, 2400000, 2400000, 24, 1766, ["manual-tenth-db", "agc"], true, "raw-u8-interleaved-iq", false))
        };

        var savedSources = _settingsStore?.GetSettings().HardwareSources;

        foreach (var def in defaultSources)
        {
            var saved = savedSources?.FirstOrDefault(s => string.Equals(s.SourceId, def.Id, StringComparison.OrdinalIgnoreCase));
            var freq = saved?.FrequencyMHz ?? def.Metrics.TunedFrequencyMHz;
            var rate = saved?.SampleRateHz ?? def.Metrics.ConfiguredSampleRateHz;

            _sources[def.Id] = def with
            {
                Endpoint = def.Id == RtlTcpSourceId ? $"{saved?.Host ?? DefaultRtlTcpHost}:{saved?.Port ?? DefaultRtlTcpPort}" : null,
                // Older versions saved 0 dB for every source whatever was chosen, so 0 reads as auto.
                GainDb = def.Id == RtlTcpSourceId && saved is { AgcEnabled: false, GainDb: > 0 } ? saved.GainDb : null,
                Metrics = def.Metrics with
                {
                    TunedFrequencyMHz = freq,
                    ConfiguredSampleRateHz = rate
                }
            };
        }
    }

    public event EventHandler<HardwareSourceSnapshot>? SourceStateChanged;

    /// <summary>Delay before the first reconnect attempt; it doubles for each further one.</summary>
    public TimeSpan ReconnectDelay { get; init; } = TimeSpan.FromSeconds(1);

    /// <summary>How long a connect (TCP connect, greeting and tuning) may take before it fails.</summary>
    public TimeSpan ConnectTimeout { get; init; } = TimeSpan.FromSeconds(5);

    public event EventHandler<HardwareSourceDiagnostic>? DiagnosticReceived;

    public IReadOnlyList<HardwareSourceSnapshot> GetSources()
    {
        lock (_gate)
        {
            return _sources.Values.OrderBy(source => source.Id).ToArray();
        }
    }

    public IReadOnlyList<HardwareSourceDiagnostic> GetDiagnostics(int limit)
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

    public async Task<HardwareSourceSnapshot> StartAsync(HardwareSourceStartRequest request, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var source = GetSource(request.SourceId);
        ValidateRequest(request, source);

        lock (_gate)
        {
            if (_sessions.ContainsKey(source.Id))
            {
                throw new InvalidOperationException($"{source.Name} is already connected; stop it before starting it again.");
            }
        }

        if (request.RequiresExclusiveOwnership || source.Capabilities.RequiresExclusiveOwnership)
        {
            var owner = GetSources().FirstOrDefault(candidate => candidate.State is SourceState.Starting or SourceState.Online && candidate.OwnerDecoderId is not null);

            if (owner is not null && !string.Equals(owner.Id, request.SourceId, StringComparison.OrdinalIgnoreCase))
            {
                var blocked = source with
                {
                    State = SourceState.Failed,
                    LastError = $"Exclusive source already owned by {owner.OwnerDecoderId} on {owner.Id}."
                };
                SetSource(blocked);
                AddDiagnostic(blocked.Id, "Error", "HARDWARE_SOURCE_OWNERSHIP_BLOCKED", blocked.LastError);
                return blocked;
            }
        }

        if (source.Id == RtlTcpSourceId)
        {
            return await StartRtlTcpAsync(source, request, cancellationToken);
        }

        var updatedMetrics = source.Metrics with
        {
            State = SourceState.Online,
            ConfiguredSampleRateHz = request.SampleRateHz,
            ConfiguredBandwidthHz = request.BandwidthHz,
            TunedFrequencyMHz = request.FrequencyMHz,
            BuffersReceived = source.Metrics.BuffersReceived + 16,
            DroppedBuffers = source.Metrics.DroppedBuffers,
            SignalLevelDbfs = -32.5,
            SnrDb = 18.4,
            QueueDepth = 2,
            IsClipping = false,
            LastBufferAtUtc = _clock.UtcNow
        };
        var updated = source with
        {
            State = SourceState.Online,
            OwnerDecoderId = request.DecoderId,
            Metrics = updatedMetrics,
            LastError = null
        };

        SetSource(updated);
        PersistSourceSettings();
        AddDiagnostic(updated.Id, "Info", "HARDWARE_SOURCE_STARTED", $"{updated.Name} started for decoder {request.DecoderId}.");
        return updated;
    }

    public async Task<HardwareSourceSnapshot> StopAsync(string sourceId, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var source = GetSource(sourceId);
        RtlTcpSession? session;

        lock (_gate)
        {
            _sessions.Remove(source.Id, out session);
        }

        if (session is not null)
        {
            if (await session.CloseAsync() is { } readerFailure)
            {
                AddDiagnostic(source.Id, "Warning", "HARDWARE_SOURCE_READER_FAILED",
                    $"The rtl_tcp stream reader for {source.Name} had failed: {readerFailure.Message}");
            }

            source = GetSource(sourceId);
        }

        var updatedMetrics = source.Metrics with
        {
            State = SourceState.Offline,
            QueueDepth = 0,
            IsClipping = false
        };
        var updated = source with
        {
            State = SourceState.Offline,
            OwnerDecoderId = null,
            Metrics = updatedMetrics,
            LastError = null
        };

        SetSource(updated);
        AddDiagnostic(updated.Id, "Info", "HARDWARE_SOURCE_STOPPED", $"{updated.Name} stopped.");
        return updated;
    }

    public Task<HardwareSourceSimulationResult> SimulateAsync(string sourceId, string scenario, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var source = GetSource(sourceId);

        lock (_gate)
        {
            if (_sessions.ContainsKey(source.Id))
            {
                throw new InvalidOperationException($"{source.Name} is connected to a real server; stop it before simulating scenarios.");
            }
        }

        var normalizedScenario = scenario.Trim().ToLowerInvariant();
        var updated = normalizedScenario switch
        {
            "buffer-drop" => source with
            {
                State = SourceState.Degraded,
                Metrics = source.Metrics with
                {
                    State = SourceState.Degraded,
                    BuffersReceived = source.Metrics.BuffersReceived + 32,
                    DroppedBuffers = source.Metrics.DroppedBuffers + 7,
                    QueueDepth = 9,
                    LastBufferAtUtc = _clock.UtcNow
                },
                LastError = "Input queue dropped buffers under load."
            },
            "reconnect" => source with
            {
                State = SourceState.Online,
                Metrics = source.Metrics with
                {
                    State = SourceState.Online,
                    ReconnectCount = source.Metrics.ReconnectCount + 1,
                    QueueDepth = 1,
                    LastBufferAtUtc = _clock.UtcNow
                },
                LastError = null
            },
            "clipping" => source with
            {
                State = SourceState.Degraded,
                Metrics = source.Metrics with
                {
                    State = SourceState.Degraded,
                    BuffersReceived = source.Metrics.BuffersReceived + 12,
                    SignalLevelDbfs = -1.2,
                    SnrDb = 7.8,
                    QueueDepth = 4,
                    IsClipping = true,
                    LastBufferAtUtc = _clock.UtcNow
                },
                LastError = "Input level is clipping."
            },
            "failure" => source with
            {
                State = SourceState.Failed,
                Metrics = source.Metrics with
                {
                    State = SourceState.Failed,
                    QueueDepth = 0,
                    IsClipping = false
                },
                LastError = "Adapter stopped after unrecoverable input failure."
            },
            _ => throw new InvalidOperationException($"Unknown hardware source scenario '{scenario}'.")
        };

        SetSource(updated);
        AddDiagnostic(updated.Id, DiagnosticSeverityFor(normalizedScenario), DiagnosticCodeFor(normalizedScenario), updated.LastError ?? $"{updated.Name} recovered after {normalizedScenario}.");
        return Task.FromResult(new HardwareSourceSimulationResult(updated.Id, normalizedScenario, updated.State, updated.Metrics.DroppedBuffers, updated.Metrics.ReconnectCount, updated.Metrics.IsClipping, updated.LastError));
    }

    public void Dispose()
    {
        RtlTcpSession[] sessions;

        lock (_gate)
        {
            sessions = [.. _sessions.Values];
            _sessions.Clear();
        }

        foreach (var session in sessions)
        {
            session.Cancellation.Cancel();
            session.Detach();
        }
    }

    private async Task<HardwareSourceSnapshot> StartRtlTcpAsync(HardwareSourceSnapshot source, HardwareSourceStartRequest request, CancellationToken cancellationToken)
    {
        var saved = ParseEndpoint(source.Endpoint);
        var host = string.IsNullOrWhiteSpace(request.Host) ? saved.Host ?? DefaultRtlTcpHost : request.Host.Trim();
        var port = request.Port ?? saved.Port ?? DefaultRtlTcpPort;

        if (port is < 1 or > 65535)
        {
            throw new InvalidOperationException($"Port {port} is not a valid TCP port.");
        }

        if (request.GainDb is < 0 or > 60)
        {
            throw new InvalidOperationException($"Gain {request.GainDb} dB is outside 0-60 dB.");
        }

        var frequencyMHz = request.FrequencyMHz ?? source.Metrics.TunedFrequencyMHz ?? 1090;

        // The saved frequency comes from the settings file, which isn't range-checked; outside the
        // tuner's range the rtl_tcp command would overflow and tune somewhere arbitrary.
        if (!(frequencyMHz >= source.Capabilities.MinimumFrequencyMHz && frequencyMHz <= source.Capabilities.MaximumFrequencyMHz))
        {
            throw new InvalidOperationException($"Frequency {frequencyMHz} MHz is outside {source.Name} tuning range.");
        }
        var session = new RtlTcpSession(source.Id, host, port, request.SampleRateHz, frequencyMHz, request.GainDb);

        lock (_gate)
        {
            if (!_sessions.TryAdd(source.Id, session))
            {
                throw new InvalidOperationException($"{source.Name} is already connected; stop it before starting it again.");
            }
        }

        SetSource(source with { State = SourceState.Starting, Endpoint = session.Endpoint, GainDb = request.GainDb, OwnerDecoderId = request.DecoderId, LastError = null });
        RtlTcpDongleInfo info;

        try
        {
            info = await ConnectRtlTcpAsync(session, cancellationToken);
        }
        catch (Exception exception) when (IsConnectionFailure(exception) || exception is OperationCanceledException)
        {
            // Stop was pressed while connecting: StopAsync already removed the session and
            // set the source Offline, so this isn't a failure to report.
            // The token source isn't disposed on these paths: a Stop racing this one may still
            // be about to cancel it.
            if (session.Cancellation.IsCancellationRequested && !cancellationToken.IsCancellationRequested)
            {
                return GetSource(source.Id);
            }

            lock (_gate)
            {
                // Stop may have taken the session already; then it owns the source's state.
                if (!(_sessions.TryGetValue(source.Id, out var registered) && ReferenceEquals(registered, session)))
                {
                    return GetSource(source.Id);
                }

                _sessions.Remove(source.Id);
            }
            var message = exception is OperationCanceledException && !cancellationToken.IsCancellationRequested
                ? $"rtl_tcp at {session.Endpoint} did not answer within {ConnectTimeout.TotalSeconds:0} s."
                : $"Could not connect to rtl_tcp at {session.Endpoint}: {exception.Message}";
            var failed = GetSource(source.Id) with
            {
                State = SourceState.Failed,
                OwnerDecoderId = null,
                Metrics = source.Metrics with { State = SourceState.Failed },
                LastError = message,
            };
            SetSource(failed);
            AddDiagnostic(source.Id, "Error", "HARDWARE_SOURCE_CONNECT_FAILED", message);
            cancellationToken.ThrowIfCancellationRequested();
            return failed;
        }

        var online = GetSource(source.Id) with
        {
            State = SourceState.Online,
            DeviceInfo = info.Describe(),
            Metrics = source.Metrics with
            {
                State = SourceState.Online,
                ConfiguredSampleRateHz = request.SampleRateHz,
                ConfiguredBandwidthHz = request.BandwidthHz,
                TunedFrequencyMHz = frequencyMHz,
                BuffersReceived = 0,
                DroppedBuffers = 0,
                ReconnectCount = 0,
                SignalLevelDbfs = null,
                SnrDb = null,
                QueueDepth = 0,
                IsClipping = false,
                LastBufferAtUtc = null,
            },
        };
        // Published only while this session is still the registered one, under the lock Stop
        // removes it with: a Stop that landed after the connect then finds the reader to wait
        // for, and one that landed before it isn't overwritten by a phantom "Online".
        lock (_gate)
        {
            if (!(_sessions.TryGetValue(source.Id, out var registered) && ReferenceEquals(registered, session))
                || session.Cancellation.IsCancellationRequested)
            {
                session.Detach();
                return _sources[source.Id];
            }

            _sources[source.Id] = online;
            session.Reader = Task.Run(() => StreamRtlTcpAsync(session));
        }

        // The stored state, not "online": a Stop may already have replaced it.
        SourceStateChanged?.Invoke(this, GetSource(source.Id));
        PersistSourceSettings();
        AddDiagnostic(source.Id, "Info", "HARDWARE_SOURCE_STARTED",
            $"Connected to rtl_tcp at {session.Endpoint} ({info.Describe()}); tuned to {frequencyMHz:0.000###} MHz at {request.SampleRateHz:0} S/s, gain {(request.GainDb is { } gain ? $"{gain:0.#} dB" : "auto")}.");
        return online;
    }

    /// <summary>Connects, reads the greeting and sends the tuning commands.</summary>
    private async Task<RtlTcpDongleInfo> ConnectRtlTcpAsync(RtlTcpSession session, CancellationToken cancellationToken)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, session.Cancellation.Token);
        timeout.CancelAfter(ConnectTimeout);
        var client = new TcpClient { NoDelay = true };

        try
        {
            await client.ConnectAsync(session.Host, session.Port, timeout.Token);
            var stream = client.GetStream();
            var header = new byte[RtlTcpProtocol.HeaderLength];
            await stream.ReadExactlyAsync(header, timeout.Token);
            var info = RtlTcpProtocol.ParseHeader(header);

            foreach (var command in RtlTcpProtocol.TuneCommands(session.SampleRateHz, session.FrequencyMHz, session.GainDb))
            {
                await stream.WriteAsync(command, timeout.Token);
            }

            session.Attach(client, stream);
            return info;
        }
        catch
        {
            client.Dispose();
            throw;
        }
    }

    private async Task StreamRtlTcpAsync(RtlTcpSession session)
    {
        var token = session.Cancellation.Token;
        var buffer = new byte[IqBufferBytes];
        var failures = 0;

        while (!token.IsCancellationRequested)
        {
            if (session.Stream is null)
            {
                try
                {
                    var info = await ConnectRtlTcpAsync(session, CancellationToken.None);
                    SetSource(GetSource(session.SourceId) with { State = SourceState.Online, DeviceInfo = info.Describe(), LastError = null });
                    AddDiagnostic(session.SourceId, "Info", "HARDWARE_SOURCE_RECONNECTED", $"Reconnected to rtl_tcp at {session.Endpoint} ({info.Describe()}).");
                }
                catch (Exception exception) when ((IsConnectionFailure(exception) || exception is OperationCanceledException) && !token.IsCancellationRequested)
                {
                    if (!await HandleConnectionLossAsync(session, ++failures, exception is OperationCanceledException ? "the server did not answer" : exception.Message))
                    {
                        return;
                    }

                    continue;
                }
                catch (OperationCanceledException)
                {
                    return;
                }
            }

            // A stop can detach the stream at any moment, including between the check above and here.
            if (session.Stream is not { } stream)
            {
                if (token.IsCancellationRequested)
                {
                    return;
                }

                continue;
            }

            using var stall = CancellationTokenSource.CreateLinkedTokenSource(token);

            try
            {
                var interval = Stopwatch.StartNew();
                var levels = new LevelAccumulator();

                while (true)
                {
                    stall.CancelAfter(StallTimeout);
                    await stream.ReadExactlyAsync(buffer, stall.Token);

                    if (!stall.TryReset())
                    {
                        throw new OperationCanceledException(stall.Token);
                    }

                    failures = 0;
                    levels.Add(RtlTcpProtocol.MeasureLevel(buffer));

                    if (interval.Elapsed >= MetricsInterval)
                    {
                        PublishLevels(session.SourceId, levels);
                        levels = new LevelAccumulator();
                        interval.Restart();
                    }
                }
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested)
            {
                return;
            }
            catch (Exception exception) when (IsConnectionFailure(exception) || exception is OperationCanceledException or ObjectDisposedException)
            {
                session.Detach();

                if (token.IsCancellationRequested)
                {
                    return;
                }

                var reason = exception switch
                {
                    OperationCanceledException => $"no IQ data for {StallTimeout.TotalSeconds:0} s",
                    EndOfStreamException => "the server closed the connection",
                    _ => exception.Message,
                };

                if (!await HandleConnectionLossAsync(session, ++failures, reason))
                {
                    return;
                }
            }
        }
    }

    /// <summary>Marks the source degraded and waits before reconnecting; false once it gives up.</summary>
    private async Task<bool> HandleConnectionLossAsync(RtlTcpSession session, int failures, string reason)
    {
        var source = GetSource(session.SourceId);

        if (failures > MaximumReconnectAttempts)
        {
            lock (_gate)
            {
                if (_sessions.TryGetValue(session.SourceId, out var registered) && ReferenceEquals(registered, session))
                {
                    _sessions.Remove(session.SourceId);
                }
            }

            var message = $"Gave up on rtl_tcp at {session.Endpoint} after {MaximumReconnectAttempts} reconnect attempts: {reason}.";
            SetSource(source with
            {
                State = SourceState.Failed,
                OwnerDecoderId = null,
                Metrics = source.Metrics with { State = SourceState.Failed, QueueDepth = 0 },
                LastError = message,
            });
            AddDiagnostic(session.SourceId, "Error", "HARDWARE_SOURCE_FAILED", message);
            return false;
        }

        var delay = ReconnectDelay * Math.Pow(2, failures - 1);
        var lost = $"Lost rtl_tcp at {session.Endpoint}: {reason}. Reconnecting in {delay.TotalSeconds:0.#} s ({failures} of {MaximumReconnectAttempts}).";
        SetSource(source with
        {
            State = SourceState.Degraded,
            Metrics = source.Metrics with { State = SourceState.Degraded, ReconnectCount = source.Metrics.ReconnectCount + 1 },
            LastError = lost,
        });
        AddDiagnostic(session.SourceId, "Warning", "HARDWARE_SOURCE_DISCONNECTED", lost);

        try
        {
            await Task.Delay(delay, session.Cancellation.Token);
            return true;
        }
        catch (OperationCanceledException)
        {
            return false;
        }
    }

    private void PublishLevels(string sourceId, LevelAccumulator levels)
    {
        var source = GetSource(sourceId);
        var isClipping = levels.ClippedFraction > ClippingThreshold;

        if (isClipping && !source.Metrics.IsClipping)
        {
            AddDiagnostic(sourceId, "Warning", "HARDWARE_SOURCE_CLIPPING", $"{levels.ClippedFraction:P1} of IQ samples are at full scale; lower the gain.");
        }

        SetSource(source with
        {
            State = SourceState.Online,
            Metrics = source.Metrics with
            {
                State = SourceState.Online,
                BuffersReceived = source.Metrics.BuffersReceived + levels.Buffers,
                SignalLevelDbfs = Math.Round(levels.MeanPowerDbfs, 1),
                IsClipping = isClipping,
                LastBufferAtUtc = _clock.UtcNow,
            },
            LastError = null,
        });
    }

    private static bool IsConnectionFailure(Exception exception)
    {
        return exception is SocketException or IOException or InvalidDataException;
    }

    private static (string? Host, int? Port) ParseEndpoint(string? endpoint)
    {
        if (string.IsNullOrWhiteSpace(endpoint))
        {
            return (null, null);
        }

        var separator = endpoint.LastIndexOf(':');
        return separator > 0 && int.TryParse(endpoint[(separator + 1)..], out var port)
            ? (endpoint[..separator], port)
            : (endpoint, null);
    }

    private sealed class LevelAccumulator
    {
        private double _linearPowerSum;
        private double _clippedSum;

        public int Buffers { get; private set; }

        public double MeanPowerDbfs => Buffers == 0 || _linearPowerSum <= 0 ? double.NegativeInfinity : 10 * Math.Log10(_linearPowerSum / Buffers);

        public double ClippedFraction => Buffers == 0 ? 0 : _clippedSum / Buffers;

        public void Add(IqLevel level)
        {
            Buffers++;
            _linearPowerSum += double.IsNegativeInfinity(level.PowerDbfs) ? 0 : Math.Pow(10, level.PowerDbfs / 10);
            _clippedSum += level.ClippedFraction;
        }
    }

    private sealed class RtlTcpSession(string sourceId, string host, int port, double sampleRateHz, double frequencyMHz, double? gainDb)
    {
        private readonly object _connectionGate = new();
        private TcpClient? _client;

        public string SourceId { get; } = sourceId;

        public string Host { get; } = host;

        public int Port { get; } = port;

        public string Endpoint => $"{Host}:{Port}";

        public double SampleRateHz { get; } = sampleRateHz;

        public double FrequencyMHz { get; } = frequencyMHz;

        public double? GainDb { get; } = gainDb;

        public CancellationTokenSource Cancellation { get; } = new();

        public NetworkStream? Stream { get; private set; }

        public Task Reader { get; set; } = Task.CompletedTask;

        /// <summary>
        /// Takes over a connected client. Throws if the session was stopped meanwhile (the caller
        /// then disposes the client), so a stop pressed mid-connect can't leave the socket open
        /// and the dongle taken.
        /// </summary>
        public void Attach(TcpClient client, NetworkStream stream)
        {
            lock (_connectionGate)
            {
                if (Cancellation.IsCancellationRequested)
                {
                    throw new OperationCanceledException("The rtl_tcp session was stopped while connecting.");
                }

                _client = client;
                Stream = stream;
            }
        }

        public void Detach()
        {
            TcpClient? client;

            lock (_connectionGate)
            {
                Stream = null;
                client = _client;
                _client = null;
            }

            client?.Dispose();
        }

        /// <summary>Stops the session; returns the reader's failure, if it had one, for the caller to report.</summary>
        public async Task<Exception?> CloseAsync()
        {
            Cancellation.Cancel();
            Detach();

            try
            {
                await Reader.WaitAsync(TimeSpan.FromSeconds(5));
            }
            catch (TimeoutException)
            {
                // The reader notices the cancellation on its next read; nothing else to wait for.
                // The token source is left undisposed because that reader may still check it.
            }
            catch (Exception exception)
            {
                // The reader's failure is not the stop's: the source is going offline either way.
                return exception;
            }

            return null;
        }
    }

    private static HardwareSourceSnapshot CreateSource(string id, string name, string adapterName, string inputKind, HardwareSourceCapabilities capabilities)
    {
        return new HardwareSourceSnapshot(
            id,
            name,
            SourceState.Offline,
            adapterName,
            inputKind,
            null,
            capabilities,
            new HardwareSourceMetrics(id, SourceState.Offline, capabilities.MinimumSampleRateHz, Math.Min(capabilities.MaximumBandwidthHz, capabilities.MinimumSampleRateHz), null, 0, 0, 0, null, null, 0, false, null),
            null);
    }

    private HardwareSourceSnapshot GetSource(string sourceId)
    {
        // A request body can leave the id out, and a null key would throw a bare 500.
        if (string.IsNullOrWhiteSpace(sourceId))
        {
            throw new InvalidOperationException("A hardware source id is required.");
        }

        lock (_gate)
        {
            if (_sources.TryGetValue(sourceId, out var source))
            {
                return source;
            }
        }

        throw new InvalidOperationException($"Unknown hardware source '{sourceId}'.");
    }

    private static void ValidateRequest(HardwareSourceStartRequest request, HardwareSourceSnapshot source)
    {
        if (string.IsNullOrWhiteSpace(request.DecoderId))
        {
            throw new InvalidOperationException("A decoder owner is required before starting a hardware source.");
        }

        // Written as "not inside" so NaN, which fails every comparison, is refused too.
        if (!(request.SampleRateHz >= source.Capabilities.MinimumSampleRateHz && request.SampleRateHz <= source.Capabilities.MaximumSampleRateHz))
        {
            throw new InvalidOperationException($"Sample rate {request.SampleRateHz} Hz is outside {source.Name} capabilities.");
        }

        // The RTL2832U can't sample between 300 kS/s and 900 kS/s; rtl_tcp would refuse the
        // rate and the dongle would keep its old one.
        if (source.Id == RtlTcpSourceId && request.SampleRateHz is > RtlSampleRateGapStartHz and <= RtlSampleRateGapEndHz)
        {
            throw new InvalidOperationException($"Sample rate {request.SampleRateHz} Hz is in the RTL-SDR's unsupported range (300,001-900,000 Hz); use 225,001-300,000 Hz or above 900,000 Hz.");
        }

        if (!(request.BandwidthHz > 0 && request.BandwidthHz <= source.Capabilities.MaximumBandwidthHz))
        {
            throw new InvalidOperationException($"Bandwidth {request.BandwidthHz} Hz is outside {source.Name} capabilities.");
        }

        if (request.FrequencyMHz is { } frequency && !(frequency >= source.Capabilities.MinimumFrequencyMHz && frequency <= source.Capabilities.MaximumFrequencyMHz))
        {
            throw new InvalidOperationException($"Frequency {request.FrequencyMHz} MHz is outside {source.Name} tuning range.");
        }
    }

    private void SetSource(HardwareSourceSnapshot snapshot)
    {
        lock (_gate)
        {
            _sources[snapshot.Id] = snapshot;
        }

        SourceStateChanged?.Invoke(this, snapshot);
    }

    private void PersistSourceSettings()
    {
        if (_settingsStore is null)
        {
            return;
        }

        List<HardwareSourceSettings> sourceSettingsList;

        lock (_gate)
        {
            sourceSettingsList = _sources.Values.Select(s => new HardwareSourceSettings(
                s.Id,
                s.Metrics.TunedFrequencyMHz,
                s.Metrics.ConfiguredSampleRateHz,
                s.GainDb,
                s.GainDb is null,
                ParseEndpoint(s.Endpoint).Host,
                ParseEndpoint(s.Endpoint).Port
            )).ToList();
        }

        _settingsStore.UpdateSettings(current => current with { HardwareSources = sourceSettingsList });
    }

    private void AddDiagnostic(string sourceId, string severity, string code, string message)
    {
        var diagnostic = new HardwareSourceDiagnostic(
            $"hardware-source-diagnostic-{Interlocked.Increment(ref _diagnosticSequence)}",
            _clock.UtcNow,
            sourceId,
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

    private static string DiagnosticSeverityFor(string scenario)
    {
        return scenario == "failure" ? "Error" : scenario == "reconnect" ? "Info" : "Warning";
    }

    private static string DiagnosticCodeFor(string scenario)
    {
        return scenario switch
        {
            "buffer-drop" => "HARDWARE_SOURCE_BUFFER_DROP",
            "reconnect" => "HARDWARE_SOURCE_RECONNECTED",
            "clipping" => "HARDWARE_SOURCE_CLIPPING",
            "failure" => "HARDWARE_SOURCE_FAILED",
            _ => "HARDWARE_SOURCE_EVENT"
        };
    }
}
