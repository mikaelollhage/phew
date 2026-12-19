using System.Globalization;
using Microsoft.EntityFrameworkCore;
using Phew.Core.Models;
using Phew.Core.Services;
using Phew.Infrastructure.Data;

namespace Phew.Infrastructure.Services;

public sealed class BudgetService
{
    private static readonly CultureInfo SwedishCulture = CultureInfo.GetCultureInfo("sv-SE");

    private readonly IDbContextFactory<AppDbContext> _dbFactory;
    private readonly TimeProvider _timeProvider;
    private readonly FinanceNotifier? _notifier;

    public BudgetService(
        IDbContextFactory<AppDbContext> dbFactory,
        TimeProvider? timeProvider = null,
        FinanceNotifier? notifier = null)
    {
        _dbFactory = dbFactory;
        _timeProvider = timeProvider ?? TimeProvider.System;
        _notifier = notifier;
    }

    public async Task<BudgetOverviewDto> GetOverviewAsync(
        int year,
        int month,
        CancellationToken ct = default)
    {
        ValidateYearMonth(year, month);

        var targetDate = new DateOnly(year, month, 1);
        var prevDate = targetDate.AddMonths(-1);
        var historyStart = targetDate.AddMonths(-5);
        var monthEnd = new DateOnly(year, month, DateTime.DaysInMonth(year, month));

        var targetKey = ToMonthKey(year, month);
        var prevKey = ToMonthKey(prevDate.Year, prevDate.Month);

        await using var db = await _dbFactory.CreateDbContextAsync(ct);

        var allBudgetRows = await db.HouseholdBudgets
            .AsNoTracking()
            .Include(b => b.Category)
            .Where(b => b.EffectiveFromKey <= targetKey)
            .ToListAsync(ct);

        var expenses = await db.Expenses
            .AsNoTracking()
            .Where(e => e.Date >= historyStart && e.Date <= monthEnd)
            .Select(e => new { e.Amount, e.CategoryId, e.Date })
            .ToListAsync(ct);

        var pendingRecurringCount = await db.RecurringExpenseOccurrences
            .CountAsync(o => o.Status == RecurringOccurrenceStatus.Pending, ct);

        var activeCategories = await db.ExpenseCategories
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

        var currentExpenses = expenses.Where(e => e.Date.Year == year && e.Date.Month == month).ToList();
        var prevExpenses = expenses.Where(e => e.Date.Year == prevDate.Year && e.Date.Month == prevDate.Month).ToList();

        var totalSpending = currentExpenses.Sum(e => e.Amount);
        var prevTotalSpending = prevExpenses.Sum(e => e.Amount);

        var currentByCat = currentExpenses
            .GroupBy(e => e.CategoryId)
            .ToDictionary(g => g.Key, g => g.Sum(x => x.Amount));
        var prevByCat = prevExpenses
            .GroupBy(e => e.CategoryId)
            .ToDictionary(g => g.Key, g => g.Sum(x => x.Amount));

        var effectiveAtTarget = ResolveEffectiveBudgets(allBudgetRows, targetKey);
        var effectiveAtPrev = ResolveEffectiveBudgets(allBudgetRows, prevKey);

        BudgetProgressDto? overallBudget = null;
        var categoryBudgets = new List<BudgetProgressDto>();
        var pausedBudgets = new List<BudgetProgressDto>();
        var budgetedCategoryIds = new HashSet<int>();

        foreach (var row in effectiveAtTarget)
        {
            if (row.CategoryId.HasValue)
            {
                budgetedCategoryIds.Add(row.CategoryId.Value);
            }

            var actual = row.CategoryId.HasValue
                ? currentByCat.GetValueOrDefault(row.CategoryId.Value, 0m)
                : totalSpending;
            var prevActual = row.CategoryId.HasValue
                ? prevByCat.GetValueOrDefault(row.CategoryId.Value, 0m)
                : prevTotalSpending;

            var prevBudget = effectiveAtPrev.FirstOrDefault(p => p.CategoryId == row.CategoryId && p.IsActive)?.Amount;
            var dto = BuildProgressDto(row, actual, prevActual, prevBudget);

            if (!row.IsActive)
            {
                pausedBudgets.Add(dto);
            }
            else if (!row.CategoryId.HasValue)
            {
                overallBudget = dto;
            }
            else
            {
                categoryBudgets.Add(dto);
            }
        }

        categoryBudgets = categoryBudgets
            .OrderByDescending(b => b.UsedPercent)
            .ThenBy(b => b.CategoryName)
            .ToList();

        pausedBudgets = pausedBudgets
            .OrderBy(b => b.CategoryId.HasValue ? 1 : 0)
            .ThenBy(b => b.CategoryName)
            .ToList();

        var monthlyHistory = new List<BudgetHistoryMonthDto>(6);
        for (var i = 5; i >= 0; i--)
        {
            var mDate = targetDate.AddMonths(-i);
            var mKey = ToMonthKey(mDate.Year, mDate.Month);
            var mActual = expenses
                .Where(e => e.Date.Year == mDate.Year && e.Date.Month == mDate.Month)
                .Sum(e => e.Amount);
            var mOverall = ResolveEffectiveBudgets(allBudgetRows, mKey)
                .FirstOrDefault(b => !b.CategoryId.HasValue && b.IsActive);

            decimal? remaining = mOverall != null ? mOverall.Amount - mActual : null;
            decimal? usedPct = mOverall != null && mOverall.Amount > 0m
                ? decimal.Round(mActual * 100m / mOverall.Amount, 1, MidpointRounding.AwayFromZero)
                : null;
            BudgetHealthState? health = usedPct.HasValue ? ClassifyHealth(usedPct.Value) : null;

            var rawLabel = mDate.ToString("MMM yyyy", SwedishCulture);
            var label = string.IsNullOrEmpty(rawLabel) ? rawLabel : char.ToUpper(rawLabel[0], SwedishCulture) + rawLabel[1..];

            monthlyHistory.Add(new BudgetHistoryMonthDto
            {
                Year = mDate.Year,
                Month = mDate.Month,
                Label = label,
                OverallBudgetAmount = mOverall?.Amount,
                ActualTotalAmount = mActual,
                RemainingAmount = remaining,
                UsedPercent = usedPct,
                HealthState = health
            });
        }

        var periodRaw = targetDate.ToString("MMMM yyyy", SwedishCulture);
        var periodLabel = string.IsNullOrEmpty(periodRaw) ? periodRaw : char.ToUpper(periodRaw[0], SwedishCulture) + periodRaw[1..];

        return new BudgetOverviewDto
        {
            Year = year,
            Month = month,
            PeriodLabel = periodLabel,
            TotalRegisteredSpending = totalSpending,
            PreviousMonthTotalSpending = prevTotalSpending,
            TotalAllocatedCategoryBudgets = categoryBudgets.Sum(b => b.BudgetAmount),
            PendingRecurringCount = pendingRecurringCount,
            OverallBudget = overallBudget,
            CategoryBudgets = categoryBudgets,
            PausedBudgets = pausedBudgets,
            MonthlyHistory = monthlyHistory,
            AvailableCategories = activeCategories.Where(c => !budgetedCategoryIds.Contains(c.Id)).ToList()
        };
    }

