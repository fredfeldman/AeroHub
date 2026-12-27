using AeroHub.Contracts;
using AeroHub.Api.Hubs;
using AeroHub.Api.Security;
using AeroHub.Api.Services;
using AeroHub.Core;
using AeroHub.Decoders.Acars;
using AeroHub.Infrastructure;
using AeroHub.Infrastructure.Alerts;
using AeroHub.Infrastructure.Imports;
using Microsoft.AspNetCore.Http.Features;
using System.Text.Json.Serialization;

var builder = WebApplication.CreateBuilder(new WebApplicationOptions
{
    Args = args,
    ContentRootPath = AeroHubContentRoot.Resolve(),
});
var startedAtUtc = DateTimeOffset.UtcNow;

builder.Services.AddEndpointsApiExplorer();
builder.Services.AddSwaggerGen();
// Null-valued properties are omitted so the frontend's optional (`?:`) fields arrive as
// undefined rather than null, matching the TypeScript types and their `=== undefined` checks.
builder.Services.ConfigureHttpJsonOptions(options =>
{
    options.SerializerOptions.Converters.Add(new JsonStringEnumConverter());
    options.SerializerOptions.DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull;
});
builder.Services.AddSignalR()
    .AddJsonProtocol(options =>
    {
        options.PayloadSerializerOptions.Converters.Add(new JsonStringEnumConverter());
        options.PayloadSerializerOptions.DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull;
    });
builder.Services.AddSingleton<IClock, SystemClock>();
// Resolved lazily from IConfiguration so tests (and operators) can point Storage:DataDirectory elsewhere.
builder.Services.AddSingleton(services => AeroHubDataDirectory.Resolve(
    services.GetRequiredService<IConfiguration>(),
    services.GetRequiredService<ILoggerFactory>().CreateLogger<AeroHubDataDirectory>()));
builder.Services.AddSingleton<ISettingsStore>(services => new JsonSettingsStore(services.GetRequiredService<AeroHubDataDirectory>().Path));
builder.Services.AddSingleton<IRecordStore>(services => new SqliteRecordStore(Path.Combine(services.GetRequiredService<AeroHubDataDirectory>().Path, "aerohub.db")));
builder.Services.AddSingleton<IMessageSequence, MessageSequence>();
builder.Services.AddSingleton<IMessageBus, InMemoryMessageBus>();
builder.Services.AddSingleton<IAcarsMessageParser, AcarsMessageParser>();
builder.Services.AddSingleton<IFixtureReplayService, FixtureReplayService>();
builder.Services.AddSingleton<IAircraftTrackStore, InMemoryAircraftTrackStore>();
builder.Services.AddSingleton<IAircraftAlertMonitor, AircraftAlertMonitor>();
builder.Services.AddSingleton<IRemoteIdObservationStore>(serviceProvider =>
    new InMemoryRemoteIdObservationStore(serviceProvider.GetRequiredService<IRecordStore>()));
builder.Services.AddHttpClient("droneaware-remote-id-snapshot", client => client.Timeout = TimeSpan.FromSeconds(10))
    .ConfigurePrimaryHttpMessageHandler(() => DroneAwareLanHttpHandlerFactory.Create());
builder.Services.AddHttpClient("droneaware-remote-id-events", client => client.Timeout = Timeout.InfiniteTimeSpan)
    .ConfigurePrimaryHttpMessageHandler(() => DroneAwareLanHttpHandlerFactory.Create());
builder.Services.AddSingleton<IRemoteIdFeedManager, DroneAwareRemoteIdFeedManager>();
builder.Services.AddHttpClient(StratoTraceSondeFeedManager.SnapshotClientName, client => client.Timeout = TimeSpan.FromSeconds(10))
    .ConfigurePrimaryHttpMessageHandler(() => DroneAwareLanHttpHandlerFactory.Create(allowLoopback: true));
builder.Services.AddHttpClient(StratoTraceSondeFeedManager.EventsClientName, client => client.Timeout = Timeout.InfiniteTimeSpan)
    .ConfigurePrimaryHttpMessageHandler(() => DroneAwareLanHttpHandlerFactory.Create(allowLoopback: true));
