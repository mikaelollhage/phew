using System.Globalization;
using Microsoft.EntityFrameworkCore;
using Phew.Core.Interfaces;
using Phew.Core.Models;
using Phew.Core.Services;
using Phew.Infrastructure.Data;
using Phew.Infrastructure.Push;

namespace Phew.Infrastructure.Services;

public sealed class FinanceAnalyticsService
{
    private static readonly CultureInfo SwedishCulture = CultureInfo.GetCultureInfo("sv-SE");

    private readonly IDbContextFactory<AppDbContext> _dbFactory;
    private readonly TimeProvider _timeProvider;
    private readonly ILocalDateProvider? _localDateProvider;

    public FinanceAnalyticsService(
        IDbContextFactory<AppDbContext> dbFactory,
        TimeProvider? timeProvider = null,
        ILocalDateProvider? localDateProvider = null)
    {
        _dbFactory = dbFactory;
        _timeProvider = timeProvider ?? TimeProvider.System;
        _localDateProvider = localDateProvider;
    }

    public async Task<FinanceAnalyticsDto> GetAnalyticsAsync(
        FinanceAnalyticsQuery? query = null,
        CancellationToken ct = default)
    {
        query ??= new FinanceAnalyticsQuery();
        var today = _localDateProvider?.GetLocalToday() ?? SwedishLocalDateProvider.GetSwedishToday(_timeProvider);

        var (periodStart, periodEnd, prevStart, prevEnd, yoyStart, yoyEnd, monthCount, periodLabel) =
            ResolvePeriods(query, today);

        await using var db = await _dbFactory.CreateDbContextAsync(ct);

        var filterCategories = await db.ExpenseCategories
            .AsNoTracking()
            .Where(c => !c.IsArchived)
            .OrderBy(c => c.SortOrder)
            .ThenBy(c => c.Name)
            .Select(c => new ExpenseCategoryDto
            {
                Id = c.Id,
                Key = c.Key,
                Name = c.Name,
                IconKey = c.IconKey,
                ColorHex = c.ColorHex,
                SortOrder = c.SortOrder,
                IsSystem = c.IsSystem,
                IsArchived = c.IsArchived
            })
            .ToListAsync(ct);

        var filterMerchants = await db.Expenses
            .AsNoTracking()
            .Where(e => e.Merchant != null && e.Merchant != "")
            .Select(e => e.Merchant!)
            .Distinct()
            .OrderBy(m => m)
            .ToListAsync(ct);

        // Query only the bounded date windows needed for the selected period, previous equivalent period, and YoY.
        var expenseQuery = db.Expenses
            .AsNoTracking()
            .Include(e => e.Category)
            .Where(e =>
                (e.Date >= periodStart && e.Date <= periodEnd) ||
                (e.Date >= prevStart && e.Date <= prevEnd) ||
                (e.Date >= yoyStart && e.Date <= yoyEnd));

        if (query.CategoryId.HasValue)
        {
            var catId = query.CategoryId.Value;
            expenseQuery = expenseQuery.Where(e => e.CategoryId == catId);
        }

        var rawRows = await expenseQuery.ToListAsync(ct);

        var merchantNeedle = string.IsNullOrWhiteSpace(query.Merchant) ? null : query.Merchant.Trim();
        if (merchantNeedle != null)
        {
            rawRows = rawRows
                .Where(e => !string.IsNullOrEmpty(e.Merchant) &&
                            e.Merchant.Contains(merchantNeedle, StringComparison.OrdinalIgnoreCase))
                .ToList();
        }

        var currentRows = rawRows.Where(e => e.Date >= periodStart && e.Date <= periodEnd).ToList();
        var prevRows = rawRows.Where(e => e.Date >= prevStart && e.Date <= prevEnd).ToList();
        var yoyRows = rawRows.Where(e => e.Date >= yoyStart && e.Date <= yoyEnd).ToList();

        // Totals (decimal arithmetic only)
        var totalAmount = currentRows.Sum(e => e.Amount);
        var expenseCount = currentRows.Count;
        var avgMonthly = monthCount > 0
            ? decimal.Round(totalAmount / monthCount, 2, MidpointRounding.AwayFromZero)
            : totalAmount;

        var recurringRows = currentRows.Where(IsRecurringExpense).ToList();
        var variableRows = currentRows.Where(e => !IsRecurringExpense(e)).ToList();

        var recurringAmount = recurringRows.Sum(e => e.Amount);
        var variableAmount = variableRows.Sum(e => e.Amount);

        var recurringShare = totalAmount > 0m
            ? decimal.Round(recurringAmount * 100m / totalAmount, 1, MidpointRounding.AwayFromZero)
            : 0m;
        var variableShare = totalAmount > 0m
            ? decimal.Round(100m - recurringShare, 1, MidpointRounding.AwayFromZero)
            : 0m;

        // Active recurring rules monthly baseline
        var rulesQuery = db.RecurringExpenseRules
            .AsNoTracking()
            .Where(r => r.Status == RecurringExpenseStatus.Active);
        if (query.CategoryId.HasValue)
        {
            var catId = query.CategoryId.Value;
            rulesQuery = rulesQuery.Where(r => r.CategoryId == catId);
        }
        var activeRules = await rulesQuery.ToListAsync(ct);
        if (merchantNeedle != null)
        {
            activeRules = activeRules
                .Where(r => !string.IsNullOrEmpty(r.MerchantName) &&
                            r.MerchantName.Contains(merchantNeedle, StringComparison.OrdinalIgnoreCase))
                .ToList();
        }

        var monthlyRecurringBaseline = decimal.Round(
            activeRules.Sum(r => RecurringScheduleCalculator.CalculateMonthlyEquivalent(r.ExpectedAmount, r.Frequency, r.Interval)),
            2,
            MidpointRounding.AwayFromZero);

        // Period-over-period comparison
        var prevTotal = prevRows.Sum(e => e.Amount);
        decimal? changeAmount = prevRows.Count > 0 || currentRows.Count > 0
            ? totalAmount - prevTotal
            : null;
        decimal? changePercent = prevTotal > 0m && changeAmount.HasValue
            ? decimal.Round(changeAmount.Value * 100m / prevTotal, 1, MidpointRounding.AwayFromZero)
            : null;

        // Year-over-year comparison (only reported when previous year has actual data)
        var hasYoyData = yoyRows.Count > 0;
        decimal? yoyTotal = hasYoyData ? yoyRows.Sum(e => e.Amount) : null;
        decimal? yoyChangeAmount = hasYoyData && yoyTotal.HasValue ? totalAmount - yoyTotal.Value : null;
        decimal? yoyChangePercent = hasYoyData && yoyTotal.HasValue && yoyTotal.Value > 0m && yoyChangeAmount.HasValue
            ? decimal.Round(yoyChangeAmount.Value * 100m / yoyTotal.Value, 1, MidpointRounding.AwayFromZero)
            : null;

        // Monthly trend points across [periodStart..periodEnd]
        var months = EnumerateMonths(periodStart, periodEnd);
        var monthlyTrend = BuildMonthlySeries(months, currentRows);

        // Category breakdown + trends
        var prevByCategory = prevRows
            .GroupBy(e => e.CategoryId)
            .ToDictionary(g => g.Key, g => g.Sum(x => x.Amount));

        var categoriesBreakdown = currentRows
            .GroupBy(e => e.CategoryId)
            .Select(g =>
            {
                var first = g.First();
                var sum = g.Sum(x => x.Amount);
                var prevAmt = prevByCategory.GetValueOrDefault(g.Key, 0m);
                var diff = sum - prevAmt;
                decimal? pct = prevAmt > 0m
                    ? decimal.Round(diff * 100m / prevAmt, 1, MidpointRounding.AwayFromZero)
                    : null;

                return new CategoryAnalyticsDto
                {
                    CategoryId = g.Key,
                    CategoryKey = first.Category?.Key ?? string.Empty,
                    CategoryName = first.Category?.Name ?? "Okänd",
                    CategoryIconKey = first.Category?.IconKey,
                    CategoryColorHex = first.Category?.ColorHex,
                    TotalAmount = sum,
                    ExpenseCount = g.Count(),
                    SharePercent = totalAmount > 0m ? decimal.Round(sum * 100m / totalAmount, 1, MidpointRounding.AwayFromZero) : 0m,
                    PreviousPeriodAmount = prevAmt,
                    ChangeAmount = diff,
                    ChangePercent = pct,
                    MonthlyTrend = BuildMonthlySeries(months, g.ToList())
                };
            })
            .OrderByDescending(c => c.TotalAmount)
            .ThenBy(c => c.CategoryName)
            .ToList();

        // Merchant breakdown + trends (grouped by MerchantId when linked, or normalized Merchant text for unlinked historical rows)
        var prevByMerchant = prevRows
            .Where(e => !string.IsNullOrWhiteSpace(e.Merchant))
            .GroupBy(GetMerchantGroupKey)
            .ToDictionary(g => g.Key, g => g.Sum(x => x.Amount));

        var merchantsBreakdown = currentRows
            .Where(e => !string.IsNullOrWhiteSpace(e.Merchant))
            .GroupBy(GetMerchantGroupKey)
            .Select(g =>
            {
                var first = g.First();
                var sum = g.Sum(x => x.Amount);
                var prevAmt = prevByMerchant.GetValueOrDefault(g.Key, 0m);
                var diff = sum - prevAmt;
                decimal? pct = prevAmt > 0m
                    ? decimal.Round(diff * 100m / prevAmt, 1, MidpointRounding.AwayFromZero)
                    : null;

                return new MerchantAnalyticsDto
                {
                    MerchantId = first.MerchantId,
                    MerchantName = first.Merchant!.Trim(),
                    TotalAmount = sum,
                    ExpenseCount = g.Count(),
                    SharePercent = totalAmount > 0m ? decimal.Round(sum * 100m / totalAmount, 1, MidpointRounding.AwayFromZero) : 0m,
                    PreviousPeriodAmount = prevAmt,
                    ChangeAmount = diff,
                    ChangePercent = pct,
                    MonthlyTrend = BuildMonthlySeries(months, g.ToList())
                };
            })
            .OrderByDescending(m => m.TotalAmount)
            .ThenByDescending(m => m.ExpenseCount)
            .ThenBy(m => m.MerchantName)
            .ToList();

        var insights = BuildDeterministicInsights(
            totalAmount,
            recurringAmount,
            recurringShare,
            recurringRows.Count,
            prevTotal,
            changeAmount,
            changePercent,
            categoriesBreakdown,
            merchantsBreakdown,
            periodLabel);

        return new FinanceAnalyticsDto
        {
            PeriodPreset = query.Preset,
            PeriodStart = periodStart,
            PeriodEnd = periodEnd,
            PeriodLabel = periodLabel,
            MonthCount = monthCount,
            TotalAmount = totalAmount,
            ExpenseCount = expenseCount,
            AverageMonthlyAmount = avgMonthly,
            RecurringAmount = recurringAmount,
            RecurringCount = recurringRows.Count,
            RecurringSharePercent = recurringShare,
            VariableAmount = variableAmount,
            VariableCount = variableRows.Count,
            VariableSharePercent = variableShare,
            MonthlyRecurringBaseline = monthlyRecurringBaseline,
            PreviousPeriodStart = prevStart,
            PreviousPeriodEnd = prevEnd,
            PreviousPeriodTotalAmount = prevTotal,
            ChangeAmount = changeAmount,
            ChangePercent = changePercent,
            HasPreviousYearData = hasYoyData,
            PreviousYearPeriodStart = hasYoyData ? yoyStart : null,
            PreviousYearPeriodEnd = hasYoyData ? yoyEnd : null,
            PreviousYearTotalAmount = yoyTotal,
            YearOverYearChangeAmount = yoyChangeAmount,
            YearOverYearChangePercent = yoyChangePercent,
            MonthlyTrend = monthlyTrend,
            CategoriesBreakdown = categoriesBreakdown,
            MerchantsBreakdown = merchantsBreakdown,
            Insights = insights,
            FilterCategories = filterCategories,
            FilterMerchants = filterMerchants
        };
    }

