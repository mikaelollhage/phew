using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Phew.Core.Interfaces;
using Phew.Core.Models;
using Phew.Core.Services;
using Phew.Infrastructure.Services;
using Phew.Tests.Infrastructure;

namespace Phew.Tests.Finance;

public class RecurringExpenseTests : IDisposable
{
    private readonly TestDbContextFactory _dbFactory;
    private readonly FakeTimeProvider _timeProvider;
    private readonly FakeLocalDateProvider _localDateProvider;
    private readonly FinanceNotifier _notifier;

    public RecurringExpenseTests()
    {
        _dbFactory = new TestDbContextFactory();
        _timeProvider = new FakeTimeProvider(new DateTimeOffset(2026, 12, 19, 10, 0, 0, TimeSpan.Zero));
        _localDateProvider = new FakeLocalDateProvider(new DateOnly(2026, 12, 19));
        _notifier = new FinanceNotifier();
    }

    public void Dispose()
    {
        _dbFactory.Dispose();
    }

    [Fact]
    public void ScheduleCalculator_HandlesMonthEndClamping_LeapYears_AndYearTransitions()
    {
        // Monthly on the 31st across Jan -> Feb -> Mar -> Apr -> May
        var jan31 = new DateOnly(2026, 1, 31);
        RecurringScheduleCalculator.GetOccurrenceDate(jan31, RecurrenceFrequency.Monthly, 1, 31, 0)
            .Should().Be(new DateOnly(2026, 1, 31));
        RecurringScheduleCalculator.GetOccurrenceDate(jan31, RecurrenceFrequency.Monthly, 1, 31, 1)
            .Should().Be(new DateOnly(2026, 2, 28));
        RecurringScheduleCalculator.GetOccurrenceDate(jan31, RecurrenceFrequency.Monthly, 1, 31, 2)
            .Should().Be(new DateOnly(2026, 3, 31));
        RecurringScheduleCalculator.GetOccurrenceDate(jan31, RecurrenceFrequency.Monthly, 1, 31, 3)
            .Should().Be(new DateOnly(2026, 4, 30));

        // Yearly on Feb 29 (leap year 2024 -> 2025 -> 2028)
        var leapDay = new DateOnly(2024, 2, 29);
        RecurringScheduleCalculator.GetOccurrenceDate(leapDay, RecurrenceFrequency.Yearly, 1, 29, 0)
            .Should().Be(new DateOnly(2024, 2, 29));
        RecurringScheduleCalculator.GetOccurrenceDate(leapDay, RecurrenceFrequency.Yearly, 1, 29, 1)
            .Should().Be(new DateOnly(2025, 2, 28));
        RecurringScheduleCalculator.GetOccurrenceDate(leapDay, RecurrenceFrequency.Yearly, 1, 29, 4)
            .Should().Be(new DateOnly(2028, 2, 29));

        // Weekly across year boundary (Dec 28, 2026 -> Jan 4, 2027)
        var dec28 = new DateOnly(2026, 12, 28);
        RecurringScheduleCalculator.GetOccurrenceDate(dec28, RecurrenceFrequency.Weekly, 1, null, 0)
            .Should().Be(new DateOnly(2026, 12, 28));
        RecurringScheduleCalculator.GetOccurrenceDate(dec28, RecurrenceFrequency.Weekly, 1, null, 1)
            .Should().Be(new DateOnly(2027, 1, 4));

        // Quarterly with interval 1 across year boundary
        var nov15 = new DateOnly(2026, 11, 15);
        RecurringScheduleCalculator.GetOccurrenceDate(nov15, RecurrenceFrequency.Quarterly, 1, 15, 1)
            .Should().Be(new DateOnly(2027, 2, 15));

        // Bi-weekly (interval = 2)
        RecurringScheduleCalculator.GetOccurrenceDate(dec28, RecurrenceFrequency.Weekly, 2, null, 1)
            .Should().Be(new DateOnly(2027, 1, 11));
    }

