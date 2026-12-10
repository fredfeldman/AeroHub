using System.Diagnostics;
using System.Threading.Channels;
using AeroHub.Contracts;
using AeroHub.Core;

namespace AeroHub.Infrastructure;

/// <summary>
/// Saves Remote ID observations on a background task, like <see cref="TrackPersistenceWriter"/>
/// does for tracks: a live feed or a large upload shouldn't commit one transaction per report
/// while holding the observation store's lock. Observations queued while one batch is being
/// saved go out together in the next, in one write.
/// </summary>
public sealed class RemoteIdObservationWriter : IDisposable
{
    /// <summary>Past this many queued observations the caller waits for room: slower, but bounded.</summary>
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

    public RemoteIdObservationWriter(IRecordStore recordStore)
    {
        _recordStore = recordStore;
        _loop = Task.Run(WriteLoopAsync);
    }

    /// <summary>Queues an observation. Returns at once unless the disk has fallen far behind.</summary>
    public void Enqueue(RemoteIdObservation observation)
    {
        var write = new PendingWrite(observation, null);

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
            // be closed already; the observation is still in memory, so don't fail the caller.
            try
            {
                _recordStore.SaveRemoteIdObservationBatch([observation]);
            }
            catch (Exception exception)
            {
                Trace.TraceError($"AeroHub could not save Remote ID observation {observation.Id} during shutdown: {exception.Message}");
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

        return _queue.Writer.TryWrite(new PendingWrite(null, flushed))
            ? flushed.Task
            : WriteFlushAsync(flushed);
    }

    private async Task WriteFlushAsync(TaskCompletionSource flushed)
    {
        try
        {
            await _queue.Writer.WriteAsync(new PendingWrite(null, flushed));
        }
        catch (ChannelClosedException)
        {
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
                    Trace.TraceError($"AeroHub stopped waiting for queued Remote ID observation saves after {DisposeTimeout.TotalSeconds:0} s; {_queue.Reader.Count} may be lost.");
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
        var observations = new List<RemoteIdObservation>();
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

                observations.Add(write.Observation!);
            }

            if (observations.Count > 0)
            {
                try
                {
                    _recordStore.SaveRemoteIdObservationBatch(observations);
                }
                catch (Exception exception)
                {
                    // The observations stay in memory; only their saved copy is behind. Keep
                    // going so one bad batch (a locked or full disk) doesn't stop all saving.
                    Trace.TraceError($"AeroHub could not save {observations.Count} Remote ID observation(s): {exception.Message}");
                    failure = exception.Message;
                }

                observations.Clear();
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
                        flush.TrySetException(new IOException($"Some Remote ID observations could not be saved: {failure}"));
                    }
                }

                flushes.Clear();
                failure = null;
            }
        }
    }

    private readonly record struct PendingWrite(RemoteIdObservation? Observation, TaskCompletionSource? Flushed);
}
