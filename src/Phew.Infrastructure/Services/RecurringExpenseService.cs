using Microsoft.EntityFrameworkCore;
using Phew.Core.Interfaces;
using Phew.Core.Models;
using Phew.Core.Services;
using Phew.Infrastructure.Data;
using Phew.Infrastructure.Push;

namespace Phew.Infrastructure.Services;

public sealed class RecurringExpenseService
{
    private readonly IDbContextFactory<AppDbContext> _dbFactory;
    private readonly TimeProvider _timeProvider;
    private readonly ILocalDateProvider? _localDateProvider;
    private readonly FinanceNotifier? _notifier;

    public RecurringExpenseService(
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

    public async Task<RecurringOverviewDto> GetOverviewAsync(CancellationToken ct = default)
    {
        var today = GetToday();
        await using var db = await _dbFactory.CreateDbContextAsync(ct);

        var rules = await db.RecurringExpenseRules
            .AsNoTracking()
            .Include(r => r.Category)
            .OrderBy(r => r.Status)
            .ThenBy(r => r.Name)
            .ToListAsync(ct);

        var pendingOccurrences = await db.RecurringExpenseOccurrences
            .AsNoTracking()
            .Include(o => o.RecurringRule)
                .ThenInclude(r => r.Category)
            .Where(o => o.Status == RecurringOccurrenceStatus.Pending)
            .OrderBy(o => o.ScheduledDate)
            .ThenBy(o => o.Id)
            .ToListAsync(ct);

        var pendingCountsByRule = pendingOccurrences
            .GroupBy(o => o.RecurringRuleId)
            .ToDictionary(g => g.Key, g => g.Count());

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

        var activeMerchants = await ExpenseService.QueryActiveMerchantSuggestionsInternalAsync(db, ct);

        var ruleDtos = new List<RecurringExpenseRuleDto>(rules.Count);
        var upcoming = new List<RecurringUpcomingPreviewDto>();
        decimal estimatedMonthlyTotal = 0m;
        int activeRuleCount = 0;
        var previewEnd = today.AddDays(45);

        foreach (var rule in rules)
        {
            DateOnly? nextDate = null;
            decimal monthlyEquivalent = 0m;

            if (rule.Status == RecurringExpenseStatus.Active)
            {
                activeRuleCount++;
                monthlyEquivalent = RecurringScheduleCalculator.CalculateMonthlyEquivalent(
                    rule.ExpectedAmount,
                    rule.Frequency,
                    rule.Interval);
                estimatedMonthlyTotal += monthlyEquivalent;

                var afterExclusive = rule.LastProcessedScheduledDate ?? today.AddDays(-1);
                nextDate = RecurringScheduleCalculator.GetNextScheduledDate(
                    rule.StartDate,
                    rule.EndDate,
                    rule.Frequency,
                    rule.Interval,
                    rule.PreferredDayOfMonth,
                    afterExclusive);

                var upcomingStart = afterExclusive.AddDays(1);
                if (upcomingStart <= previewEnd)
                {
                    var previewDates = RecurringScheduleCalculator.GetScheduledDatesInRange(
                        rule.StartDate,
                        rule.EndDate,
                        rule.Frequency,
                        rule.Interval,
                        rule.PreferredDayOfMonth,
                        upcomingStart,
                        previewEnd);

                    foreach (var d in previewDates.Take(3))
                    {
                        upcoming.Add(new RecurringUpcomingPreviewDto
                        {
                            RecurringRuleId = rule.Id,
                            RuleName = rule.Name,
                            ScheduledDate = d,
                            ExpectedAmount = rule.ExpectedAmount,
                            CategoryId = rule.CategoryId,
                            CategoryName = rule.Category?.Name ?? string.Empty,
                            CategoryIconKey = rule.Category?.IconKey,
                            CategoryColorHex = rule.Category?.ColorHex,
                            MerchantName = rule.MerchantName,
                            GenerationMode = rule.GenerationMode
                        });
                    }
                }
            }

            ruleDtos.Add(MapRule(rule, nextDate, monthlyEquivalent, pendingCountsByRule.GetValueOrDefault(rule.Id)));
        }

        return new RecurringOverviewDto
        {
            EstimatedMonthlyTotal = decimal.Round(estimatedMonthlyTotal, 2, MidpointRounding.AwayFromZero),
            ActiveRuleCount = activeRuleCount,
            PendingCount = pendingOccurrences.Count,
            Rules = ruleDtos,
            PendingOccurrences = pendingOccurrences.Select(MapOccurrence).ToList(),
            UpcomingOccurrences = upcoming.OrderBy(u => u.ScheduledDate).ThenBy(u => u.RuleName).ToList(),
            Categories = categories,
            ActiveMerchants = activeMerchants
        };
    }

    public async Task<List<RecurringExpenseOccurrenceDto>> GetRuleOccurrencesAsync(
        int ruleId,
        CancellationToken ct = default)
    {
        await using var db = await _dbFactory.CreateDbContextAsync(ct);
        var occurrences = await db.RecurringExpenseOccurrences
            .AsNoTracking()
            .Include(o => o.RecurringRule)
                .ThenInclude(r => r.Category)
            .Include(o => o.ResolvedCategory)
            .Where(o => o.RecurringRuleId == ruleId)
            .OrderByDescending(o => o.ScheduledDate)
            .ThenByDescending(o => o.Id)
            .Take(50)
            .ToListAsync(ct);

        return occurrences.Select(MapOccurrence).ToList();
    }

    public async Task<RecurringExpenseRuleDto> CreateRuleAsync(
        SaveRecurringExpenseRuleRequest request,
        CancellationToken ct = default)
    {
        var validation = RecurringExpenseValidator.ValidateRule(request);
        if (!validation.IsValid)
        {
            throw new ArgumentException(validation.FirstErrorMessage);
        }

        await ExpenseService.WriteLock.WaitAsync(ct);
        try
        {
            await using var db = await _dbFactory.CreateDbContextAsync(ct);
            await using var tx = await db.Database.BeginTransactionAsync(ct);

            var category = await db.ExpenseCategories
                .AsNoTracking()
                .FirstOrDefaultAsync(c => c.Id == request.CategoryId!.Value && !c.IsArchived, ct);
            if (category == null)
            {
                throw new ArgumentException("Den valda kategorin hittades inte eller är arkiverad.");
            }

            var now = _timeProvider.GetUtcNow();
            var (merchantId, merchantDisplay) = await ExpenseService.ResolveOrCreateMerchantForManualExpenseAsync(
                db,
                request.Merchant,
                category.Id,
                now,
                ct);

            var startDate = request.StartDate!.Value;
            var preferredDay = request.Frequency == RecurrenceFrequency.Weekly
                ? null
                : (int?)Math.Clamp(request.PreferredDayOfMonth ?? startDate.Day, 1, 31);

            var rule = new RecurringExpenseRule
            {
                Name = ExpenseValidator.NormalizeOptionalText(request.Name)!,
                MerchantId = merchantId,
                MerchantName = merchantDisplay,
                ExpectedAmount = decimal.Round(request.ExpectedAmount!.Value, 2, MidpointRounding.AwayFromZero),
                CurrencyCode = Expense.DefaultCurrencyCode,
                CategoryId = category.Id,
                StartDate = startDate,
                EndDate = request.EndDate,
                Frequency = request.Frequency,
                Interval = request.Interval,
                PreferredDayOfMonth = preferredDay,
                Notes = ExpenseValidator.NormalizeOptionalText(request.Notes),
                Status = RecurringExpenseStatus.Active,
                GenerationMode = request.GenerationMode,
                CreatedAt = now,
                UpdatedAt = now
            };

            db.RecurringExpenseRules.Add(rule);
            await db.SaveChangesAsync(ct);

            var today = GetToday();
            await ProcessRuleDueOccurrencesAsync(db, rule, today, now, ct);
            await db.SaveChangesAsync(ct);
            await tx.CommitAsync(ct);

            rule.Category = category;
            _notifier?.NotifyChanged();

            var nextDate = rule.Status == RecurringExpenseStatus.Active
                ? RecurringScheduleCalculator.GetNextScheduledDate(
                    rule.StartDate, rule.EndDate, rule.Frequency, rule.Interval, rule.PreferredDayOfMonth,
                    rule.LastProcessedScheduledDate ?? today.AddDays(-1))
                : null;
            var monthlyEq = rule.Status == RecurringExpenseStatus.Active
                ? RecurringScheduleCalculator.CalculateMonthlyEquivalent(rule.ExpectedAmount, rule.Frequency, rule.Interval)
                : 0m;

            return MapRule(rule, nextDate, monthlyEq, 0);
        }
        finally
        {
            ExpenseService.WriteLock.Release();
        }
    }

    public async Task<RecurringExpenseRuleDto> UpdateRuleAsync(
        int id,
        SaveRecurringExpenseRuleRequest request,
        CancellationToken ct = default)
    {
        var validation = RecurringExpenseValidator.ValidateRule(request);
        if (!validation.IsValid)
        {
            throw new ArgumentException(validation.FirstErrorMessage);
        }

        await ExpenseService.WriteLock.WaitAsync(ct);
        try
        {
            await using var db = await _dbFactory.CreateDbContextAsync(ct);
            await using var tx = await db.Database.BeginTransactionAsync(ct);

            var rule = await db.RecurringExpenseRules.FirstOrDefaultAsync(r => r.Id == id, ct);
            if (rule == null)
            {
                throw new KeyNotFoundException("Den återkommande regeln hittades inte.");
            }

            var category = await db.ExpenseCategories
                .AsNoTracking()
                .FirstOrDefaultAsync(c => c.Id == request.CategoryId!.Value, ct);
            if (category == null || (category.IsArchived && rule.CategoryId != category.Id))
            {
                throw new ArgumentException("Den valda kategorin hittades inte eller är arkiverad.");
            }

            var now = _timeProvider.GetUtcNow();
            var (merchantId, merchantDisplay) = await ExpenseService.ResolveOrCreateMerchantForManualExpenseAsync(
                db,
                request.Merchant,
                category.Id,
                now,
                ct,
                existingArchivedMerchantId: rule.MerchantId);

            var startDate = request.StartDate!.Value;
            var preferredDay = request.Frequency == RecurrenceFrequency.Weekly
                ? null
                : (int?)Math.Clamp(request.PreferredDayOfMonth ?? startDate.Day, 1, 31);

            rule.Name = ExpenseValidator.NormalizeOptionalText(request.Name)!;
            rule.MerchantId = merchantId;
            rule.MerchantName = merchantDisplay;
            rule.ExpectedAmount = decimal.Round(request.ExpectedAmount!.Value, 2, MidpointRounding.AwayFromZero);
            rule.CategoryId = category.Id;
            rule.StartDate = startDate;
            rule.EndDate = request.EndDate;
            rule.Frequency = request.Frequency;
            rule.Interval = request.Interval;
            rule.PreferredDayOfMonth = preferredDay;
            rule.Notes = ExpenseValidator.NormalizeOptionalText(request.Notes);
            rule.GenerationMode = request.GenerationMode;
            rule.UpdatedAt = now;

            var today = GetToday();
            if (rule.Status == RecurringExpenseStatus.Completed &&
                (!rule.EndDate.HasValue || rule.EndDate.Value >= today))
            {
                rule.Status = RecurringExpenseStatus.Active;
            }

            await db.SaveChangesAsync(ct);
            await tx.CommitAsync(ct);

            rule.Category = category;
            _notifier?.NotifyChanged();

            var nextDate = rule.Status == RecurringExpenseStatus.Active
                ? RecurringScheduleCalculator.GetNextScheduledDate(
                    rule.StartDate, rule.EndDate, rule.Frequency, rule.Interval, rule.PreferredDayOfMonth,
                    rule.LastProcessedScheduledDate ?? today.AddDays(-1))
                : null;
            var monthlyEq = rule.Status == RecurringExpenseStatus.Active
                ? RecurringScheduleCalculator.CalculateMonthlyEquivalent(rule.ExpectedAmount, rule.Frequency, rule.Interval)
                : 0m;

            return MapRule(rule, nextDate, monthlyEq, 0);
        }
        finally
        {
            ExpenseService.WriteLock.Release();
        }
    }

    public async Task<RecurringExpenseRuleDto> SetRuleStatusAsync(
        int id,
        RecurringExpenseStatus newStatus,
        CancellationToken ct = default)
    {
        await ExpenseService.WriteLock.WaitAsync(ct);
        try
        {
            await using var db = await _dbFactory.CreateDbContextAsync(ct);
            await using var tx = await db.Database.BeginTransactionAsync(ct);

            var rule = await db.RecurringExpenseRules
                .Include(r => r.Category)
                .FirstOrDefaultAsync(r => r.Id == id, ct);
            if (rule == null)
            {
                throw new KeyNotFoundException("Den återkommande regeln hittades inte.");
            }

            var now = _timeProvider.GetUtcNow();
            var today = GetToday();

            rule.Status = newStatus;
            rule.UpdatedAt = now;

            if (newStatus == RecurringExpenseStatus.Active)
            {
                await ProcessRuleDueOccurrencesAsync(db, rule, today, now, ct);
            }

            await db.SaveChangesAsync(ct);
            await tx.CommitAsync(ct);

            _notifier?.NotifyChanged();

            var nextDate = rule.Status == RecurringExpenseStatus.Active
                ? RecurringScheduleCalculator.GetNextScheduledDate(
                    rule.StartDate, rule.EndDate, rule.Frequency, rule.Interval, rule.PreferredDayOfMonth,
                    rule.LastProcessedScheduledDate ?? today.AddDays(-1))
                : null;
            var monthlyEq = rule.Status == RecurringExpenseStatus.Active
                ? RecurringScheduleCalculator.CalculateMonthlyEquivalent(rule.ExpectedAmount, rule.Frequency, rule.Interval)
                : 0m;

            return MapRule(rule, nextDate, monthlyEq, 0);
        }
        finally
        {
            ExpenseService.WriteLock.Release();
        }
    }

    public async Task<bool> DeleteRuleAsync(int id, CancellationToken ct = default)
    {
        await ExpenseService.WriteLock.WaitAsync(ct);
        try
        {
            await using var db = await _dbFactory.CreateDbContextAsync(ct);
            await using var tx = await db.Database.BeginTransactionAsync(ct);

            var rule = await db.RecurringExpenseRules.FirstOrDefaultAsync(r => r.Id == id, ct);
            if (rule == null)
            {
                return false;
            }

            // Preserve all historical Expense records while detaching the rule reference.
            await db.Expenses
                .Where(e => e.RecurringRuleId == id)
                .ExecuteUpdateAsync(s => s.SetProperty(e => e.RecurringRuleId, (int?)null), ct);

            db.RecurringExpenseRules.Remove(rule);
            await db.SaveChangesAsync(ct);
            await tx.CommitAsync(ct);

            _notifier?.NotifyChanged();
            return true;
        }
        finally
        {
            ExpenseService.WriteLock.Release();
        }
    }

    public async Task<ExpenseDto> ConfirmOccurrenceAsync(
        int occurrenceId,
        ConfirmRecurringOccurrenceRequest request,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        await ExpenseService.WriteLock.WaitAsync(ct);
        try
        {
            await using var db = await _dbFactory.CreateDbContextAsync(ct);
            await using var tx = await db.Database.BeginTransactionAsync(ct);

            var occ = await db.RecurringExpenseOccurrences
                .Include(o => o.RecurringRule)
                .FirstOrDefaultAsync(o => o.Id == occurrenceId, ct);
            if (occ == null)
            {
                throw new KeyNotFoundException("Förekomsten hittades inte.");
            }

            if (occ.Status != RecurringOccurrenceStatus.Pending)
            {
                throw new InvalidOperationException("Den här förekomsten har redan behandlats.");
            }

            var draft = new ExpenseDraft
            {
                Amount = request.Amount ?? occ.ExpectedAmount,
                Date = request.Date ?? occ.ScheduledDate,
                CategoryId = request.CategoryId ?? occ.RecurringRule.CategoryId,
                Merchant = request.Merchant ?? occ.RecurringRule.MerchantName,
                Notes = request.Notes ?? occ.RecurringRule.Notes,
                Source = ExpenseSource.Recurring,
                IsRecurringInstance = true
            };

            var validation = ExpenseValidator.Validate(draft);
            if (!validation.IsValid)
            {
                throw new ArgumentException(validation.FirstErrorMessage);
            }

            var category = await db.ExpenseCategories
                .AsNoTracking()
                .FirstOrDefaultAsync(c => c.Id == draft.CategoryId!.Value && !c.IsArchived, ct);
            if (category == null)
            {
                throw new ArgumentException("Den valda kategorin hittades inte eller är arkiverad.");
            }

            var now = _timeProvider.GetUtcNow();
            var (merchantId, merchantDisplay) = await ExpenseService.ResolveOrCreateMerchantForManualExpenseAsync(
                db,
                draft.Merchant,
                category.Id,
                now,
                ct,
                existingArchivedMerchantId: occ.RecurringRule.MerchantId);

            var expense = new Expense
            {
                Amount = decimal.Round(draft.Amount!.Value, 2, MidpointRounding.AwayFromZero),
                CurrencyCode = Expense.DefaultCurrencyCode,
                Date = draft.Date!.Value,
                Merchant = merchantDisplay,
                MerchantId = merchantId,
                CategoryId = category.Id,
                Notes = ExpenseValidator.NormalizeOptionalText(draft.Notes),
                Source = ExpenseSource.Recurring,
                IsRecurringInstance = true,
                RecurringRuleId = occ.RecurringRuleId,
                CreatedAt = now,
                UpdatedAt = now
            };

            db.Expenses.Add(expense);
            await db.SaveChangesAsync(ct);

            occ.Status = RecurringOccurrenceStatus.Confirmed;
            occ.ExpenseId = expense.Id;
            occ.ResolvedAmount = expense.Amount;
            occ.ResolvedDate = expense.Date;
            occ.ResolvedCategoryId = expense.CategoryId;
            occ.ResolvedMerchantId = expense.MerchantId;
            occ.ResolvedMerchantName = expense.Merchant;
            occ.ResolvedNotes = expense.Notes;
            occ.ConfirmedAt = now;
            occ.UpdatedAt = now;

            await db.SaveChangesAsync(ct);
            await tx.CommitAsync(ct);

            expense.Category = category;
            _notifier?.NotifyChanged();

            return new ExpenseDto
            {
                Id = expense.Id,
                Amount = expense.Amount,
                CurrencyCode = expense.CurrencyCode,
                Date = expense.Date,
                Merchant = expense.Merchant,
                MerchantId = expense.MerchantId,
                CategoryId = expense.CategoryId,
                CategoryKey = category.Key,
                CategoryName = category.Name,
                CategoryIconKey = category.IconKey,
                CategoryColorHex = category.ColorHex,
                Notes = expense.Notes,
                Source = expense.Source,
                IsRecurringInstance = expense.IsRecurringInstance,
                RecurringRuleId = expense.RecurringRuleId,
                CreatedAt = expense.CreatedAt,
                UpdatedAt = expense.UpdatedAt
            };
        }
        finally
        {
            ExpenseService.WriteLock.Release();
        }
    }

    public async Task<RecurringExpenseOccurrenceDto> SkipOccurrenceAsync(
        int occurrenceId,
        CancellationToken ct = default)
    {
        await ExpenseService.WriteLock.WaitAsync(ct);
        try
        {
            await using var db = await _dbFactory.CreateDbContextAsync(ct);
            await using var tx = await db.Database.BeginTransactionAsync(ct);

            var occ = await db.RecurringExpenseOccurrences
                .Include(o => o.RecurringRule)
                    .ThenInclude(r => r.Category)
                .FirstOrDefaultAsync(o => o.Id == occurrenceId, ct);
            if (occ == null)
            {
                throw new KeyNotFoundException("Förekomsten hittades inte.");
            }

            if (occ.Status != RecurringOccurrenceStatus.Pending)
            {
                throw new InvalidOperationException("Den här förekomsten har redan behandlats.");
            }

            var now = _timeProvider.GetUtcNow();
            occ.Status = RecurringOccurrenceStatus.Skipped;
            occ.UpdatedAt = now;

            await db.SaveChangesAsync(ct);
            await tx.CommitAsync(ct);

            _notifier?.NotifyChanged();
            return MapOccurrence(occ);
        }
        finally
        {
            ExpenseService.WriteLock.Release();
        }
    }

    /// <summary>
    /// Idempotent, transaction-safe background processor that generates due automatic expenses
    /// and pending manual confirmation reminders up to today's local date.
    /// </summary>
    public async Task<int> ProcessDueOccurrencesAsync(CancellationToken ct = default)
    {
        await ExpenseService.WriteLock.WaitAsync(ct);
        try
        {
            await using var db = await _dbFactory.CreateDbContextAsync(ct);
            await using var tx = await db.Database.BeginTransactionAsync(ct);

            var today = GetToday();
            var now = _timeProvider.GetUtcNow();

            var activeRules = await db.RecurringExpenseRules
                .Where(r => r.Status == RecurringExpenseStatus.Active && r.StartDate <= today)
                .OrderBy(r => r.Id)
                .ToListAsync(ct);

            var totalGenerated = 0;
            foreach (var rule in activeRules)
            {
                totalGenerated += await ProcessRuleDueOccurrencesAsync(db, rule, today, now, ct);
            }

            if (db.ChangeTracker.HasChanges())
            {
                await db.SaveChangesAsync(ct);
            }

            await tx.CommitAsync(ct);

            if (totalGenerated > 0)
            {
                _notifier?.NotifyChanged();
            }

            return totalGenerated;
        }
        finally
        {
            ExpenseService.WriteLock.Release();
        }
    }

    private static async Task<int> ProcessRuleDueOccurrencesAsync(
        AppDbContext db,
        RecurringExpenseRule rule,
        DateOnly today,
        DateTimeOffset now,
        CancellationToken ct)
    {
        if (rule.Status != RecurringExpenseStatus.Active)
        {
            return 0;
        }

        var (windowStart, windowEnd) = RecurringScheduleCalculator.GetCatchUpWindow(
            rule.StartDate,
            rule.EndDate,
            rule.LastProcessedScheduledDate,
            today);

        if (windowStart > windowEnd)
        {
            if (rule.EndDate.HasValue && rule.EndDate.Value < today)
            {
                var nextAfterEnd = RecurringScheduleCalculator.GetNextScheduledDate(
                    rule.StartDate, rule.EndDate, rule.Frequency, rule.Interval, rule.PreferredDayOfMonth,
                    rule.LastProcessedScheduledDate ?? rule.EndDate.Value);
                if (nextAfterEnd == null)
                {
                    rule.Status = RecurringExpenseStatus.Completed;
                    rule.UpdatedAt = now;
                }
            }

            return 0;
        }

        var dueDates = RecurringScheduleCalculator.GetScheduledDatesInRange(
            rule.StartDate,
            rule.EndDate,
            rule.Frequency,
            rule.Interval,
            rule.PreferredDayOfMonth,
            windowStart,
            windowEnd);

        var generatedCount = 0;

        if (dueDates.Count > 0)
        {
            var existingDates = await db.RecurringExpenseOccurrences
                .Where(o => o.RecurringRuleId == rule.Id && dueDates.Contains(o.ScheduledDate))
                .Select(o => o.ScheduledDate)
                .ToListAsync(ct);
            var existingSet = existingDates.ToHashSet();

            foreach (var scheduledDate in dueDates)
            {
                if (existingSet.Contains(scheduledDate))
                {
                    continue;
                }

                if (rule.GenerationMode == RecurringGenerationMode.Automatic)
                {
                    var expense = new Expense
                    {
                        Amount = rule.ExpectedAmount,
                        CurrencyCode = rule.CurrencyCode,
                        Date = scheduledDate,
                        Merchant = rule.MerchantName,
                        MerchantId = rule.MerchantId,
                        CategoryId = rule.CategoryId,
                        Notes = rule.Notes,
                        Source = ExpenseSource.Recurring,
                        IsRecurringInstance = true,
                        RecurringRuleId = rule.Id,
                        CreatedAt = now,
                        UpdatedAt = now
                    };

                    var occurrence = new RecurringExpenseOccurrence
                    {
                        RecurringRuleId = rule.Id,
                        ScheduledDate = scheduledDate,
                        Status = RecurringOccurrenceStatus.Confirmed,
                        ExpectedAmount = rule.ExpectedAmount,
                        ResolvedAmount = expense.Amount,
                        ResolvedDate = scheduledDate,
                        ResolvedCategoryId = rule.CategoryId,
                        ResolvedMerchantId = rule.MerchantId,
                        ResolvedMerchantName = rule.MerchantName,
                        ResolvedNotes = rule.Notes,
                        Expense = expense,
                        CreatedAt = now,
                        UpdatedAt = now,
                        ConfirmedAt = now
                    };

                    db.Expenses.Add(expense);
                    db.RecurringExpenseOccurrences.Add(occurrence);
                }
                else
                {
                    var occurrence = new RecurringExpenseOccurrence
                    {
                        RecurringRuleId = rule.Id,
                        ScheduledDate = scheduledDate,
                        Status = RecurringOccurrenceStatus.Pending,
                        ExpectedAmount = rule.ExpectedAmount,
                        CreatedAt = now,
                        UpdatedAt = now
                    };

                    db.RecurringExpenseOccurrences.Add(occurrence);
                }

                generatedCount++;
            }
        }

        if (!rule.LastProcessedScheduledDate.HasValue || windowEnd > rule.LastProcessedScheduledDate.Value)
        {
            rule.LastProcessedScheduledDate = windowEnd;
            rule.UpdatedAt = now;
        }

        if (rule.EndDate.HasValue && rule.EndDate.Value <= today)
        {
            var next = RecurringScheduleCalculator.GetNextScheduledDate(
                rule.StartDate, rule.EndDate, rule.Frequency, rule.Interval, rule.PreferredDayOfMonth,
                windowEnd);
            if (next == null)
            {
                rule.Status = RecurringExpenseStatus.Completed;
                rule.UpdatedAt = now;
            }
        }

        return generatedCount;
    }

    private DateOnly GetToday() =>
        _localDateProvider?.GetLocalToday() ?? SwedishLocalDateProvider.GetSwedishToday(_timeProvider);

    private static RecurringExpenseRuleDto MapRule(
        RecurringExpenseRule rule,
        DateOnly? nextDate,
        decimal monthlyEquivalent,
        int pendingCount) => new()
    {
        Id = rule.Id,
        Name = rule.Name,
        MerchantId = rule.MerchantId,
        MerchantName = rule.MerchantName,
        ExpectedAmount = rule.ExpectedAmount,
        CurrencyCode = rule.CurrencyCode,
        CategoryId = rule.CategoryId,
        CategoryName = rule.Category?.Name ?? string.Empty,
        CategoryIconKey = rule.Category?.IconKey,
        CategoryColorHex = rule.Category?.ColorHex,
        StartDate = rule.StartDate,
        EndDate = rule.EndDate,
        Frequency = rule.Frequency,
        Interval = rule.Interval,
        PreferredDayOfMonth = rule.PreferredDayOfMonth,
        Notes = rule.Notes,
        Status = rule.Status,
        GenerationMode = rule.GenerationMode,
        LastProcessedScheduledDate = rule.LastProcessedScheduledDate,
        NextOccurrenceDate = nextDate,
        MonthlyEquivalentAmount = monthlyEquivalent,
        PendingOccurrenceCount = pendingCount,
        CreatedAt = rule.CreatedAt,
        UpdatedAt = rule.UpdatedAt
    };

    private static RecurringExpenseOccurrenceDto MapOccurrence(RecurringExpenseOccurrence occ)
    {
        var category = occ.ResolvedCategory ?? occ.RecurringRule?.Category;
        return new RecurringExpenseOccurrenceDto
        {
            Id = occ.Id,
            RecurringRuleId = occ.RecurringRuleId,
            RuleName = occ.RecurringRule?.Name ?? string.Empty,
            GenerationMode = occ.RecurringRule?.GenerationMode ?? RecurringGenerationMode.Automatic,
            ScheduledDate = occ.ScheduledDate,
            Status = occ.Status,
            ExpectedAmount = occ.ExpectedAmount,
            ResolvedAmount = occ.ResolvedAmount,
            ResolvedDate = occ.ResolvedDate,
            CategoryId = occ.ResolvedCategoryId ?? occ.RecurringRule?.CategoryId ?? 0,
            CategoryName = category?.Name ?? string.Empty,
            CategoryIconKey = category?.IconKey,
            CategoryColorHex = category?.ColorHex,
            MerchantId = occ.ResolvedMerchantId ?? occ.RecurringRule?.MerchantId,
            MerchantName = occ.ResolvedMerchantName ?? occ.RecurringRule?.MerchantName,
            Notes = occ.ResolvedNotes ?? occ.RecurringRule?.Notes,
            ExpenseId = occ.ExpenseId,
            CreatedAt = occ.CreatedAt,
            UpdatedAt = occ.UpdatedAt,
            ConfirmedAt = occ.ConfirmedAt
        };
    }
}