    [Fact]
    public async Task AutomaticMode_CreatesExpenseAndUpdatesDashboardAndNotifiesSse()
    {
        var recurringService = CreateRecurringService();
        var expenseService = CreateExpenseService();
        var housingId = await GetCategoryIdAsync("housing");

        long notifiedCount = 0;
        _notifier.OnChanged += _ => Interlocked.Increment(ref notifiedCount);

        var created = await recurringService.CreateRuleAsync(new SaveRecurringExpenseRuleRequest
        {
            Name = "Bolån",
            ExpectedAmount = 9500m,
            CategoryId = housingId,
            Merchant = "Swedbank",
            StartDate = new DateOnly(2026, 12, 19),
            Frequency = RecurrenceFrequency.Monthly,
            Interval = 1,
            PreferredDayOfMonth = 19,
            GenerationMode = RecurringGenerationMode.Automatic
        });

        created.Id.Should().BeGreaterThan(0);
        Interlocked.Read(ref notifiedCount).Should().BeGreaterThan(0);

        // Idempotent re-run must not duplicate
        var extra = await recurringService.ProcessDueOccurrencesAsync();
        extra.Should().Be(0);

        var overview = await expenseService.GetOverviewAsync(2026, 12);
        overview.MonthTotalAmount.Should().Be(9500m);
        overview.MonthExpenseCount.Should().Be(1);
        overview.Expenses.Should().ContainSingle(e =>
            e.Source == ExpenseSource.Recurring &&
            e.IsRecurringInstance &&
            e.RecurringRuleId == created.Id &&
            e.Merchant == "Swedbank" &&
            e.Amount == 9500m);
        overview.CategoryBreakdown.Should().ContainSingle(b => b.CategoryId == housingId && b.TotalAmount == 9500m);
    }

    [Fact]
    public async Task ManualConfirmation_PendingDoesNotCountInTotals_UntilConfirmedWithEditedAmount()
    {
        var recurringService = CreateRecurringService();
        var expenseService = CreateExpenseService();
        var housingId = await GetCategoryIdAsync("housing");

        await recurringService.CreateRuleAsync(new SaveRecurringExpenseRuleRequest
        {
            Name = "Elräkning",
            ExpectedAmount = 1200m,
            CategoryId = housingId,
            Merchant = "Vattenfall",
            StartDate = new DateOnly(2026, 12, 19),
            Frequency = RecurrenceFrequency.Monthly,
            Interval = 1,
            GenerationMode = RecurringGenerationMode.ManualConfirmation
        });

        // Pending occurrence must NOT count in expense totals
        var overviewBefore = await expenseService.GetOverviewAsync(2026, 12);
        overviewBefore.MonthTotalAmount.Should().Be(0m);
        overviewBefore.MonthExpenseCount.Should().Be(0);
        overviewBefore.PendingRecurringCount.Should().Be(1);

        var recOverview = await recurringService.GetOverviewAsync();
        recOverview.PendingOccurrences.Should().ContainSingle();
        var pendingOcc = recOverview.PendingOccurrences[0];

        // Confirm with a different actual amount and date
        var confirmedExpense = await recurringService.ConfirmOccurrenceAsync(pendingOcc.Id, new ConfirmRecurringOccurrenceRequest
        {
            Amount = 1485.50m,
            Date = new DateOnly(2026, 12, 20),
            CategoryId = housingId,
            Merchant = "Vattenfall",
            Notes = "Kall december"
        });

        confirmedExpense.Amount.Should().Be(1485.50m);
        confirmedExpense.Date.Should().Be(new DateOnly(2026, 12, 20));
        confirmedExpense.Source.Should().Be(ExpenseSource.Recurring);
        confirmedExpense.IsRecurringInstance.Should().BeTrue();

        var overviewAfter = await expenseService.GetOverviewAsync(2026, 12);
        overviewAfter.MonthTotalAmount.Should().Be(1485.50m);
        overviewAfter.MonthExpenseCount.Should().Be(1);
        overviewAfter.PendingRecurringCount.Should().Be(0);
    }

