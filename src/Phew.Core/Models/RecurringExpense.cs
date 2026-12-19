namespace Phew.Core.Models;

public enum RecurrenceFrequency
{
    Weekly = 0,
    Monthly = 1,
    Quarterly = 2,
    Yearly = 3
}

public enum RecurringExpenseStatus
{
    Active = 0,
    Paused = 1,
    Completed = 2
}

public enum RecurringGenerationMode
{
    Automatic = 0,
    ManualConfirmation = 1
}

public enum RecurringOccurrenceStatus
{
    Pending = 0,
    Confirmed = 1,
    Skipped = 2
}

/// <summary>
/// Persistent rule defining a recurring household expense.
/// </summary>
public class RecurringExpenseRule
{
    public const int MaxNameLength = 150;
    public const int MaxInterval = 60;

    public int Id { get; set; }

    public string Name { get; set; } = string.Empty;

    public int? MerchantId { get; set; }
    public Merchant? MerchantEntity { get; set; }

    public string? MerchantName { get; set; }

    public decimal ExpectedAmount { get; set; }

    public string CurrencyCode { get; set; } = Expense.DefaultCurrencyCode;

    public int CategoryId { get; set; }
    public ExpenseCategory Category { get; set; } = null!;

    public DateOnly StartDate { get; set; }

    public DateOnly? EndDate { get; set; }

    public RecurrenceFrequency Frequency { get; set; } = RecurrenceFrequency.Monthly;

    public int Interval { get; set; } = 1;

    /// <summary>
    /// Preferred day of month (1..31) for Monthly, Quarterly, and Yearly schedules.
    /// Clamped to the actual number of days in each target month.
    /// </summary>
    public int? PreferredDayOfMonth { get; set; }

    public string? Notes { get; set; }

    public RecurringExpenseStatus Status { get; set; } = RecurringExpenseStatus.Active;

    public RecurringGenerationMode GenerationMode { get; set; } = RecurringGenerationMode.Automatic;

    /// <summary>
    /// Latest scheduled occurrence date that has been processed by the generator.
    /// Prevents regenerating already processed occurrences when pausing and resuming.
    /// </summary>
    public DateOnly? LastProcessedScheduledDate { get; set; }

    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }

    public ICollection<RecurringExpenseOccurrence> Occurrences { get; set; } = new List<RecurringExpenseOccurrence>();
    public ICollection<Expense> Expenses { get; set; } = new List<Expense>();
}

/// <summary>
/// Durable record of a single scheduled occurrence of a <see cref="RecurringExpenseRule"/>.
/// Enforces at-most-once generation via a unique (RecurringRuleId, ScheduledDate) constraint.
/// </summary>
public class RecurringExpenseOccurrence
{
    public int Id { get; set; }

    public int RecurringRuleId { get; set; }
    public RecurringExpenseRule RecurringRule { get; set; } = null!;

    public DateOnly ScheduledDate { get; set; }

    public RecurringOccurrenceStatus Status { get; set; } = RecurringOccurrenceStatus.Pending;

    public decimal ExpectedAmount { get; set; }

    public decimal? ResolvedAmount { get; set; }

    public DateOnly? ResolvedDate { get; set; }

    public int? ResolvedCategoryId { get; set; }
    public ExpenseCategory? ResolvedCategory { get; set; }

    public int? ResolvedMerchantId { get; set; }
    public Merchant? ResolvedMerchantEntity { get; set; }

    public string? ResolvedMerchantName { get; set; }

    public string? ResolvedNotes { get; set; }

    public int? ExpenseId { get; set; }
    public Expense? Expense { get; set; }

    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
    public DateTimeOffset? ConfirmedAt { get; set; }
}
