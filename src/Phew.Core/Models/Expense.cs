namespace Phew.Core.Models;

/// <summary>
/// Origin of an expense record. Enables analytics and shared workflows across
/// manual entry, future receipt OCR, and future recurring expense generation.
/// </summary>
public enum ExpenseSource
{
    Manual = 0,
    ReceiptOcr = 1,
    Recurring = 2,
    Import = 3,
    Jarvis = 4
}

/// <summary>
/// Represents a single registered household expense.
/// Uses <see cref="decimal"/> exclusively for monetary amounts and <see cref="DateOnly"/> for calendar dates.
/// </summary>
public class Expense
{
    public const int MaxCurrencyCodeLength = 3;
    public const int MaxMerchantLength = 150;
    public const int MaxNotesLength = 1000;
    public const decimal MaxAmount = 99_999_999.99m;
    public const string DefaultCurrencyCode = "SEK";

    public int Id { get; set; }

    /// <summary>
    /// Positive monetary amount in <see cref="CurrencyCode"/> (always decimal, never floating-point).
    /// </summary>
    public decimal Amount { get; set; }

    public string CurrencyCode { get; set; } = DefaultCurrencyCode;

    /// <summary>
    /// Calendar date of the expense (timezone-independent).
    /// </summary>
    public DateOnly Date { get; set; }

    /// <summary>
    /// Optional merchant or payee display name (e.g. "ICA Maxi", "Willys").
    /// Preserved for historical display and compatibility.
    /// </summary>
    public string? Merchant { get; set; }

    /// <summary>
    /// Optional link to the persistent <see cref="Models.Merchant"/> registry.
    /// </summary>
    public int? MerchantId { get; set; }
    public Merchant? MerchantEntity { get; set; }

    public int CategoryId { get; set; }
    public ExpenseCategory Category { get; set; } = null!;

    public string? Notes { get; set; }

    /// <summary>
    /// Input origin for future analytics and OCR/recurring integration.
    /// </summary>
    public ExpenseSource Source { get; set; } = ExpenseSource.Manual;

    /// <summary>
    /// Marks whether this expense originated from a recurring schedule (future recurring analytics).
    /// </summary>
    public bool IsRecurringInstance { get; set; }

    /// <summary>
    /// Reference to the originating recurring expense rule, if any.
    /// </summary>
    public int? RecurringRuleId { get; set; }
    public RecurringExpenseRule? RecurringRule { get; set; }

    /// <summary>
    /// Optional link to an existing family member (nullable, prepared for future attribution).
    /// </summary>
    public int? PaidByFamilyMemberId { get; set; }
    public FamilyMember? PaidByFamilyMember { get; set; }

    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
}
