using Microsoft.EntityFrameworkCore;
using Phew.Core.Interfaces;
using Phew.Core.Models;
using Phew.Core.Services;
using Phew.Infrastructure.Data;

namespace Phew.Infrastructure.Services;

public sealed partial class ExpenseService
{
    public static readonly SemaphoreSlim WriteLock = new(1, 1);

    private readonly IDbContextFactory<AppDbContext> _dbFactory;
    private readonly TimeProvider _timeProvider;
    private readonly ILocalDateProvider? _localDateProvider;
    private readonly FinanceNotifier? _notifier;

    public ExpenseService(
        IDbContextFactory<AppDbContext> dbFactory,
        TimeProvider? timeProvider = null,
        FinanceNotifier? notifier = null,
        ILocalDateProvider? localDateProvider = null)
    {
        _dbFactory = dbFactory;
        _timeProvider = timeProvider ?? TimeProvider.System;
        _notifier = notifier;
        _localDateProvider = localDateProvider;
    }

    public async Task<List<ExpenseCategoryDto>> GetCategoriesAsync(
        bool includeArchived = false,
        CancellationToken ct = default)
    {
        await using var db = await _dbFactory.CreateDbContextAsync(ct);
        var query = db.ExpenseCategories.AsNoTracking();
        if (!includeArchived)
        {
            query = query.Where(c => !c.IsArchived);
        }

        return await query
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
    }

    public async Task<ExpenseDto?> GetByIdAsync(int id, CancellationToken ct = default)
    {
        await using var db = await _dbFactory.CreateDbContextAsync(ct);
        var expense = await db.Expenses
            .AsNoTracking()
            .Include(e => e.Category)
            .FirstOrDefaultAsync(e => e.Id == id, ct);

        return expense == null ? null : MapExpense(expense);
    }

    public async Task<List<ExpenseDto>> GetExpensesAsync(
        ExpenseFilterQuery? filter = null,
        CancellationToken ct = default)
    {
        filter ??= new ExpenseFilterQuery();
        ValidateDateRange(filter.FromDate, filter.ToDate);

        await using var db = await _dbFactory.CreateDbContextAsync(ct);
        var query = db.Expenses
            .AsNoTracking()
            .Include(e => e.Category)
            .AsQueryable();

        if (filter.HasCustomDateRange)
        {
            if (filter.FromDate.HasValue)
            {
                var from = filter.FromDate.Value;
                query = query.Where(e => e.Date >= from);
            }

            if (filter.ToDate.HasValue)
            {
                var to = filter.ToDate.Value;
                query = query.Where(e => e.Date <= to);
            }
        }
        else if (filter.Year.HasValue && filter.Month.HasValue)
        {
            var (monthStart, monthEnd) = GetMonthBounds(filter.Year.Value, filter.Month.Value);
            query = query.Where(e => e.Date >= monthStart && e.Date <= monthEnd);
        }

        if (filter.CategoryId.HasValue)
        {
            var catId = filter.CategoryId.Value;
            query = query.Where(e => e.CategoryId == catId);
        }

        var rows = await query
            .OrderByDescending(e => e.Date)
            .ThenByDescending(e => e.CreatedAt)
            .ThenByDescending(e => e.Id)
            .ToListAsync(ct);

        if (!string.IsNullOrWhiteSpace(filter.Merchant))
        {
            var needle = filter.Merchant.Trim();
            rows = rows
                .Where(e => !string.IsNullOrEmpty(e.Merchant) &&
                            e.Merchant.Contains(needle, StringComparison.OrdinalIgnoreCase))
                .ToList();
        }

        return rows.Select(MapExpense).ToList();
    }