    public async Task<BudgetProgressDto> SaveBudgetAsync(
        SaveBudgetRequest request,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ValidateYearMonth(request.Year, request.Month);

        if (!request.Amount.HasValue || request.Amount.Value <= 0m)
        {
            throw new ArgumentException("Budgetbeloppet måste vara större än 0 kr.");
        }
        if (request.Amount.Value > Expense.MaxAmount)
        {
            throw new ArgumentException("Budgetbeloppet är för stort.");
        }
        if (decimal.Round(request.Amount.Value, 2) != request.Amount.Value)
        {
            throw new ArgumentException("Budgetbeloppet får innehålla högst två decimaler.");
        }

        var notes = ExpenseValidator.NormalizeOptionalText(request.Notes);
        if (notes != null && notes.Length > HouseholdBudget.MaxNotesLength)
        {
            throw new ArgumentException($"Anteckningar får vara högst {HouseholdBudget.MaxNotesLength} tecken.");
        }

        var amount = decimal.Round(request.Amount.Value, 2, MidpointRounding.AwayFromZero);
        var key = ToMonthKey(request.Year, request.Month);

        await ExpenseService.WriteLock.WaitAsync(ct);
        try
        {
            await using var db = await _dbFactory.CreateDbContextAsync(ct);
            await using var tx = await db.Database.BeginTransactionAsync(ct);

            ExpenseCategory? category = null;
            if (request.CategoryId.HasValue)
            {
                category = await db.ExpenseCategories
                    .AsNoTracking()
                    .FirstOrDefaultAsync(c => c.Id == request.CategoryId.Value && !c.IsArchived, ct);
                if (category == null)
                {
                    throw new ArgumentException("Den valda kategorin hittades inte eller är arkiverad.");
                }
            }

            var existing = await db.HouseholdBudgets
                .FirstOrDefaultAsync(b => b.CategoryId == request.CategoryId && b.EffectiveFromKey == key, ct);

            var now = _timeProvider.GetUtcNow();
            if (existing != null)
            {
                existing.Amount = amount;
                existing.IsActive = true;
                existing.Notes = notes;
                existing.UpdatedAt = now;
            }
            else
            {
                existing = new HouseholdBudget
                {
                    CategoryId = request.CategoryId,
                    Amount = amount,
                    CurrencyCode = Expense.DefaultCurrencyCode,
                    EffectiveFromYear = request.Year,
                    EffectiveFromMonth = request.Month,
                    EffectiveFromKey = key,
                    IsActive = true,
                    Notes = notes,
                    CreatedAt = now,
                    UpdatedAt = now
                };
                db.HouseholdBudgets.Add(existing);
            }

            await db.SaveChangesAsync(ct);
            await tx.CommitAsync(ct);

            existing.Category = category;
            _notifier?.NotifyChanged();

            return BuildProgressDto(existing, 0m, 0m, null);
        }
        finally
        {
            ExpenseService.WriteLock.Release();
        }
    }