builder.Services.AddSingleton<ISondeFeedManager, StratoTraceSondeFeedManager>();
builder.Services.AddSingleton<IAircraftRegistryLookup, AircraftRegistryLookup>();
builder.Services.AddSingleton<ISondeTrackStore, InMemorySondeTrackStore>();
builder.Services.AddSingleton<INavaidService, StaticNavaidService>();
builder.Services.AddHttpClient("planespotters", client =>
{
    client.Timeout = TimeSpan.FromSeconds(5);
    // Say honestly what is asking rather than posing as a browser from their own site.
    var version = typeof(Program).Assembly.GetName().Version?.ToString(3) ?? "1.0.0";
    client.DefaultRequestHeaders.UserAgent.Add(new System.Net.Http.Headers.ProductInfoHeaderValue("AeroHub", version));
    client.DefaultRequestHeaders.Accept.ParseAdd("application/json");
});
builder.Services.AddSingleton<IAircraftPhotoLookup, PlanespottersPhotoLookup>();
builder.Services.AddSingleton<IImportManager, FileNdjsonImportManager>();
builder.Services.AddSingleton<ILiveDecoderInput, LiveDecoderInput>();
builder.Services.AddSingleton<ISyntheticRfStreamService, SyntheticRfStreamService>();
builder.Services.AddSingleton<IExternalDecoderProcessManager, ExternalDecoderProcessManager>();
builder.Services.AddSingleton<IHardwareSourceManager, HardwareSourceManager>();
builder.Services.AddHttpClient("dump1090", client => client.Timeout = TimeSpan.FromSeconds(5));
builder.Services.AddSingleton<IDump1090NetworkImportManager, Dump1090NetworkImportManager>();
builder.Services.AddSingleton<IFeederManager, FeederManager>();
builder.Services.AddSingleton<IWefaxReplayService, SyntheticWefaxReplayService>();
builder.Services.AddHostedService<SignalRMessageBroadcaster>();
builder.Services.AddHostedService<StorageRetentionService>();
builder.Services.AddCors(options =>
{
    options.AddDefaultPolicy(policy =>
    {
        policy.AllowAnyHeader()
            .AllowAnyMethod()
            .AllowCredentials()
            .SetIsOriginAllowed(LocalOriginPolicy.IsAllowedOrigin);
    });
});

var app = builder.Build();

if (app.Environment.IsDevelopment())
{
    app.UseSwagger();
    app.UseSwaggerUI();
}

app.UseLocalOriginPolicy();
app.UseCors();
app.UseOperatorErrors();
app.UseDefaultFiles();
app.UseStaticFiles();

app.MapGet("/api/health", (IHostEnvironment environment) =>
    new HealthStatus(
        "AeroHub.Api",
        typeof(Program).Assembly.GetName().Version?.ToString() ?? "0.0.0",
        environment.EnvironmentName,
        startedAtUtc,
        DateTimeOffset.UtcNow,
        [
            "native-decoder-shell",
            "decoded-data-import-shell",
            "health-api",
            "message-bus",
            "fixture-replay",
            "signalr-events",
            "ndjson-import",
            "synthetic-rf-stream",
            "adsb-track-import",
            "droneaware-remote-id-feed",
            "remote-id-observation-persistence",
            "external-decoder-supervision",
            "wefax-synthetic-replay",
            "jsonl-record-store",
            "hardware-sources",
            "rtl-tcp-source",
            "radiosonde-track-import",
            "stratotrace-sonde-feed",
            "navaids-catalog",
            "sbs-feeder",
            "external-decoder-processes",
            "import-file-upload",
            "live-decoder-input",
            "aircraft-emergency-alerts",
            "decoder-settings-persistence"
        ]))
.WithName("GetHealth")
.WithOpenApi();

app.MapGet("/api/diagnostics/operator", (IHostEnvironment environment, IImportManager importManager, ISyntheticRfStreamService syntheticRfStreamService, IRecordStore recordStore) =>
{
    var importStates = importManager.GetImports();
    var streamMetrics = syntheticRfStreamService.GetMetrics();
    var storageSnapshot = recordStore.GetSnapshot(DateTimeOffset.UtcNow);
    var warnings = importManager.GetDiagnostics(8)
        .Select(diagnostic => diagnostic.Code)
        .Distinct(StringComparer.OrdinalIgnoreCase)
        .Take(8)
        .ToArray();
    var activeImports = importStates.Count(import => import.State is SourceState.Online or SourceState.Starting);
    var systemHealth = activeImports == 0 && warnings.Length == 0 && streamMetrics.QueueDepth <= 10 ? "Healthy" : "Degraded";

    return new OperatorDiagnosticsSnapshot(
        "AeroHub.Api",
        typeof(Program).Assembly.GetName().Version?.ToString() ?? "0.0.0",
        environment.EnvironmentName,
        startedAtUtc,
        DateTimeOffset.UtcNow,
        1,
        activeImports,
        streamMetrics.QueueDepth,
        warnings.Length,
        systemHealth,
        storageSnapshot.BytesUsed,
        warnings);
})
.WithName("GetOperatorDiagnostics")
.WithOpenApi();

