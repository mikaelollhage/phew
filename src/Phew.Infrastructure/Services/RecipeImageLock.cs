namespace Phew.Infrastructure.Services;

/// <summary>
/// Provides per-image-path mutual exclusion across scoped <see cref="RecipeService"/> instances
/// and Blazor circuits so reference checks and physical file deletions cannot race.
/// </summary>
public sealed class RecipeImageLock
{
    /// <summary>
    /// Fallback process-wide instance used when <see cref="RecipeService"/> is constructed
    /// directly without DI (for example in unit tests).
    /// </summary>
    public static RecipeImageLock Shared { get; } = new();

    private readonly object _gate = new();
    private readonly Dictionary<string, Entry> _locks = new(StringComparer.OrdinalIgnoreCase);

    private sealed class Entry
    {
        public SemaphoreSlim Semaphore { get; } = new(1, 1);
        public int RefCount { get; set; }
    }

    public async Task<IDisposable> AcquireAsync(string imagePath, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(imagePath);

        Entry entry;
        lock (_gate)
        {
            if (!_locks.TryGetValue(imagePath, out entry!))
            {
                entry = new Entry();
                _locks[imagePath] = entry;
            }
            entry.RefCount++;
        }

        try
        {
            await entry.Semaphore.WaitAsync(cancellationToken);
            return new Releaser(this, imagePath, entry);
        }
        catch
        {
            ReleaseEntry(imagePath, entry, releaseSemaphore: false);
            throw;
        }
    }

    private void ReleaseEntry(string imagePath, Entry entry, bool releaseSemaphore)
    {
        if (releaseSemaphore)
        {
            entry.Semaphore.Release();
        }

        lock (_gate)
        {
            entry.RefCount--;
            if (entry.RefCount == 0 && _locks.TryGetValue(imagePath, out var current) && ReferenceEquals(current, entry))
            {
                _locks.Remove(imagePath);
                entry.Semaphore.Dispose();
            }
        }
    }

    private sealed class Releaser : IDisposable
    {
        private readonly RecipeImageLock _owner;
        private readonly string _imagePath;
        private readonly Entry _entry;
        private int _disposed;

        public Releaser(RecipeImageLock owner, string imagePath, Entry entry)
        {
            _owner = owner;
            _imagePath = imagePath;
            _entry = entry;
        }

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) == 0)
            {
                _owner.ReleaseEntry(_imagePath, _entry, releaseSemaphore: true);
            }
        }
    }
}