    public static bool IsRecurringExpense(Expense expense) =>
        expense.IsRecurringInstance ||
        expense.RecurringRuleId.HasValue ||
        expense.Source == ExpenseSource.Recurring;

    private static string GetMerchantGroupKey(Expense expense) =>
        expense.MerchantId.HasValue
            ? $"id:{expense.MerchantId.Value}"
            : $"name:{expense.Merchant!.Trim().ToLower(SwedishCulture)}";

    private static List<MonthlySpendingPointDto> BuildMonthlySeries(
        List<(int Year, int Month)> months,
        List<Expense> rows)
    {
        var byMonth = rows
            .GroupBy(e => (e.Date.Year, e.Date.Month))
            .ToDictionary(g => g.Key, g => g.ToList());

        var result = new List<MonthlySpendingPointDto>(months.Count);
        foreach (var (y, m) in months)
        {
            var list = byMonth.GetValueOrDefault((y, m));
            var total = list?.Sum(x => x.Amount) ?? 0m;
            var rec = list?.Where(IsRecurringExpense).Sum(x => x.Amount) ?? 0m;
            var varAmt = total - rec;
            var dt = new DateOnly(y, m, 1);
            var rawLabel = dt.ToString("MMM yyyy", SwedishCulture);
            var label = string.IsNullOrEmpty(rawLabel) ? rawLabel : char.ToUpper(rawLabel[0], SwedishCulture) + rawLabel[1..];

            result.Add(new MonthlySpendingPointDto
            {
                Year = y,
                Month = m,
                Label = label,
                TotalAmount = total,
                RecurringAmount = rec,
                VariableAmount = varAmt,
                ExpenseCount = list?.Count ?? 0
            });
        }

        return result;
    }