app.MapGet("/api/messages/recent", (IMessageBus messageBus, int limit = 50) =>
    messageBus.GetRecent(limit))
.WithName("GetRecentMessages")
.WithOpenApi();

app.MapGet("/api/sources", (ISettingsStore settingsStore) =>
    settingsStore.GetSettings().FrequencyProfiles.Select(profile => new SignalSourceSnapshot(
        profile.Id,
        profile.Name,
        SourceState.Offline,
        "LocalFrequencyProfile",
        profile.FrequencyMHz,
        profile.Tags)))
.WithName("GetSources")
.WithOpenApi();

app.MapGet("/api/settings", (ISettingsStore settingsStore) =>
    settingsStore.GetSettings())
.WithName("GetSettings")
.WithOpenApi();

app.MapPut("/api/settings", (DecoderSettings request, ISettingsStore settingsStore) =>
    settingsStore.UpdateSettings(request))
.WithName("UpdateSettings")
.WithOpenApi();

app.MapGet("/api/imports", (IImportManager importManager) =>
    importManager.GetImports())
.WithName("GetImports")
.WithOpenApi();

app.MapGet("/api/imports/diagnostics", (IImportManager importManager, int limit = 50) =>
    importManager.GetDiagnostics(limit))
.WithName("GetImportDiagnostics")
.WithOpenApi();

app.MapGet("/api/aircraft", (IAircraftTrackStore aircraftTrackStore) =>
    aircraftTrackStore.GetCurrentTracks())
.WithName("GetAircraftTracks")
.WithOpenApi();

app.MapGet("/api/alerts", (IAircraftAlertMonitor alertMonitor) =>
    alertMonitor.GetAlerts())
.WithName("GetAircraftAlerts")
.WithOpenApi();

app.MapGet("/api/remote-id/observations", (IRemoteIdObservationStore observationStore, int limit = 100) =>
    observationStore.GetRecent(limit))
.WithName("GetRemoteIdObservations")
.WithOpenApi();

app.MapGet("/api/remote-id/feed", (IRemoteIdFeedManager feedManager) => feedManager.GetStatus())
.WithName("GetRemoteIdFeedStatus")
.WithOpenApi();

app.MapGet("/api/remote-id/feed/diagnostics", (IRemoteIdFeedManager feedManager, int limit = 50) => feedManager.GetDiagnostics(limit))
.WithName("GetRemoteIdFeedDiagnostics")
.WithOpenApi();

// A bad address or path is an InvalidOperationException, which UseOperatorErrors returns as a 400.
app.MapPost("/api/remote-id/feed/connect", async (RemoteIdFeedConnectRequest request, IRemoteIdFeedManager feedManager, CancellationToken cancellationToken) =>
    await feedManager.ConnectAsync(request, cancellationToken))
.WithName("ConnectRemoteIdFeed")
.WithOpenApi();

app.MapPost("/api/remote-id/feed/disconnect", async (IRemoteIdFeedManager feedManager, CancellationToken cancellationToken) =>
    await feedManager.DisconnectAsync(cancellationToken))
.WithName("DisconnectRemoteIdFeed")
.WithOpenApi();

app.MapGet("/api/sondes/feed", (ISondeFeedManager feedManager) => feedManager.GetStatus())
.WithName("GetSondeFeedStatus")
.WithOpenApi();

app.MapGet("/api/sondes/feed/diagnostics", (ISondeFeedManager feedManager, int limit = 50) => feedManager.GetDiagnostics(limit))
.WithName("GetSondeFeedDiagnostics")
.WithOpenApi();

// A bad address is an InvalidOperationException, which UseOperatorErrors returns as a 400.
app.MapPost("/api/sondes/feed/connect", async (SondeFeedConnectRequest request, ISondeFeedManager feedManager, CancellationToken cancellationToken) =>
    await feedManager.ConnectAsync(request, cancellationToken))