    [Fact]
    public async Task EditingAndDeletingRule_DoesNotAlterOrDeleteHistoricalExpenses()
    {
        var recurringService = CreateRecurringService();
        var expenseService = CreateExpenseService();
        var housingId = await GetCategoryIdAsync("housing");

        var rule = await recurringService.CreateRuleAsync(new SaveRecurringExpenseRuleRequest
        {
            Name = "Bredband",
            ExpectedAmount = 399m,
            CategoryId = housingId,
            Merchant = "Bahnhof",
            StartDate = new DateOnly(2026, 12, 19),
            Frequency = RecurrenceFrequency.Monthly,
            Interval = 1,
            GenerationMode = RecurringGenerationMode.Automatic
        });

        // Edit the rule going forward
        await recurringService.UpdateRuleAsync(rule.Id, new SaveRecurringExpenseRuleRequest
        {
            Name = "Bredband Fiber",
            ExpectedAmount = 449m,
            CategoryId = housingId,
            Merchant = "Bahnhof",
            StartDate = new DateOnly(2026, 12, 19),
            Frequency = RecurrenceFrequency.Monthly,
            Interval = 1,
            GenerationMode = RecurringGenerationMode.Automatic
        });

        var expensesAfterEdit = await expenseService.GetExpensesAsync(new ExpenseFilterQuery { Year = 2026, Month = 12 });
        expensesAfterEdit.Should().ContainSingle(e => e.Amount == 399m);

        // Edit the individual expense independently
        await expenseService.UpdateExpenseAsync(expensesAfterEdit[0].Id, new ExpenseDraft
        {
            Amount = 350m,
            Date = new DateOnly(2026, 12, 19),
            CategoryId = housingId,
            Merchant = "Bahnhof",
            Notes = "Kampanjrabatt"
        });

        var recOverview = await recurringService.GetOverviewAsync();
        recOverview.Rules.Single(r => r.Id == rule.Id).ExpectedAmount.Should().Be(449m);

        // Delete the rule -> historical expense must survive with RecurringRuleId = null
        var deleted = await recurringService.DeleteRuleAsync(rule.Id);
        deleted.Should().BeTrue();

        var expensesAfterDelete = await expenseService.GetExpensesAsync(new ExpenseFilterQuery { Year = 2026, Month = 12 });
        expensesAfterDelete.Should().ContainSingle(e => e.Amount == 350m && e.RecurringRuleId == null);
    }

    [Fact]
    public async Task PauseResumeAndCompletion_AndMissedOccurrenceCatchUpWindow()
    {
        var recurringService = CreateRecurringService();
        var expenseService = CreateExpenseService();
        var subId = await GetCategoryIdAsync("subscriptions");

        // Rule starting 90 days ago -> bounded by MaxCatchUpDays (31 days), avoids flooding old months
        var ninetyDaysAgo = _localDateProvider.GetLocalToday().AddDays(-90);
        var rule = await recurringService.CreateRuleAsync(new SaveRecurringExpenseRuleRequest
        {
            Name = "Spotify",
            ExpectedAmount = 119m,
            CategoryId = subId,
            Merchant = "Spotify",
            StartDate = ninetyDaysAgo,
            Frequency = RecurrenceFrequency.Monthly,
            Interval = 1,
            PreferredDayOfMonth = ninetyDaysAgo.Day,
            GenerationMode = RecurringGenerationMode.Automatic
        });

        using (var db = _dbFactory.CreateDbContext())
        {
            var generated = await db.Expenses.Where(e => e.RecurringRuleId == rule.Id).ToListAsync();
            generated.Count.Should().BeLessThanOrEqualTo(2); // Bounded to 31-day catch-up window
        }

        // Pause rule and advance date past next month -> nothing generated while paused
        await recurringService.SetRuleStatusAsync(rule.Id, RecurringExpenseStatus.Paused);
        _localDateProvider.Today = _localDateProvider.Today.AddMonths(1);
        (await recurringService.ProcessDueOccurrencesAsync()).Should().Be(0);

        // Resume rule -> generates only the new occurrence, never duplicates earlier ones
        await recurringService.SetRuleStatusAsync(rule.Id, RecurringExpenseStatus.Active);
        using (var db = _dbFactory.CreateDbContext())
        {
            var occDates = await db.RecurringExpenseOccurrences
                .Where(o => o.RecurringRuleId == rule.Id)
                .Select(o => o.ScheduledDate)
                .ToListAsync();
            occDates.Should().OnlyHaveUniqueItems();
        }
    }