    public async Task<FinanceOverviewDto> GetOverviewAsync(
        int year,
        int month,
        ExpenseFilterQuery? filter = null,
        CancellationToken ct = default)
    {
        var (monthStart, monthEnd) = GetMonthBounds(year, month);
        filter ??= new ExpenseFilterQuery();
        ValidateDateRange(filter.FromDate, filter.ToDate);

        await using var db = await _dbFactory.CreateDbContextAsync(ct);

        var categories = await db.ExpenseCategories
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

        // Fetch all expenses for the selected month for accurate monthly summary & category breakdown
        var monthExpenses = await db.Expenses
            .AsNoTracking()
            .Include(e => e.Category)
            .Where(e => e.Date >= monthStart && e.Date <= monthEnd)
            .OrderByDescending(e => e.Date)
            .ThenByDescending(e => e.CreatedAt)
            .ThenByDescending(e => e.Id)
            .ToListAsync(ct);

        var monthTotal = monthExpenses.Sum(e => e.Amount);
        var monthCount = monthExpenses.Count;

        var breakdown = monthExpenses
            .GroupBy(e => e.CategoryId)
            .Select(g =>
            {
                var cat = g.First().Category;
                var total = g.Sum(x => x.Amount);
                var share = monthTotal > 0m
                    ? decimal.Round((total / monthTotal) * 100m, 1, MidpointRounding.AwayFromZero)
                    : 0m;
                return new CategorySpendingDto
                {
                    CategoryId = cat.Id,
                    CategoryKey = cat.Key,
                    CategoryName = cat.Name,
                    CategoryIconKey = cat.IconKey,
                    CategoryColorHex = cat.ColorHex,
                    TotalAmount = total,
                    ExpenseCount = g.Count(),
                    SharePercent = share
                };
            })
            .OrderByDescending(b => b.TotalAmount)
            .ThenBy(b => b.CategoryName)
            .ToList();

        // Compute filtered expense list (either custom date range or selected month + category/merchant filters)
        List<Expense> filteredEntities;
        if (filter.HasCustomDateRange)
        {
            var rangeQuery = db.Expenses
                .AsNoTracking()
                .Include(e => e.Category)
                .AsQueryable();

            if (filter.FromDate.HasValue)
            {
                var from = filter.FromDate.Value;
                rangeQuery = rangeQuery.Where(e => e.Date >= from);
            }

            if (filter.ToDate.HasValue)
            {
                var to = filter.ToDate.Value;
                rangeQuery = rangeQuery.Where(e => e.Date <= to);
            }

            if (filter.CategoryId.HasValue)
            {
                var catId = filter.CategoryId.Value;
                rangeQuery = rangeQuery.Where(e => e.CategoryId == catId);
            }

            filteredEntities = await rangeQuery
                .OrderByDescending(e => e.Date)
                .ThenByDescending(e => e.CreatedAt)
                .ThenByDescending(e => e.Id)
                .ToListAsync(ct);
        }
        else
        {
            filteredEntities = monthExpenses;
            if (filter.CategoryId.HasValue)
            {
                var catId = filter.CategoryId.Value;
                filteredEntities = filteredEntities.Where(e => e.CategoryId == catId).ToList();
            }
        }

        if (!string.IsNullOrWhiteSpace(filter.Merchant))
        {
            var needle = filter.Merchant.Trim();
            filteredEntities = filteredEntities
                .Where(e => !string.IsNullOrEmpty(e.Merchant) &&
                            e.Merchant.Contains(needle, StringComparison.OrdinalIgnoreCase))
                .ToList();
        }

        var activeMerchants = await QueryActiveMerchantSuggestionsInternalAsync(db, ct);
        var recentMerchants = activeMerchants.Select(m => m.Name).ToList();
        var pendingRecurringCount = await db.RecurringExpenseOccurrences
            .CountAsync(o => o.Status == RecurringOccurrenceStatus.Pending, ct);

        var targetKey = (year * 100) + month;
        var overallBudgetRow = await db.HouseholdBudgets
            .AsNoTracking()
            .Where(b => b.CategoryId == null && b.EffectiveFromKey <= targetKey)
            .OrderByDescending(b => b.EffectiveFromKey)
            .FirstOrDefaultAsync(ct);

        BudgetProgressDto? overallBudgetDto = overallBudgetRow != null && overallBudgetRow.IsActive
            ? BudgetService.BuildProgressDto(overallBudgetRow, monthTotal, 0m, null)
            : null;

        var filteredTotal = filteredEntities.Sum(e => e.Amount);

        return new FinanceOverviewDto
        {
            Year = year,
            Month = month,
            MonthTotalAmount = monthTotal,
            MonthExpenseCount = monthCount,
            FilteredTotalAmount = filteredTotal,
            FilteredExpenseCount = filteredEntities.Count,
            HasActiveFilters = filter.HasActiveFilters,
            CategoryBreakdown = breakdown,
            Expenses = filteredEntities.Select(MapExpense).ToList(),
            Categories = categories,
            RecentMerchants = recentMerchants,
            ActiveMerchants = activeMerchants,
            PendingRecurringCount = pendingRecurringCount,
            OverallBudget = overallBudgetDto
        };
    }