.WithName("ConnectSondeFeed")
.WithOpenApi();

app.MapPost("/api/sondes/feed/disconnect", async (ISondeFeedManager feedManager, CancellationToken cancellationToken) =>
    await feedManager.DisconnectAsync(cancellationToken))
.WithName("DisconnectSondeFeed")
.WithOpenApi();

app.MapGet("/api/aircraft/{aircraftIdentifier}/history", async (string aircraftIdentifier, IRecordStore recordStore, IAircraftTrackStore aircraftTrackStore, CancellationToken cancellationToken, int limit = 300) =>
{
    // Positions are saved in the background; include the ones still queued, but don't keep the
    // console waiting on a long backlog: past the timeout, return what is already saved.
    await TrackFlush.TryAsync(aircraftTrackStore, TrackFlush.HistoryTimeout, cancellationToken);
    return recordStore.GetPositionHistory(aircraftIdentifier, limit);
})
.WithName("GetAircraftPositionHistory")
.WithOpenApi();

app.MapGet("/api/aircraft/{aircraftIdentifier}/photo", async (string aircraftIdentifier, IAircraftPhotoLookup photoLookup, CancellationToken cancellationToken) =>
{
    // Only ICAO 24-bit hex addresses are sent to planespotters; Remote ID serials,
    // sonde/navaid ids and anything else never leave the machine.
    if (!PlanespottersPhotoLookup.IsIcaoHexAddress(aircraftIdentifier))
    {
        return Results.NotFound();
    }

    var photo = await photoLookup.GetPhotoAsync(aircraftIdentifier, cancellationToken);
    return photo is null ? Results.NotFound() : Results.Ok(photo);
})
.WithName("GetAircraftPhoto")
.WithOpenApi();

app.MapGet("/api/sondes", (ISondeTrackStore sondeTrackStore) =>
    sondeTrackStore.GetCurrentTracks())
.WithName("GetSondeTracks")
.WithOpenApi();

app.MapGet("/api/sondes/{serial}/history", (string serial, IRecordStore recordStore, int limit = 300) =>
    recordStore.GetSondePositionHistory(serial, limit))
.WithName("GetSondePositionHistory")
.WithOpenApi();

app.MapGet("/api/navaids", (INavaidService navaidService, double? maxDistanceMiles = 200) =>
    navaidService.GetNavaids(maxDistanceMiles))
.WithName("GetNavaids")
.WithOpenApi();

app.MapGet("/api/feeders", (IFeederManager feederManager) =>
    feederManager.GetFeeders())
.WithName("GetFeeders")
.WithOpenApi();

app.MapGet("/api/feeders/diagnostics", (IFeederManager feederManager, int limit = 50) =>
    feederManager.GetDiagnostics(limit))
.WithName("GetFeederDiagnostics")
.WithOpenApi();

app.MapPost("/api/feeders/start", async (FeederStartRequest request, IFeederManager feederManager, CancellationToken cancellationToken) =>
    await feederManager.StartFeederAsync(request, cancellationToken))
.WithName("StartFeeder")
.WithOpenApi();

app.MapPost("/api/feeders/{feederId}/stop", async (string feederId, IFeederManager feederManager, CancellationToken cancellationToken) =>
    await feederManager.StopFeederAsync(feederId, cancellationToken))
.WithName("StopFeeder")
.WithOpenApi();

app.MapPost("/api/feeders/{feederId}/test", async (string feederId, IFeederManager feederManager, CancellationToken cancellationToken) =>
    await feederManager.SendTestFrameAsync(feederId, cancellationToken))
.WithName("SendFeederTestFrame")
.WithOpenApi();

app.MapGet("/api/external-decoders", (IExternalDecoderProcessManager processManager) =>
    processManager.GetProcesses())
.WithName("GetExternalDecoders")
.WithOpenApi();

app.MapGet("/api/external-decoders/diagnostics", (IExternalDecoderProcessManager processManager, int limit = 50) =>
    processManager.GetDiagnostics(limit))
.WithName("GetExternalDecoderDiagnostics")
.WithOpenApi();

app.MapPost("/api/external-decoders/{processId}/simulate/{scenario}", async (string processId, string scenario, IExternalDecoderProcessManager processManager, CancellationToken cancellationToken) =>
    await processManager.SimulateAsync(processId, scenario, cancellationToken))
