namespace Phew.Core.Services;

/// <summary>
/// Thread-safe in-memory notification service for real-time synchronization of family
/// to-do lists across active Blazor Server circuits within the server process.
/// </summary>
public sealed class TodoNotifier
{
    private long _version;
    private long _restoreGeneration;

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
    /// Increments the restore generation counter as well as the version counter and notifies all active subscribers.
    /// </summary>
    public long NotifyRestored()
    {
        Interlocked.Increment(ref _restoreGeneration);
        return NotifyChanged();
    }

    /// <summary>
    /// Increments the version counter and notifies all active subscribers safely.
    /// </summary>
    public long NotifyChanged()
    {
        var newVersion = Interlocked.Increment(ref _version);
        var handlers = OnChanged;
        if (handlers != null)
        {
            foreach (var handler in handlers.GetInvocationList().Cast<Action<long>>())
            {
                try
                {
                    handler(newVersion);
                }
                catch (ObjectDisposedException)
                {
                    // Ignore if a subscriber circuit is currently disposing.
                }
            }
        }

        return newVersion;
    }
}