    public async Task<List<string>> GetMerchantSuggestionsAsync(
        string? query = null,
        int limit = 20,
        CancellationToken ct = default)
    {
        await using var db = await _dbFactory.CreateDbContextAsync(ct);
        return await QueryMerchantSuggestionsAsync(db, query, Math.Clamp(limit, 1, 100), ct);
    }

    public async Task<ExpenseDto> CreateExpenseAsync(ExpenseDraft draft, CancellationToken ct = default)
    {
        var validation = ExpenseValidator.Validate(draft);
        if (!validation.IsValid)
        {
            throw new ArgumentException(validation.FirstErrorMessage);
        }

        await WriteLock.WaitAsync(ct);
        try
        {
            await using var db = await _dbFactory.CreateDbContextAsync(ct);
            await using var tx = await db.Database.BeginTransactionAsync(ct);

            var category = await db.ExpenseCategories
                .AsNoTracking()
                .FirstOrDefaultAsync(c => c.Id == draft.CategoryId!.Value && !c.IsArchived, ct);
            if (category == null)
            {
                throw new ArgumentException("Den valda kategorin hittades inte eller är arkiverad.");
            }

            if (draft.PaidByFamilyMemberId.HasValue)
            {
                var memberExists = await db.FamilyMembers
                    .AsNoTracking()
                    .AnyAsync(m => m.Id == draft.PaidByFamilyMemberId.Value, ct);
                if (!memberExists)
                {
                    throw new ArgumentException("Den valda familjemedlemmen hittades inte.");
                }
            }

            var now = _timeProvider.GetUtcNow();
            var (resolvedMerchantId, resolvedMerchantDisplay) = await ResolveOrCreateMerchantForManualExpenseAsync(
                db,
                draft.Merchant,
                category.Id,
                now,
                ct);

            var entity = new Expense
            {
                Amount = decimal.Round(draft.Amount!.Value, 2, MidpointRounding.AwayFromZero),
                CurrencyCode = Expense.DefaultCurrencyCode,
                Date = draft.Date!.Value,
                Merchant = resolvedMerchantDisplay,
                MerchantId = resolvedMerchantId,
                CategoryId = category.Id,
                Notes = ExpenseValidator.NormalizeOptionalText(draft.Notes),
                Source = draft.Source,
                IsRecurringInstance = draft.IsRecurringInstance,
                PaidByFamilyMemberId = draft.PaidByFamilyMemberId,
                CreatedAt = now,
                UpdatedAt = now
            };

            db.Expenses.Add(entity);
            await db.SaveChangesAsync(ct);
            await tx.CommitAsync(ct);

            entity.Category = category;
            _notifier?.NotifyChanged();
            return MapExpense(entity);
        }
        finally
        {
            WriteLock.Release();
        }
    }

    public async Task<ExpenseDto> UpdateExpenseAsync(int id, ExpenseDraft draft, CancellationToken ct = default)
    {
        var validation = ExpenseValidator.Validate(draft);
        if (!validation.IsValid)
        {
            throw new ArgumentException(validation.FirstErrorMessage);
        }

        await WriteLock.WaitAsync(ct);
        try
        {
            await using var db = await _dbFactory.CreateDbContextAsync(ct);
            await using var tx = await db.Database.BeginTransactionAsync(ct);

            var entity = await db.Expenses.FirstOrDefaultAsync(e => e.Id == id, ct);
            if (entity == null)
            {
                throw new KeyNotFoundException("Utgiften hittades inte.");
            }

            var category = await db.ExpenseCategories
                .AsNoTracking()
                .FirstOrDefaultAsync(c => c.Id == draft.CategoryId!.Value, ct);
            if (category == null || (category.IsArchived && entity.CategoryId != category.Id))
            {
                throw new ArgumentException("Den valda kategorin hittades inte eller är arkiverad.");
            }

            if (draft.PaidByFamilyMemberId.HasValue)
            {
                var memberExists = await db.FamilyMembers
                    .AsNoTracking()
                    .AnyAsync(m => m.Id == draft.PaidByFamilyMemberId.Value, ct);
                if (!memberExists)
                {
                    throw new ArgumentException("Den valda familjemedlemmen hittades inte.");
                }
            }

            var now = _timeProvider.GetUtcNow();
            var (resolvedMerchantId, resolvedMerchantDisplay) = await ResolveOrCreateMerchantForManualExpenseAsync(
                db,
                draft.Merchant,
                category.Id,
                now,
                ct,
                existingArchivedMerchantId: entity.MerchantId);

            entity.Amount = decimal.Round(draft.Amount!.Value, 2, MidpointRounding.AwayFromZero);
            entity.Date = draft.Date!.Value;
            entity.Merchant = resolvedMerchantDisplay;
            entity.MerchantId = resolvedMerchantId;
            entity.CategoryId = category.Id;
            entity.Notes = ExpenseValidator.NormalizeOptionalText(draft.Notes);
            entity.PaidByFamilyMemberId = draft.PaidByFamilyMemberId;
            entity.UpdatedAt = now;

            await db.SaveChangesAsync(ct);
            await tx.CommitAsync(ct);

            entity.Category = category;
            _notifier?.NotifyChanged();
            return MapExpense(entity);
        }
        finally
        {
            WriteLock.Release();
        }
    }

