namespace Phew.Core.Models;

public enum AnalyticsPeriodPreset
{
    CurrentMonth = 0,
    PreviousMonth = 1,
    Last3Months = 2,
    Last6Months = 3,
    Last12Months = 4,
    Custom = 5
}

public sealed class FinanceAnalyticsQuery
{
    public AnalyticsPeriodPreset Preset { get; set; } = AnalyticsPeriodPreset.Last6Months;
    public DateOnly? FromDate { get; set; }
    public DateOnly? ToDate { get; set; }
    public int? CategoryId { get; set; }
    public string? Merchant { get; set; }
}

public sealed class MonthlySpendingPointDto
{
    public int Year { get; set; }
    public int Month { get; set; }
    public string Label { get; set; } = string.Empty;
    public decimal TotalAmount { get; set; }
    public decimal RecurringAmount { get; set; }
    public decimal VariableAmount { get; set; }
    public int ExpenseCount { get; set; }
}

public sealed class CategoryAnalyticsDto
{
    public int CategoryId { get; set; }
    public string CategoryKey { get; set; } = string.Empty;
    public string CategoryName { get; set; } = string.Empty;
    public string? CategoryIconKey { get; set; }
    public string? CategoryColorHex { get; set; }
    public decimal TotalAmount { get; set; }
    public int ExpenseCount { get; set; }
    public decimal SharePercent { get; set; }
    public decimal PreviousPeriodAmount { get; set; }
    public decimal? ChangeAmount { get; set; }
    public decimal? ChangePercent { get; set; }
    public List<MonthlySpendingPointDto> MonthlyTrend { get; set; } = new();
}

public sealed class MerchantAnalyticsDto
{
    public int? MerchantId { get; set; }
    public string MerchantName { get; set; } = string.Empty;
    public decimal TotalAmount { get; set; }
    public int ExpenseCount { get; set; }
    public decimal SharePercent { get; set; }
    public decimal PreviousPeriodAmount { get; set; }
    public decimal? ChangeAmount { get; set; }
    public decimal? ChangePercent { get; set; }
    public List<MonthlySpendingPointDto> MonthlyTrend { get; set; } = new();
}

public sealed class AnalyticsInsightDto
{
    public string Key { get; set; } = string.Empty;
    public string Title { get; set; } = string.Empty;
    public string Description { get; set; } = string.Empty;
    public string Direction { get; set; } = "neutral";
}

public sealed class FinanceAnalyticsDto
{
    public AnalyticsPeriodPreset PeriodPreset { get; set; }
    public DateOnly PeriodStart { get; set; }
    public DateOnly PeriodEnd { get; set; }
    public string PeriodLabel { get; set; } = string.Empty;
    public int MonthCount { get; set; }

    public decimal TotalAmount { get; set; }
    public int ExpenseCount { get; set; }
    public decimal AverageMonthlyAmount { get; set; }

    public decimal RecurringAmount { get; set; }
    public int RecurringCount { get; set; }
    public decimal RecurringSharePercent { get; set; }

    public decimal VariableAmount { get; set; }
    public int VariableCount { get; set; }
    public decimal VariableSharePercent { get; set; }

    public decimal MonthlyRecurringBaseline { get; set; }

    public DateOnly PreviousPeriodStart { get; set; }
    public DateOnly PreviousPeriodEnd { get; set; }
    public decimal PreviousPeriodTotalAmount { get; set; }
    public decimal? ChangeAmount { get; set; }
    public decimal? ChangePercent { get; set; }

    public bool HasPreviousYearData { get; set; }
    public DateOnly? PreviousYearPeriodStart { get; set; }
    public DateOnly? PreviousYearPeriodEnd { get; set; }
    public decimal? PreviousYearTotalAmount { get; set; }
    public decimal? YearOverYearChangeAmount { get; set; }
    public decimal? YearOverYearChangePercent { get; set; }

    public List<MonthlySpendingPointDto> MonthlyTrend { get; set; } = new();
    public List<CategoryAnalyticsDto> CategoriesBreakdown { get; set; } = new();
    public List<MerchantAnalyticsDto> MerchantsBreakdown { get; set; } = new();
    public List<AnalyticsInsightDto> Insights { get; set; } = new();

    public List<ExpenseCategoryDto> FilterCategories { get; set; } = new();
    public List<string> FilterMerchants { get; set; } = new();
}
