namespace Phew.Core.Models;

/// <summary>
/// Durable SQLite idempotency receipt for Jarvis quick expense registration.
/// Persisted atomically in the same transaction as the created <see cref="Expense"/>.
/// </summary>
public sealed class FinanceQuickRegistrationReceipt
{
    public const int MaxIdempotencyKeyLength = 128;
    public const int MaxPayloadHashLength = 64;

    public string IdempotencyKey { get; set; } = string.Empty;
    public string PayloadHash { get; set; } = string.Empty;
    public int ExpenseId { get; set; }
    public string ResponseJson { get; set; } = string.Empty;
    public DateTimeOffset CreatedAt { get; set; }
}
