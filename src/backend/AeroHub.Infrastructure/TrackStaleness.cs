using AeroHub.Core;

namespace AeroHub.Infrastructure;

/// <summary>Reads the operator's stale-track timeout, with a safe default and bounds.</summary>
internal static class TrackStaleness
{
    public const int DefaultMinutes = 15;
    private const int MinimumMinutes = 1;
    private const int MaximumMinutes = 24 * 60;

    // Prune expired entries from memory at most this often, so hot upsert paths stay cheap.
    public const int PruneEveryUpserts = 256;

    public static TimeSpan Resolve(ISettingsStore? settingsStore)
    {
        var minutes = settingsStore?.GetSettings().StaleTrackTimeoutMinutes ?? DefaultMinutes;
        return TimeSpan.FromMinutes(Math.Clamp(minutes, MinimumMinutes, MaximumMinutes));
    }
}
