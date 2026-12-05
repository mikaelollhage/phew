namespace Phew.Core.Models;

/// <summary>
/// Singleton database row tracking authoritative shopping list synchronization identity and revision.
/// Excluded from portable ZIP backups; rotated on technical database/volume rollback.
/// </summary>
public class ShoppingListSyncState
{
    public int Id { get; set; } = 1;
    public string DatasetId { get; set; } = string.Empty;
    public string SyncEpoch { get; set; } = string.Empty;
    public long ServerRevision { get; set; }
    public DateTimeOffset UpdatedAtUtc { get; set; } = DateTimeOffset.UtcNow;
}

/// <summary>
/// Tracks per-client contiguous sequence progress for shopping list synchronization.
/// </summary>
public class ShoppingListSyncClient
{
    public string ClientId { get; set; } = string.Empty;
    public long LastAcceptedSeq { get; set; }
    public DateTimeOffset UpdatedAtUtc { get; set; } = DateTimeOffset.UtcNow;
}

/// <summary>
/// Durable idempotency receipt for a processed shopping list synchronization operation.
/// </summary>
public class ShoppingListSyncReceipt
{
    public long Id { get; set; }
    public string ClientId { get; set; } = string.Empty;
    public string OpId { get; set; } = string.Empty;
    public long Seq { get; set; }
    public string OperationType { get; set; } = string.Empty;
    public string PayloadHash { get; set; } = string.Empty;
    public string Outcome { get; set; } = string.Empty;
    public int? ServerItemId { get; set; }
    public string? LocalItemId { get; set; }
    public bool? MergedIntoExisting { get; set; }
    public long ServerRevision { get; set; }
    public DateTimeOffset CreatedAtUtc { get; set; } = DateTimeOffset.UtcNow;
}

/// <summary>
/// Durable local-to-server item identity mapping created when an offline add_item operation executes.
/// </summary>
public class ShoppingListSyncItemMapping
{
    public long Id { get; set; }
    public string ClientId { get; set; } = string.Empty;
    public string LocalItemId { get; set; } = string.Empty;
    public int ServerItemId { get; set; }
    public bool MergedIntoExisting { get; set; }
    public decimal? InitialQuantity { get; set; }
    public decimal? InitialQuantityMax { get; set; }
    public string? InitialUnit { get; set; }
    public string InitialName { get; set; } = string.Empty;
    public DateTimeOffset CreatedAtUtc { get; set; } = DateTimeOffset.UtcNow;
}