    [Fact]
    public async Task ConcurrentProcessing_AndRestartPersistence_NeverDuplicateOccurrences()
    {
        var service1 = CreateRecurringService();
        var subId = await GetCategoryIdAsync("subscriptions");

        // Create a rule starting in the future (tomorrow)
        var tomorrow = _localDateProvider.GetLocalToday().AddDays(1);
        var rule = await service1.CreateRuleAsync(new SaveRecurringExpenseRuleRequest
        {
            Name = "Försäkring",
            ExpectedAmount = 650m,
            CategoryId = subId,
            Merchant = "If",
            StartDate = tomorrow,
            EndDate = tomorrow,
            Frequency = RecurrenceFrequency.Monthly,
            Interval = 1,
            GenerationMode = RecurringGenerationMode.Automatic
        });

        // Advance to tomorrow and simulate a restart + concurrent scheduler executions
        _localDateProvider.Today = tomorrow;
        var service2 = CreateRecurringService();
        var service3 = CreateRecurringService();

        await Task.WhenAll(
            service2.ProcessDueOccurrencesAsync(),
            service3.ProcessDueOccurrencesAsync(),
            service1.ProcessDueOccurrencesAsync());

        using var db = _dbFactory.CreateDbContext();
        var expenses = await db.Expenses.Where(e => e.RecurringRuleId == rule.Id).ToListAsync();
        expenses.Should().ContainSingle();

        // Since EndDate == tomorrow, rule should automatically transition to Completed
        var reloadedRule = await db.RecurringExpenseRules.SingleAsync(r => r.Id == rule.Id);
        reloadedRule.Status.Should().Be(RecurringExpenseStatus.Completed);
    }

    private RecurringExpenseService CreateRecurringService() =>
        new(_dbFactory, _timeProvider, _notifier, _localDateProvider);

    private ExpenseService CreateExpenseService() =>
        new(_dbFactory, _timeProvider, _notifier, _localDateProvider);

    private async Task<int> GetCategoryIdAsync(string key)
    {
        using var db = _dbFactory.CreateDbContext();
        var cat = await db.ExpenseCategories.FirstOrDefaultAsync(c => c.Key == key);
        if (cat == null)
        {
            cat = new ExpenseCategory
            {
                Key = key,
                Name = key,
                SortOrder = 1,
                IsSystem = true,
                CreatedAt = _timeProvider.GetUtcNow(),
                UpdatedAt = _timeProvider.GetUtcNow()
            };
            db.ExpenseCategories.Add(cat);
            await db.SaveChangesAsync();
        }
        return cat.Id;
    }

    private sealed class FakeTimeProvider(DateTimeOffset initialUtcNow) : TimeProvider
    {
        private DateTimeOffset _utcNow = initialUtcNow;
        public override DateTimeOffset GetUtcNow() => _utcNow;
    }

    private sealed class FakeLocalDateProvider(DateOnly today) : ILocalDateProvider
    {
        public DateOnly Today { get; set; } = today;
        public DateOnly GetLocalToday() => Today;
        public void SetClientLocalDate(DateOnly date) => Today = date;
    }
}
