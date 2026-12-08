using AeroHub.Contracts;
using AeroHub.Core;
using AeroHub.Infrastructure;

namespace AeroHub.Api.Services;

/// <summary>
/// Applies the storage retention policy at startup and then on a fixed interval, so the
/// SQLite store doesn't grow forever when nobody presses "Apply retention" in the UI.
/// Configured under <c>Storage:Retention</c> (MessageDays, TrackDays, DiagnosticDays,
/// IntervalHours, Enabled).
/// </summary>
public sealed class StorageRetentionService(
    IRecordStore recordStore,
    IAircraftTrackStore aircraftTrackStore,
    IRemoteIdObservationStore observationStore,
    IClock clock,
    IConfiguration configuration,
    ILogger<StorageRetentionService> logger) : BackgroundService
{
    public const int DefaultMessageDays = 30;
    public const int DefaultTrackDays = 30;
    public const int DefaultDiagnosticDays = 14;
    public const int DefaultIntervalHours = 6;

    /// <summary>
    /// Applies <paramref name="policy"/> to the record store, then drops the same expired
    /// tracks and Remote ID observations from the live lists, so the console and the HTTP
    /// endpoints don't keep showing what storage just deleted. Used by the scheduled run and
    /// the manual endpoint alike.
    /// </summary>
    public static StorageRetentionResult Apply(
        IRecordStore recordStore,
        IAircraftTrackStore aircraftTrackStore,
        IRemoteIdObservationStore observationStore,
        StorageRetentionPolicy policy,
        DateTimeOffset utcNow)
    {
        var result = recordStore.ApplyRetention(policy, utcNow);
        var trackCutoff = StorageRules.RetentionCutoff(utcNow, policy.TrackRetentionDays);
        aircraftTrackStore.PruneOlderThan(trackCutoff);
        observationStore.PruneOlderThan(trackCutoff);
        return result;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var section = configuration.GetSection("Storage:Retention");

        if (!section.GetValue("Enabled", true))
        {
            logger.LogInformation("Scheduled storage retention is disabled.");
            return;
        }

        var policy = new StorageRetentionPolicy(
            section.GetValue("MessageDays", DefaultMessageDays),
            section.GetValue("TrackDays", DefaultTrackDays),
            section.GetValue("DiagnosticDays", DefaultDiagnosticDays));
        var interval = TimeSpan.FromHours(Math.Clamp(section.GetValue("IntervalHours", DefaultIntervalHours), 1, 24 * 7));

        // Let startup finish before touching the store.
        await Task.Yield();

        using var timer = new PeriodicTimer(interval);

        do
        {
            try
            {
                var result = Apply(recordStore, aircraftTrackStore, observationStore, policy, clock.UtcNow);
                logger.LogInformation(
                    "Storage retention removed {Messages} messages, {Tracks} tracks and {Diagnostics} diagnostics.",
                    result.MessagesRemoved,
                    result.TracksRemoved,
                    result.DiagnosticsRemoved);
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                logger.LogWarning(exception, "Scheduled storage retention failed; it will retry in {Interval}.", interval);
            }
        }
        while (await timer.WaitForNextTickAsync(stoppingToken).ConfigureAwait(false));
    }
}
