using System.Diagnostics;
using System.Threading.Channels;
using AeroHub.Contracts;
using AeroHub.Core;

namespace AeroHub.Infrastructure;

/// <summary>
/// Saves aircraft tracks and positions on a background task, so a slow disk doesn't hold up
/// the track store's lock (and with it every receiver and the console). Writes queued while
/// one batch is being saved go out together in the next, in one transaction, with only the
/// newest track per aircraft. A single reader keeps every aircraft's writes in order.
/// </summary>
public sealed class TrackPersistenceWriter : IDisposable
{
    /// <summary>Past this many queued writes the caller waits for room: slower, but bounded.</summary>
    public const int MaximumQueuedWrites = 20_000;

    private const int MaximumBatch = 2_000;
    private static readonly TimeSpan DisposeTimeout = TimeSpan.FromSeconds(10);

    private readonly IRecordStore _recordStore;
    private readonly Channel<PendingWrite> _queue = Channel.CreateBounded<PendingWrite>(new BoundedChannelOptions(MaximumQueuedWrites)
    {
        SingleReader = true,
        FullMode = BoundedChannelFullMode.Wait,
    });
    private readonly Task _loop;

    public TrackPersistenceWriter(IRecordStore recordStore)
    {
        _recordStore = recordStore;
        _loop = Task.Run(WriteLoopAsync);
    }

    /// <summary>
    /// Queues a track (and its position, if it has one). Returns at once unless the disk has
    /// fallen <see cref="MaximumQueuedWrites"/> writes behind; then it waits for room, which
    /// keeps memory bounded and the writes in order.
    /// </summary>
    public void Enqueue(AircraftTrackSnapshot track, AircraftPositionSample? position)
    {
        var write = new PendingWrite(track, position, null);

        if (_queue.Writer.TryWrite(write))
        {
            return;
        }

        try
        {
            // The loop never takes the caller's locks, so waiting here can't deadlock.
            _queue.Writer.WriteAsync(write).AsTask().GetAwaiter().GetResult();
        }
        catch (ChannelClosedException)
        {
            // Shut down: nothing will drain the queue any more, so save it here. The store may
            // be closed already; the track is still live in memory, so don't fail the caller.
            try
            {
                _recordStore.SaveTrackBatch([track], position is null ? [] : [position]);
            }
            catch (Exception exception)
            {
                Trace.TraceError($"AeroHub could not save the track for {track.AircraftIdentifier} during shutdown: {exception.Message}");
            }
        }
    }

    /// <summary>
    /// Completes once everything queued before the call has been written. Fails with an
    /// <see cref="IOException"/> if a batch could not be saved since the previous flush.
    /// </summary>
    public Task FlushAsync()
    {
        var flushed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        // A full queue is drained by the loop; waiting for room keeps the flush in order.
        return _queue.Writer.TryWrite(new PendingWrite(null, null, flushed))
            ? flushed.Task
            : WriteFlushAsync(flushed);
    }

    private async Task WriteFlushAsync(TaskCompletionSource flushed)
    {
        try
        {
            await _queue.Writer.WriteAsync(new PendingWrite(null, null, flushed));
        }
        catch (ChannelClosedException)
        {
            // Shut down: the loop has saved (or is saving) everything; wait for it.
            await _loop.WaitAsync(DisposeTimeout).ConfigureAwait(false);
            return;
        }

        await flushed.Task.ConfigureAwait(false);
    }

    public void Dispose()
    {
        if (_queue.Writer.TryComplete())
        {
            try
            {
                if (!_loop.Wait(DisposeTimeout))
                {
                    // The store is closed next, so whatever is still queued will not be saved.
                    Trace.TraceError($"AeroHub stopped waiting for queued track saves after {DisposeTimeout.TotalSeconds:0} s; {_queue.Reader.Count} write(s) may be lost.");
                }
            }
            catch (AggregateException)
            {
                // The loop reports its own failures; shutdown carries on.
            }
        }
    }

    private async Task WriteLoopAsync()
    {
        var reader = _queue.Reader;
        var tracks = new Dictionary<string, AircraftTrackSnapshot>(StringComparer.OrdinalIgnoreCase);
        var positions = new List<AircraftPositionSample>();
        var flushes = new List<TaskCompletionSource>();
        string? failure = null; // the last failed save since the previous flush

        while (await reader.WaitToReadAsync().ConfigureAwait(false))
        {
            var taken = 0;

            while (taken < MaximumBatch && reader.TryRead(out var write))
            {
                taken++;

                if (write.Flushed is { } flush)
                {
                    flushes.Add(flush);
                    continue;
                }

                // Later writes for an aircraft replace earlier ones; positions are all kept.
                tracks[write.Track!.AircraftIdentifier] = write.Track;

                if (write.Position is { } position)
                {
                    positions.Add(position);
                }
            }

            if (tracks.Count > 0 || positions.Count > 0)
            {
                try
                {
                    _recordStore.SaveTrackBatch([.. tracks.Values], positions);
                }
                catch (Exception exception)
                {
                    // The tracks stay live in memory; only their saved copy is behind. Keep
                    // going so one bad batch (a locked or full disk) doesn't stop all saving.
                    Trace.TraceError($"AeroHub could not save {tracks.Count} aircraft track(s): {exception.Message}");
                    failure = exception.Message;
                }

                tracks.Clear();
                positions.Clear();
            }

            if (flushes.Count > 0)
            {
                foreach (var flush in flushes)
                {
                    if (failure is null)
                    {
                        flush.TrySetResult();
                    }
                    else
                    {
                        flush.TrySetException(new IOException($"Some aircraft tracks could not be saved: {failure}"));
                    }
                }

                flushes.Clear();
                failure = null;
            }
        }
    }

    private readonly record struct PendingWrite(AircraftTrackSnapshot? Track, AircraftPositionSample? Position, TaskCompletionSource? Flushed);
}
