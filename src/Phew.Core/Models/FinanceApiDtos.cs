namespace Phew.Core.Models;

/// <summary>
/// Shared internal input model for creating or editing an expense.
/// Designed so manual entry, future receipt OCR, and future recurring generators
/// can all populate and submit through the exact same validation and persistence workflow.
/// </summary>
public sealed class ExpenseDraft
{
    public decimal? Amount { get; set; }
    public DateOnly? Date { get; set; }
    public string? Merchant { get; set; }
    public int? CategoryId { get; set; }
    public string? Notes { get; set; }
    public ExpenseSource Source { get; set; } = ExpenseSource.Manual;
    public bool IsRecurringInstance { get; set; }
    public int? PaidByFamilyMemberId { get; set; }

    public static ExpenseDraft CreateDefault(DateOnly today, int? defaultCategoryId = null) => new()
    {
        Date = today,
        CategoryId = defaultCategoryId,
        Source = ExpenseSource.Manual
    };

    public static ExpenseDraft FromDto(ExpenseDto dto) => new()
    {
        Amount = dto.Amount,
        Date = dto.Date,
        Merchant = dto.Merchant,
        CategoryId = dto.CategoryId,
        Notes = dto.Notes,
        Source = dto.Source,
        IsRecurringInstance = dto.IsRecurringInstance,
        PaidByFamilyMemberId = dto.PaidByFamilyMemberId
    };
}

public sealed class ExpenseCategoryDto
{
    public int Id { get; set; }
    public string Key { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string? IconKey { get; set; }
    public string? ColorHex { get; set; }
    public int SortOrder { get; set; }
    public bool IsSystem { get; set; }
    public bool IsArchived { get; set; }
}

public sealed class ExpenseDto
{
    public int Id { get; set; }
    public decimal Amount { get; set; }
    public string CurrencyCode { get; set; } = Expense.DefaultCurrencyCode;
    public DateOnly Date { get; set; }
    public string? Merchant { get; set; }
    public int? MerchantId { get; set; }
    public int CategoryId { get; set; }
    public string CategoryKey { get; set; } = string.Empty;
    public string CategoryName { get; set; } = string.Empty;
    public string? CategoryIconKey { get; set; }
    public string? CategoryColorHex { get; set; }
    public string? Notes { get; set; }
    public ExpenseSource Source { get; set; }
    public bool IsRecurringInstance { get; set; }
    public int? PaidByFamilyMemberId { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
}

public sealed class CategorySpendingDto
{
    public int CategoryId { get; set; }
    public string CategoryKey { get; set; } = string.Empty;
    public string CategoryName { get; set; } = string.Empty;
    public string? CategoryIconKey { get; set; }
    public string? CategoryColorHex { get; set; }
    public decimal TotalAmount { get; set; }
    public int ExpenseCount { get; set; }
    public decimal SharePercent { get; set; }
}

public sealed class FinanceOverviewDto
{
    public int Year { get; set; }
    public int Month { get; set; }
    public decimal MonthTotalAmount { get; set; }
    public int MonthExpenseCount { get; set; }
    public decimal FilteredTotalAmount { get; set; }
    public int FilteredExpenseCount { get; set; }
    public bool HasActiveFilters { get; set; }
    public List<CategorySpendingDto> CategoryBreakdown { get; set; } = new();
    public List<ExpenseDto> Expenses { get; set; } = new();
    public List<ExpenseCategoryDto> Categories { get; set; } = new();
    public List<string> RecentMerchants { get; set; } = new();
    public List<MerchantSuggestionDto> ActiveMerchants { get; set; } = new();
}

public sealed class MerchantAliasDto
{
    public int Id { get; set; }
    public string Alias { get; set; } = string.Empty;
}

public sealed class MerchantDto
{
    public int Id { get; set; }
    public string Name { get; set; } = string.Empty;
    public int DefaultCategoryId { get; set; }
    public string DefaultCategoryName { get; set; } = string.Empty;
    public string? DefaultCategoryIconKey { get; set; }
    public string? DefaultCategoryColorHex { get; set; }
    public bool DefaultCategoryIsArchived { get; set; }
    public bool IsArchived { get; set; }
    public int ExpenseCount { get; set; }
    public List<MerchantAliasDto> Aliases { get; set; } = new();
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
}

public sealed class MerchantSuggestionDto
{
    public int Id { get; set; }
    public string Name { get; set; } = string.Empty;
    public int DefaultCategoryId { get; set; }
    public string DefaultCategoryName { get; set; } = string.Empty;
    public string? DefaultCategoryIconKey { get; set; }
    public string? DefaultCategoryColorHex { get; set; }
    public List<string> Aliases { get; set; } = new();
    public int UsageCount { get; set; }
}

public sealed class SaveMerchantRequest
{
    public string Name { get; set; } = string.Empty;
    public int DefaultCategoryId { get; set; }
}

public sealed class AddMerchantAliasRequest
{
    public string Alias { get; set; } = string.Empty;
}

public sealed class MergeMerchantsRequest
{
    public int SourceMerchantId { get; set; }
    public int DestinationMerchantId { get; set; }
}

public sealed class SaveExpenseCategoryRequest
{
    public string Name { get; set; } = string.Empty;
    public string? IconKey { get; set; }
    public string? ColorHex { get; set; }
}

public sealed class ArchiveExpenseCategoryRequest
{
    public int? ReplacementDefaultCategoryId { get; set; }
}

public sealed class QuickExpenseRequest
{
    public decimal? Amount { get; set; }
    public string? Merchant { get; set; }
    public int? MerchantId { get; set; }
    public DateOnly? Date { get; set; }
    public string? IdempotencyKey { get; set; }
}

public sealed class QuickExpenseCategoryDto
{
    public int Id { get; set; }
    public string Name { get; set; } = string.Empty;
}

public sealed class QuickExpenseResponse
{
    public int ExpenseId { get; set; }
    public decimal Amount { get; set; }
    public string CurrencyCode { get; set; } = Expense.DefaultCurrencyCode;
    public int MerchantId { get; set; }
    public string Merchant { get; set; } = string.Empty;
    public QuickExpenseCategoryDto Category { get; set; } = new();
    public DateOnly Date { get; set; }
    public string Source { get; set; } = nameof(ExpenseSource.Jarvis);
}

public sealed class QuickExpenseSuggestionItem
{
    public int Id { get; set; }
    public string Name { get; set; } = string.Empty;
}

public sealed class QuickExpenseErrorResponse
{
    public string Error { get; set; } = string.Empty;
    public string? Message { get; set; }
    public string? Merchant { get; set; }
    public List<QuickExpenseSuggestionItem>? Suggestions { get; set; }
}

public sealed class ExpenseFilterQuery
{
    public int? Year { get; set; }
    public int? Month { get; set; }
    public DateOnly? FromDate { get; set; }
    public DateOnly? ToDate { get; set; }
    public int? CategoryId { get; set; }
    public string? Merchant { get; set; }