.WithName("SimulateExternalDecoder")
.WithOpenApi();

app.MapPost("/api/external-decoders/{processId}/start", async (string processId, ExternalDecoderStartRequest? request, IExternalDecoderProcessManager processManager, CancellationToken cancellationToken) =>
    await processManager.StartAsync(processId, request ?? new ExternalDecoderStartRequest(), cancellationToken))
.WithName("StartExternalDecoder")
.WithOpenApi();

app.MapPost("/api/external-decoders/{processId}/stop", async (string processId, IExternalDecoderProcessManager processManager, CancellationToken cancellationToken) =>
    await processManager.StopAsync(processId, cancellationToken))
.WithName("StopExternalDecoder")
.WithOpenApi();

app.MapPost("/api/imports/{importId}/start", async (string importId, IImportManager importManager, CancellationToken cancellationToken) =>
    await importManager.StartImportAsync(importId, cancellationToken))
.WithName("StartImport")
.WithOpenApi();

// The request body is the raw NDJSON file (the browser sends the File object as-is), so a
// large file streams straight into the import instead of being buffered as a form upload.
app.MapPost("/api/imports/{importId}/upload", async (HttpContext context, string importId, string? fileName, IImportManager importManager, CancellationToken cancellationToken) =>
{
    var sizeLimit = context.Features.Get<IHttpMaxRequestBodySizeFeature>();

    if (sizeLimit is { IsReadOnly: false })
    {
        sizeLimit.MaxRequestBodySize = ImportRules.MaximumUploadBytes;
    }

    if (UploadLimits.Check(context.Request.ContentLength) is { } refused)
    {
        return refused;
    }

    return Results.Ok(await importManager.ImportFileAsync(importId, context.Request.Body, fileName ?? "file", cancellationToken));
})
.WithName("UploadImport")
.WithOpenApi();

// For other programs on this computer that decode ACARS, VDL2 or HFDL: they post what they
// heard every few seconds.
app.MapPost("/api/live/decoders", async (LiveDecoderBatch batch, ILiveDecoderInput liveDecoderInput, CancellationToken cancellationToken) =>
    await liveDecoderInput.AcceptAsync(batch, cancellationToken))
.WithName("AcceptLiveDecoderBatch")
.WithOpenApi();

app.MapGet("/api/imports/dump1090/status", (IDump1090NetworkImportManager dump1090ImportManager) =>
    dump1090ImportManager.GetStatus())
.WithName("GetDump1090Status")
.WithOpenApi();

app.MapGet("/api/imports/dump1090/diagnostics", (IDump1090NetworkImportManager dump1090ImportManager, int limit = 50) =>
    dump1090ImportManager.GetDiagnostics(limit))
.WithName("GetDump1090Diagnostics")
.WithOpenApi();

app.MapPost("/api/imports/dump1090/connect", async (Dump1090ConnectionRequest request, IDump1090NetworkImportManager dump1090ImportManager, CancellationToken cancellationToken) =>
    await dump1090ImportManager.ConnectAsync(request, cancellationToken))
.WithName("ConnectDump1090")
.WithOpenApi();

app.MapPost("/api/imports/dump1090/disconnect", async (IDump1090NetworkImportManager dump1090ImportManager, CancellationToken cancellationToken) =>
    await dump1090ImportManager.DisconnectAsync(cancellationToken))
.WithName("DisconnectDump1090")
.WithOpenApi();

app.MapGet("/api/decoders", () => new DecoderStateSnapshot[]
{
    new(
        "acars-message-core",
        "ACARS message core",
        SourceState.Offline,
        [AviationMessageKind.Acars],
        false)
})
.WithName("GetDecoders")
.WithOpenApi();

app.MapPost("/api/fixtures/replay/acars", async (IFixtureReplayService fixtureReplay, CancellationToken cancellationToken) =>
    await fixtureReplay.ReplayAcarsAsync(cancellationToken))
.WithName("ReplayAcarsFixture")
.WithOpenApi();

app.MapGet("/api/streams/synthetic/metrics", (ISyntheticRfStreamService syntheticRfStreamService) =>
    syntheticRfStreamService.GetMetrics())
.WithName("GetSyntheticStreamMetrics")
.WithOpenApi();

