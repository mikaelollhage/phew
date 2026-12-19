using System.Collections.Concurrent;

namespace Phew.Infrastructure.Services;

/// <summary>
/// Process-wide per-account concurrency guard preventing overlapping synchronizations
/// for the same external calendar account / ICS subscription.
/// </summary>
public sealed class ExternalCalendarSyncLock
{
    private readonly ConcurrentDictionary<int, SemaphoreSlim> _locks = new();

    /// <summary>
    /// Attempts to acquire the exclusive synchronization lock for <paramref name="accountId"/>
    /// without waiting. Returns null if a synchronization is already in progress for this account.
    /// </summary>
    public IDisposable? TryAcquire(int accountId)
    {
        var semaphore = _locks.GetOrAdd(accountId, _ => new SemaphoreSlim(1, 1));
        if (!semaphore.Wait(0))
        {
            return null;
        }

        return new Releaser(semaphore);
    }

    public bool IsLocked(int accountId) =>
        _locks.TryGetValue(accountId, out var semaphore) && semaphore.CurrentCount == 0;

    private sealed class Releaser(SemaphoreSlim semaphore) : IDisposable
    {
        private int _released;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _released, 1) == 0)
            {
                semaphore.Release();
            }
        }
    }
}