    public bool HasCustomDateRange => FromDate.HasValue || ToDate.HasValue;

    public bool HasActiveFilters =>
        HasCustomDateRange ||
        CategoryId.HasValue ||
        !string.IsNullOrWhiteSpace(Merchant);
}

public sealed class SaveExpenseRequest
{
    public decimal? Amount { get; set; }
    public DateOnly? Date { get; set; }
    public string? Merchant { get; set; }
    public int? CategoryId { get; set; }
    public string? Notes { get; set; }
    public ExpenseSource Source { get; set; } = ExpenseSource.Manual;
    public bool IsRecurringInstance { get; set; }
    public int? PaidByFamilyMemberId { get; set; }

    public ExpenseDraft ToDraft() => new()
    {
        Amount = Amount,
        Date = Date,
        Merchant = Merchant,
        CategoryId = CategoryId,
        Notes = Notes,
        Source = Source,
        IsRecurringInstance = IsRecurringInstance,
        PaidByFamilyMemberId = PaidByFamilyMemberId
    };

    public static SaveExpenseRequest FromDraft(ExpenseDraft draft) => new()
    {
        Amount = draft.Amount,
        Date = draft.Date,
        Merchant = draft.Merchant,
        CategoryId = draft.CategoryId,
        Notes = draft.Notes,
        Source = draft.Source,
        IsRecurringInstance = draft.IsRecurringInstance,
        PaidByFamilyMemberId = draft.PaidByFamilyMemberId
    };
}