app.MapPost("/api/streams/synthetic/replay", async (ISyntheticRfStreamService syntheticRfStreamService, int speedMultiplier = 1, CancellationToken cancellationToken = default) =>
    await syntheticRfStreamService.ReplayAsync(speedMultiplier, cancellationToken))
.WithName("ReplaySyntheticStream")
.WithOpenApi();

app.MapGet("/api/wefax/state", (IWefaxReplayService wefaxReplayService) =>
    wefaxReplayService.GetState())
.WithName("GetWefaxState")
.WithOpenApi();

app.MapPost("/api/wefax/replay", async (IWefaxReplayService wefaxReplayService, int lineCount = 80, bool partial = false, CancellationToken cancellationToken = default) =>
    await wefaxReplayService.ReplayAsync(lineCount, partial, cancellationToken))
.WithName("ReplayWefax")
.WithOpenApi();

app.MapPost("/api/wefax/controls", (IWefaxReplayService wefaxReplayService, bool isInverted = false, double slantCorrection = 0) =>
    wefaxReplayService.SetControls(isInverted, slantCorrection))
.WithName("SetWefaxControls")
.WithOpenApi();

app.MapGet("/api/storage", (IRecordStore recordStore, IClock clock) =>
    recordStore.GetSnapshot(clock.UtcNow))
.WithName("GetStorageSnapshot")
.WithOpenApi();

app.MapPost("/api/storage/retention/apply", (IRecordStore recordStore, IRemoteIdObservationStore observationStore, IAircraftTrackStore aircraftTrackStore, IClock clock, int messageDays = 30, int trackDays = 30, int diagnosticDays = 14) =>
{
    var now = clock.UtcNow;
    return StorageRetentionService.Apply(recordStore, aircraftTrackStore, observationStore, new StorageRetentionPolicy(messageDays, trackDays, diagnosticDays), now);
})
.WithName("ApplyStorageRetention")
.WithOpenApi();

app.MapPost("/api/storage/export", async (IRecordStore recordStore, IAircraftTrackStore aircraftTrackStore, IRemoteIdObservationStore observationStore, IClock clock, CancellationToken cancellationToken, string exportName = "manual-snapshot") =>
{
    await TrackFlush.TryAsync(aircraftTrackStore, TrackFlush.ExportTimeout, cancellationToken);
    await TrackFlush.TryAsync(observationStore, TrackFlush.ExportTimeout, cancellationToken);
    return recordStore.ExportSnapshot(exportName, clock.UtcNow);
})
.WithName("ExportStorageSnapshot")
.WithOpenApi();

app.MapGet("/api/hardware-sources", (IHardwareSourceManager hardwareSourceManager) =>
    hardwareSourceManager.GetSources())
.WithName("GetHardwareSources")
.WithOpenApi();

app.MapGet("/api/hardware-sources/diagnostics", (IHardwareSourceManager hardwareSourceManager, int limit = 50) =>
    hardwareSourceManager.GetDiagnostics(limit))
.WithName("GetHardwareSourceDiagnostics")
.WithOpenApi();

app.MapPost("/api/hardware-sources/start", async (HardwareSourceStartRequest request, IHardwareSourceManager hardwareSourceManager, CancellationToken cancellationToken) =>
    await hardwareSourceManager.StartAsync(request, cancellationToken))
.WithName("StartHardwareSource")
.WithOpenApi();

app.MapPost("/api/hardware-sources/{sourceId}/stop", async (string sourceId, IHardwareSourceManager hardwareSourceManager, CancellationToken cancellationToken) =>
    await hardwareSourceManager.StopAsync(sourceId, cancellationToken))
.WithName("StopHardwareSource")
.WithOpenApi();

app.MapPost("/api/hardware-sources/{sourceId}/simulate/{scenario}", async (string sourceId, string scenario, IHardwareSourceManager hardwareSourceManager, CancellationToken cancellationToken) =>
    await hardwareSourceManager.SimulateAsync(sourceId, scenario, cancellationToken))
.WithName("SimulateHardwareSource")
.WithOpenApi();

app.MapHub<AeroHubHub>("/hubs/aerohub");

// Unknown API/hub routes must 404 rather than fall through to the SPA's index.html.
app.MapFallback("/api/{**path}", () => Results.NotFound());
app.MapFallback("/hubs/{**path}", () => Results.NotFound());
app.MapFallbackToFile("index.html");

app.Run();

public partial class Program;
