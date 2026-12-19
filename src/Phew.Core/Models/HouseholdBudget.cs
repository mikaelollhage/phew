namespace Phew.Core.Models;

public enum BudgetHealthState
{
    WithinBudget = 0,
    ApproachingLimit = 1,
    Exceeded = 2
}

/// <summary>
/// Monthly household or category budget with effective-month versioning
/// so editing future budgets preserves historical budget definitions.
/// </summary>
public class HouseholdBudget
{
    public const int MaxNotesLength = 500;

    public int Id { get; set; }

    /// <summary>
    /// Null for the overall monthly household budget; non-null for a category-specific budget.
    /// </summary>
    public int? CategoryId { get; set; }
    public ExpenseCategory? Category { get; set; }

    public decimal Amount { get; set; }

    public string CurrencyCode { get; set; } = Expense.DefaultCurrencyCode;

    public int EffectiveFromYear { get; set; }
    public int EffectiveFromMonth { get; set; }

    /// <summary>
    /// Sortable YYYYMM key (EffectiveFromYear * 100 + EffectiveFromMonth).
    /// </summary>
    public int EffectiveFromKey { get; set; }

    public bool IsActive { get; set; } = true;

    public string? Notes { get; set; }

    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
}
