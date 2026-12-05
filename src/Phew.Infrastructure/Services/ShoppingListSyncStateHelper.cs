using Microsoft.EntityFrameworkCore;
using Phew.Core.Models;
using Phew.Infrastructure.Data;

namespace Phew.Infrastructure.Services;

/// <summary>
/// Coordinates durable shopping list synchronization identity (<see cref="ShoppingListSyncState"/>)
/// and revision increments inside SQLite transactions.
/// </summary>
public static class ShoppingListSyncStateHelper
{
    public const string RotateEpochSentinelFileName = ".rotate-sync-epoch";

    public static async Task<ShoppingListSyncState> EnsureInitializedAsync(
        AppDbContext db,
        TimeProvider? timeProvider = null,
        CancellationToken cancellationToken = default)
    {
        var state = await db.ShoppingListSyncStates
            .FirstOrDefaultAsync(x => x.Id == 1, cancellationToken);

        if (state != null)
        {
            return state;
        }

        var now = (timeProvider ?? TimeProvider.System).GetUtcNow();
        state = new ShoppingListSyncState
        {
            Id = 1,
            DatasetId = Guid.NewGuid().ToString("N"),
            SyncEpoch = Guid.NewGuid().ToString("N"),
            ServerRevision = 0,
            UpdatedAtUtc = now
        };

        db.ShoppingListSyncStates.Add(state);
        await db.SaveChangesAsync(cancellationToken);
        return state;
    }

    public static async Task<long> IncrementRevisionAsync(
        AppDbContext db,
        TimeProvider? timeProvider = null,
        CancellationToken cancellationToken = default)
    {
        var now = (timeProvider ?? TimeProvider.System).GetUtcNow();
        var state = await db.ShoppingListSyncStates
            .FirstOrDefaultAsync(x => x.Id == 1, cancellationToken);

        if (state == null)
        {
            state = new ShoppingListSyncState
            {
                Id = 1,
                DatasetId = Guid.NewGuid().ToString("N"),
                SyncEpoch = Guid.NewGuid().ToString("N"),
                ServerRevision = 1,
                UpdatedAtUtc = now
            };
            db.ShoppingListSyncStates.Add(state);
            return state.ServerRevision;
        }

        state.ServerRevision += 1;
        state.UpdatedAtUtc = now;
        return state.ServerRevision;
    }

    public static async Task<string> RotateSyncEpochAsync(
        AppDbContext db,
        TimeProvider? timeProvider = null,
        CancellationToken cancellationToken = default)
    {
        var state = await EnsureInitializedAsync(db, timeProvider, cancellationToken);
        state.SyncEpoch = Guid.NewGuid().ToString("N");
        state.UpdatedAtUtc = (timeProvider ?? TimeProvider.System).GetUtcNow();
        await db.SaveChangesAsync(cancellationToken);
        return state.SyncEpoch;
    }

    public static async Task<bool> RotateSyncEpochIfSentinelExistsAsync(
        AppDbContext db,
        string dataPath,
        TimeProvider? timeProvider = null,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(dataPath))
        {
            return false;
        }

        var sentinelPath = Path.Combine(dataPath, RotateEpochSentinelFileName);
        if (!File.Exists(sentinelPath))
        {
            return false;
        }

        await RotateSyncEpochAsync(db, timeProvider, cancellationToken);
        File.Delete(sentinelPath);
        return true;
    }
}
