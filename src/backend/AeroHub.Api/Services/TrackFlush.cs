using System.Diagnostics;
using AeroHub.Core;

namespace AeroHub.Api.Services;

/// <summary>
/// Waits, for a bounded time, for tracks still queued for saving, before a read that goes to
/// the record store directly. A long backlog or a failed save doesn't fail the request: it
/// returns what is already saved.
/// </summary>
public static class TrackFlush
{
    public static readonly TimeSpan HistoryTimeout = TimeSpan.FromSeconds(3);

    public static readonly TimeSpan ExportTimeout = TimeSpan.FromSeconds(30);

    /// <summary>True when everything queued before the call was saved in time.</summary>
    public static async Task<bool> TryAsync(IAircraftTrackStore trackStore, TimeSpan timeout, CancellationToken cancellationToken)
    {
        try
        {
            await trackStore.FlushAsync().WaitAsync(timeout, cancellationToken);
            return true;
        }
        catch (TimeoutException)
        {
            Trace.TraceWarning($"AeroHub read saved tracks before the save queue had caught up (waited {timeout.TotalSeconds:0} s).");
            return false;
        }
        catch (IOException exception)
        {
            Trace.TraceWarning($"AeroHub read saved tracks after a failed save: {exception.Message}");
            return false;
        }
    }
}