    private static List<(int Year, int Month)> EnumerateMonths(DateOnly start, DateOnly end)
    {
        var list = new List<(int, int)>();
        var cur = new DateOnly(start.Year, start.Month, 1);
        var limit = new DateOnly(end.Year, end.Month, 1);
        while (cur <= limit)
        {
            list.Add((cur.Year, cur.Month));
            cur = cur.AddMonths(1);
        }
        return list;
    }

    private static (
        DateOnly PeriodStart,
        DateOnly PeriodEnd,
        DateOnly PrevStart,
        DateOnly PrevEnd,
        DateOnly YoyStart,
        DateOnly YoyEnd,
        int MonthCount,
        string PeriodLabel) ResolvePeriods(FinanceAnalyticsQuery query, DateOnly today)
    {
        DateOnly periodStart;
        DateOnly periodEnd;
        DateOnly prevStart;
        DateOnly prevEnd;
        int monthCount;

        var currentMonthStart = new DateOnly(today.Year, today.Month, 1);
        var currentMonthEnd = new DateOnly(today.Year, today.Month, DateTime.DaysInMonth(today.Year, today.Month));

        switch (query.Preset)
        {
            case AnalyticsPeriodPreset.CurrentMonth:
                periodStart = currentMonthStart;
                periodEnd = currentMonthEnd;
                prevStart = currentMonthStart.AddMonths(-1);
                prevEnd = new DateOnly(prevStart.Year, prevStart.Month, DateTime.DaysInMonth(prevStart.Year, prevStart.Month));
                monthCount = 1;
                break;

            case AnalyticsPeriodPreset.PreviousMonth:
                periodStart = currentMonthStart.AddMonths(-1);
                periodEnd = new DateOnly(periodStart.Year, periodStart.Month, DateTime.DaysInMonth(periodStart.Year, periodStart.Month));
                prevStart = periodStart.AddMonths(-1);
                prevEnd = new DateOnly(prevStart.Year, prevStart.Month, DateTime.DaysInMonth(prevStart.Year, prevStart.Month));
                monthCount = 1;
                break;

            case AnalyticsPeriodPreset.Last3Months:
                periodStart = currentMonthStart.AddMonths(-2);
                periodEnd = currentMonthEnd;
                prevStart = currentMonthStart.AddMonths(-5);
                prevEnd = currentMonthStart.AddDays(-1).AddMonths(-2);
                prevEnd = new DateOnly(prevEnd.Year, prevEnd.Month, DateTime.DaysInMonth(prevEnd.Year, prevEnd.Month));
                monthCount = 3;
                break;

            case AnalyticsPeriodPreset.Last12Months:
                periodStart = currentMonthStart.AddMonths(-11);
                periodEnd = currentMonthEnd;
                prevStart = currentMonthStart.AddMonths(-23);
                prevEnd = currentMonthStart.AddMonths(-12);
                prevEnd = new DateOnly(prevEnd.Year, prevEnd.Month, DateTime.DaysInMonth(prevEnd.Year, prevEnd.Month));
                monthCount = 12;
                break;

            case AnalyticsPeriodPreset.Custom:
                if (!query.FromDate.HasValue || !query.ToDate.HasValue)
                {
                    throw new ArgumentException("Ange både från- och till-datum för anpassat intervall.");
                }
                if (query.FromDate.Value > query.ToDate.Value)
                {
                    throw new ArgumentException("Från-datum kan inte vara efter till-datum.");
                }

                periodStart = query.FromDate.Value;
                periodEnd = query.ToDate.Value;
                var spanDays = periodEnd.DayNumber - periodStart.DayNumber + 1;
                prevEnd = periodStart.AddDays(-1);
                prevStart = prevEnd.AddDays(-(spanDays - 1));
                monthCount = Math.Max(1, EnumerateMonths(periodStart, periodEnd).Count);
                break;

            case AnalyticsPeriodPreset.Last6Months:
            default:
                periodStart = currentMonthStart.AddMonths(-5);
                periodEnd = currentMonthEnd;
                prevStart = currentMonthStart.AddMonths(-11);
                prevEnd = currentMonthStart.AddMonths(-6);
                prevEnd = new DateOnly(prevEnd.Year, prevEnd.Month, DateTime.DaysInMonth(prevEnd.Year, prevEnd.Month));
                monthCount = 6;
                break;
        }

        var yoyStart = periodStart.AddYears(-1);
        var yoyEnd = periodEnd.AddYears(-1);

        var label = monthCount == 1 && periodStart.Day == 1 && periodEnd.Day == DateTime.DaysInMonth(periodEnd.Year, periodEnd.Month)
            ? CapitalizeFirst(periodStart.ToString("MMMM yyyy", SwedishCulture))
            : $"{periodStart:yyyy-MM-dd} – {periodEnd:yyyy-MM-dd}";

        return (periodStart, periodEnd, prevStart, prevEnd, yoyStart, yoyEnd, monthCount, label);
    }

