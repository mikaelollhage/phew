namespace Phew.Core.Models;

/// <summary>
/// Durable SQLite idempotency receipt for offline-capable mutations (Todo and Calendar).
/// Persisted atomically in the same transaction as the created entity so retries after
/// server restarts, cache eviction, or dropped responses never create duplicate records.
/// </summary>
public sealed class OfflineMutationReceipt
{
    public const int MaxModuleLength = 32;
    public const int MaxOperationIdLength = 128;

    public string Module { get; set; } = string.Empty;
    public string OperationId { get; set; } = string.Empty;
    public int EntityId { get; set; }
    public long RestoreGeneration { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
}