    public async Task SetBudgetActiveAsync(
        int? categoryId,
        int year,
        int month,
        bool isActive,
        CancellationToken ct = default)
    {
        ValidateYearMonth(year, month);
        var key = ToMonthKey(year, month);

        await ExpenseService.WriteLock.WaitAsync(ct);
        try
        {
            await using var db = await _dbFactory.CreateDbContextAsync(ct);
            await using var tx = await db.Database.BeginTransactionAsync(ct);

            var effective = await db.HouseholdBudgets
                .Where(b => b.CategoryId == categoryId && b.EffectiveFromKey <= key)
                .OrderByDescending(b => b.EffectiveFromKey)
                .FirstOrDefaultAsync(ct);

            if (effective == null)
            {
                throw new KeyNotFoundException("Budgeten hittades inte.");
            }

            var now = _timeProvider.GetUtcNow();
            if (effective.EffectiveFromKey == key)
            {
                effective.IsActive = isActive;
                effective.UpdatedAt = now;
            }
            else
            {
                db.HouseholdBudgets.Add(new HouseholdBudget
                {
                    CategoryId = categoryId,
                    Amount = effective.Amount,
                    CurrencyCode = effective.CurrencyCode,
                    EffectiveFromYear = year,
                    EffectiveFromMonth = month,
                    EffectiveFromKey = key,
                    IsActive = isActive,
                    Notes = effective.Notes,
                    CreatedAt = now,
                    UpdatedAt = now
                });
            }

            await db.SaveChangesAsync(ct);
            await tx.CommitAsync(ct);

            _notifier?.NotifyChanged();
        }
        finally
        {
            ExpenseService.WriteLock.Release();
        }
    }

    public async Task<bool> DeleteBudgetAsync(int? categoryId, CancellationToken ct = default)
    {
        await ExpenseService.WriteLock.WaitAsync(ct);
        try
        {
            await using var db = await _dbFactory.CreateDbContextAsync(ct);
            await using var tx = await db.Database.BeginTransactionAsync(ct);

            var deleted = await db.HouseholdBudgets
                .Where(b => b.CategoryId == categoryId)
                .ExecuteDeleteAsync(ct);

            await tx.CommitAsync(ct);
            if (deleted > 0)
            {
                _notifier?.NotifyChanged();
                return true;
            }

            return false;
        }
        finally
        {
            ExpenseService.WriteLock.Release();
        }
    }

    public static BudgetHealthState ClassifyHealth(decimal usedPercent) => usedPercent switch
    {
        <= 80m => BudgetHealthState.WithinBudget,
        <= 100m => BudgetHealthState.ApproachingLimit,
        _ => BudgetHealthState.Exceeded
    };

    internal static List<HouseholdBudget> ResolveEffectiveBudgets(
        IEnumerable<HouseholdBudget> rows,
        int targetKey)
    {
        return rows
            .Where(b => b.EffectiveFromKey <= targetKey)
            .GroupBy(b => b.CategoryId)
            .Select(g => g.OrderByDescending(b => b.EffectiveFromKey).First())
            .ToList();
    }

    internal static BudgetProgressDto BuildProgressDto(
        HouseholdBudget row,
        decimal actualAmount,
        decimal prevActualAmount,
        decimal? prevBudgetAmount)
    {
        var usedPercent = row.Amount > 0m
            ? decimal.Round(actualAmount * 100m / row.Amount, 1, MidpointRounding.AwayFromZero)
            : 0m;

        return new BudgetProgressDto
        {
            BudgetId = row.Id,
            CategoryId = row.CategoryId,
            CategoryKey = row.Category?.Key,
            CategoryName = row.CategoryId.HasValue ? (row.Category?.Name ?? "Okänd kategori") : "Hushållets totalbudget",
            CategoryIconKey = row.Category?.IconKey,
            CategoryColorHex = row.Category?.ColorHex,
            CategoryIsArchived = row.Category?.IsArchived ?? false,
            BudgetAmount = row.Amount,
            ActualAmount = actualAmount,
            RemainingAmount = row.Amount - actualAmount,
            UsedPercent = usedPercent,
            HealthState = ClassifyHealth(usedPercent),
            PreviousMonthActualAmount = prevActualAmount,
            PreviousMonthBudgetAmount = prevBudgetAmount,
            DifferenceFromPreviousMonth = actualAmount - prevActualAmount,
            EffectiveFromYear = row.EffectiveFromYear,
            EffectiveFromMonth = row.EffectiveFromMonth,
            IsActive = row.IsActive,
            Notes = row.Notes
        };
    }

    private static int ToMonthKey(int year, int month) => (year * 100) + month;

    private static void ValidateYearMonth(int year, int month)
    {
        if (year < 2000 || year > 2100)
            throw new ArgumentException("Ogiltigt år.");
        if (month < 1 || month > 12)
            throw new ArgumentException("Ogiltig månad.");
    }
}
