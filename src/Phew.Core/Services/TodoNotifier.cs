namespace Phew.Core.Services;

/// <summary>
/// Thread-safe in-memory notification service for real-time synchronization of family
/// to-do lists across active Blazor Server circuits within the server process.
/// </summary>
public sealed class TodoNotifier
{
    public const int MaxTrackedArchiveEpochs = 1024;

    private long _version;
    private long _restoreGeneration;
    private readonly object _archiveEpochLock = new();
    private readonly Dictionary<int, (LinkedListNode<int> Node, long Epoch)> _listArchiveEpochs = new();
    private readonly LinkedList<int> _listArchiveOrder = new();
    private long _evictedArchiveEpochFloor;

    /// <summary>
    /// Monotonically increasing version number incremented after every persisted to-do change.
    /// </summary>
    public long Version => Interlocked.Read(ref _version);

    /// <summary>
    /// Monotonically increasing generation counter incremented after every committed backup restore.
    /// Used to invalidate pre-restore Undo snapshots and pending identifiers safely.
    /// </summary>
    public long RestoreGeneration => Interlocked.Read(ref _restoreGeneration);

    /// <summary>
    /// Raised after a to-do list or task change has been persisted to SQLite.
    /// The argument is the updated <see cref="Version"/>.
    /// </summary>
    public event Action<long>? OnChanged;

    /// <summary>
    /// Returns the current archive-transition epoch for the specified list.
    /// Incremented when that list is archived so Undo snapshots cannot survive an archive/restore cycle.
    /// </summary>
    public long GetListArchiveEpoch(int listId)
    {
        lock (_archiveEpochLock)
        {
            return _listArchiveEpochs.TryGetValue(listId, out var entry)
                ? entry.Epoch
                : _evictedArchiveEpochFloor;
        }
    }

    /// <summary>
    /// Increments the archive-transition epoch for the specified list (bounded FIFO cache).
    /// </summary>
    public long IncrementListArchiveEpoch(int listId)
    {
        if (listId <= 0)
        {
            return 0;
        }

        lock (_archiveEpochLock)
        {
            if (_listArchiveEpochs.TryGetValue(listId, out var existing))
            {
                var nextEpoch = existing.Epoch + 1;
                _listArchiveEpochs[listId] = (existing.Node, nextEpoch);
                return nextEpoch;
            }

            while (_listArchiveEpochs.Count >= MaxTrackedArchiveEpochs)
            {
                var oldest = _listArchiveOrder.First!;
                _listArchiveOrder.RemoveFirst();
                if (_listArchiveEpochs.Remove(oldest.Value, out var evicted))
                {
                    _evictedArchiveEpochFloor = Math.Max(_evictedArchiveEpochFloor, evicted.Epoch);
                }
            }

            var initialEpoch = _evictedArchiveEpochFloor + 1;
            var node = _listArchiveOrder.AddLast(listId);
            _listArchiveEpochs[listId] = (node, initialEpoch);
            return initialEpoch;
        }
    }

    /// <summary>
    /// Updates restore generation, archive epochs, and version atomically without invoking subscribers.
    /// Call <see cref="PublishChanged"/> after releasing write locks to notify external subscribers.
    /// </summary>
    public long RecordRestoredState()
    {
        lock (_archiveEpochLock)
        {
            _listArchiveEpochs.Clear();
            _listArchiveOrder.Clear();
            _evictedArchiveEpochFloor = 0;
        }

        Interlocked.Increment(ref _restoreGeneration);
        return Interlocked.Increment(ref _version);
    }

    /// <summary>
    /// Increments the restore generation counter as well as the version counter and notifies all active subscribers.
    /// </summary>
    public long NotifyRestored(Action<Exception>? onSubscriberError = null)
    {
        var newVersion = RecordRestoredState();
        PublishChanged(newVersion, onSubscriberError);
        return newVersion;
    }

    /// <summary>
    /// Increments the version counter and notifies all active subscribers safely.
    /// </summary>
    public long NotifyChanged(Action<Exception>? onSubscriberError = null)
    {
        var newVersion = Interlocked.Increment(ref _version);
        PublishChanged(newVersion, onSubscriberError);
        return newVersion;
    }

    /// <summary>
    /// Invokes <see cref="OnChanged"/> subscribers for an already-recorded version with per-subscriber exception isolation.
    /// </summary>
    public void PublishChanged(long version, Action<Exception>? onSubscriberError = null)
    {
        var handlers = OnChanged;
        if (handlers != null)
        {
            foreach (var handler in handlers.GetInvocationList().Cast<Action<long>>())
            {
                try
                {
                    handler(version);
                }
                catch (ObjectDisposedException)
                {
                    // Ignore if a subscriber circuit is currently disposing.
                }
                catch (Exception ex)
                {
                    System.Diagnostics.Trace.TraceWarning($"TodoNotifier subscriber failed: {ex}");
                    onSubscriberError?.Invoke(ex);
                }
            }
        }
    }
}