    private static List<AnalyticsInsightDto> BuildDeterministicInsights(
        decimal totalAmount,
        decimal recurringAmount,
        decimal recurringShare,
        int recurringCount,
        decimal prevTotal,
        decimal? changeAmount,
        decimal? changePercent,
        List<CategoryAnalyticsDto> categories,
        List<MerchantAnalyticsDto> merchants,
        string periodLabel)
    {
        var insights = new List<AnalyticsInsightDto>();
        if (totalAmount <= 0m)
        {
            return insights;
        }

        if (recurringCount > 0)
        {
            insights.Add(new AnalyticsInsightDto
            {
                Key = "recurring-share",
                Title = "Återkommande andel",
                Description = $"Återkommande utgifter står för {recurringShare:0.#}% ({SwedishCurrencyFormatter.FormatSek(recurringAmount)}) av registrerade utgifter under {periodLabel}.",
                Direction = "neutral"
            });
        }

        if (prevTotal > 0m && changeAmount.HasValue && changePercent.HasValue && Math.Abs(changeAmount.Value) >= 100m)
        {
            var isUp = changeAmount.Value > 0m;
            var verb = isUp ? "ökade" : "minskade";
            insights.Add(new AnalyticsInsightDto
            {
                Key = "period-change",
                Title = "Periodjämförelse",
                Description = $"Registrerade utgifter {verb} med {Math.Abs(changePercent.Value):0.#}% ({SwedishCurrencyFormatter.FormatSek(Math.Abs(changeAmount.Value))}) jämfört med föregående motsvarande period.",
                Direction = isUp ? "up" : "down"
            });
        }

        var topCatChange = categories
            .Where(c => c.PreviousPeriodAmount > 0m && c.ChangeAmount.HasValue && c.ChangePercent.HasValue && Math.Abs(c.ChangeAmount.Value) >= 100m)
            .OrderByDescending(c => Math.Abs(c.ChangeAmount!.Value))
            .FirstOrDefault();

        if (topCatChange != null)
        {
            var isUp = topCatChange.ChangeAmount!.Value > 0m;
            var verb = isUp ? "ökade" : "minskade";
            insights.Add(new AnalyticsInsightDto
            {
                Key = $"cat-{topCatChange.CategoryId}",
                Title = topCatChange.CategoryName,
                Description = $"{topCatChange.CategoryName} {verb} med {Math.Abs(topCatChange.ChangePercent!.Value):0.#}% ({SwedishCurrencyFormatter.FormatSek(Math.Abs(topCatChange.ChangeAmount.Value))}) jämfört med föregående period.",
                Direction = isUp ? "up" : "down"
            });
        }

        var topMerchantChange = merchants
            .Where(m => m.PreviousPeriodAmount > 0m && m.ChangeAmount.HasValue && Math.Abs(m.ChangeAmount.Value) >= 100m)
            .OrderByDescending(m => Math.Abs(m.ChangeAmount!.Value))
            .FirstOrDefault();

        if (topMerchantChange != null)
        {
            var isUp = topMerchantChange.ChangeAmount!.Value > 0m;
            var diffText = SwedishCurrencyFormatter.FormatSek(Math.Abs(topMerchantChange.ChangeAmount.Value));
            insights.Add(new AnalyticsInsightDto
            {
                Key = $"merchant-{topMerchantChange.MerchantName}",
                Title = topMerchantChange.MerchantName,
                Description = isUp
                    ? $"Du handlade för {diffText} mer hos {topMerchantChange.MerchantName} än under föregående period."
                    : $"Du handlade för {diffText} mindre hos {topMerchantChange.MerchantName} än under föregående period.",
                Direction = isUp ? "up" : "down"
            });
        }

        return insights;
    }

    private static string CapitalizeFirst(string value) =>
        string.IsNullOrEmpty(value) ? value : char.ToUpper(value[0], SwedishCulture) + value[1..];
}
