namespace Phew.Core.Models;

public sealed class BudgetProgressDto
{
    public int BudgetId { get; set; }
    public int? CategoryId { get; set; }
    public string? CategoryKey { get; set; }
    public string CategoryName { get; set; } = "Hushållets totalbudget";
    public string? CategoryIconKey { get; set; }
    public string? CategoryColorHex { get; set; }
    public bool CategoryIsArchived { get; set; }

    public decimal BudgetAmount { get; set; }
    public decimal ActualAmount { get; set; }
    public decimal RemainingAmount { get; set; }
    public decimal UsedPercent { get; set; }
    public BudgetHealthState HealthState { get; set; }

    public decimal PreviousMonthActualAmount { get; set; }
    public decimal? PreviousMonthBudgetAmount { get; set; }
    public decimal DifferenceFromPreviousMonth { get; set; }

    public int EffectiveFromYear { get; set; }
    public int EffectiveFromMonth { get; set; }
    public bool IsActive { get; set; }
    public string? Notes { get; set; }
}

public sealed class BudgetHistoryMonthDto
{
    public int Year { get; set; }
    public int Month { get; set; }
    public string Label { get; set; } = string.Empty;
    public decimal? OverallBudgetAmount { get; set; }
    public decimal ActualTotalAmount { get; set; }
    public decimal? RemainingAmount { get; set; }
    public decimal? UsedPercent { get; set; }
    public BudgetHealthState? HealthState { get; set; }
}

public sealed class BudgetOverviewDto
{
    public int Year { get; set; }
    public int Month { get; set; }
    public string PeriodLabel { get; set; } = string.Empty;

    public decimal TotalRegisteredSpending { get; set; }
    public decimal PreviousMonthTotalSpending { get; set; }
    public decimal TotalAllocatedCategoryBudgets { get; set; }
    public int PendingRecurringCount { get; set; }

    public BudgetProgressDto? OverallBudget { get; set; }
    public List<BudgetProgressDto> CategoryBudgets { get; set; } = new();
    public List<BudgetProgressDto> PausedBudgets { get; set; } = new();
    public List<BudgetHistoryMonthDto> MonthlyHistory { get; set; } = new();
    public List<ExpenseCategoryDto> AvailableCategories { get; set; } = new();
}

public sealed class SaveBudgetRequest
{
    public int? CategoryId { get; set; }
    public decimal? Amount { get; set; }
    public int Year { get; set; }
    public int Month { get; set; }
    public string? Notes { get; set; }
}