    public async Task<bool> DeleteExpenseAsync(int id, CancellationToken ct = default)
    {
        await WriteLock.WaitAsync(ct);
        try
        {
            await using var db = await _dbFactory.CreateDbContextAsync(ct);

            var entity = await db.Expenses.FirstOrDefaultAsync(e => e.Id == id, ct);
            if (entity == null)
            {
                return false;
            }

            db.Expenses.Remove(entity);
            await db.SaveChangesAsync(ct);
            _notifier?.NotifyChanged();
            return true;
        }
        finally
        {
            WriteLock.Release();
        }
    }

    private static async Task<List<string>> QueryMerchantSuggestionsAsync(
        AppDbContext db,
        string? query,
        int limit,
        CancellationToken ct)
    {
        var merchantEntries = await db.Expenses
            .AsNoTracking()
            .Where(e => e.Merchant != null && e.Merchant != "")
            .Select(e => new { e.Merchant, e.Date })
            .ToListAsync(ct);

        var needle = string.IsNullOrWhiteSpace(query) ? null : query.Trim();

        return merchantEntries
            .Where(x => !string.IsNullOrWhiteSpace(x.Merchant))
            .GroupBy(x => x.Merchant!.Trim(), StringComparer.OrdinalIgnoreCase)
            .Select(g => new
            {
                DisplayName = g.OrderByDescending(x => x.Date).First().Merchant!.Trim(),
                Count = g.Count(),
                LastUsed = g.Max(x => x.Date)
            })
            .Where(x => needle == null || x.DisplayName.Contains(needle, StringComparison.OrdinalIgnoreCase))
            .OrderByDescending(x => x.Count)
            .ThenByDescending(x => x.LastUsed)
            .ThenBy(x => x.DisplayName, StringComparer.OrdinalIgnoreCase)
            .Take(limit)
            .Select(x => x.DisplayName)
            .ToList();
    }

    private static (DateOnly Start, DateOnly End) GetMonthBounds(int year, int month)
    {
        if (year < 2000 || year > 2100)
        {
            throw new ArgumentException("Ogiltigt år.");
        }

        if (month < 1 || month > 12)
        {
            throw new ArgumentException("Ogiltig månad.");
        }

        var start = new DateOnly(year, month, 1);
        var end = new DateOnly(year, month, DateTime.DaysInMonth(year, month));
        return (start, end);
    }

    private static void ValidateDateRange(DateOnly? fromDate, DateOnly? toDate)
    {
        if (fromDate.HasValue && toDate.HasValue && fromDate.Value > toDate.Value)
        {
            throw new ArgumentException("Från-datum kan inte vara efter till-datum.");
        }
    }

    private static ExpenseDto MapExpense(Expense entity) => new()
    {
        Id = entity.Id,
        Amount = entity.Amount,
        CurrencyCode = entity.CurrencyCode,
        Date = entity.Date,
        Merchant = entity.Merchant,
        MerchantId = entity.MerchantId,
        CategoryId = entity.CategoryId,
        CategoryKey = entity.Category?.Key ?? string.Empty,
        CategoryName = entity.Category?.Name ?? string.Empty,
        CategoryIconKey = entity.Category?.IconKey,
        CategoryColorHex = entity.Category?.ColorHex,
        Notes = entity.Notes,
        Source = entity.Source,
        IsRecurringInstance = entity.IsRecurringInstance,
        RecurringRuleId = entity.RecurringRuleId,
        PaidByFamilyMemberId = entity.PaidByFamilyMemberId,
        CreatedAt = entity.CreatedAt,
        UpdatedAt = entity.UpdatedAt
    };
}
