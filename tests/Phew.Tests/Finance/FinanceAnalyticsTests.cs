using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Phew.Core.Interfaces;
using Phew.Core.Models;
using Phew.Core.Services;
using Phew.Infrastructure.Services;
using Phew.Tests.Infrastructure;

namespace Phew.Tests.Finance;

public class FinanceAnalyticsTests : IDisposable
{
    private readonly TestDbContextFactory _dbFactory;
    private readonly FakeTimeProvider _timeProvider;
    private readonly FakeLocalDateProvider _localDateProvider;
    private readonly FinanceNotifier _notifier;

    public FinanceAnalyticsTests()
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
    public async Task GetAnalyticsAsync_ComputesTotalsComparisonsRecurringSplitAndExcludesPendingReminders()
    {
        var housingId = await EnsureCategoryAsync("housing", "Boende");
        var groceriesId = await EnsureCategoryAsync("groceries", "Mat & livsmedel");

        var expenseService = new ExpenseService(_dbFactory, _timeProvider, _notifier, _localDateProvider);
        var recurringService = new RecurringExpenseService(_dbFactory, _timeProvider, _notifier, _localDateProvider);
        var analyticsService = new FinanceAnalyticsService(_dbFactory, _timeProvider, _localDateProvider);

        // Dec 2026: Automatic recurring rule (9500 kr) + Manual pending reminder (1200 kr, must be excluded!)
        await recurringService.CreateRuleAsync(new SaveRecurringExpenseRuleRequest
        {
            Name = "Bolån",
            ExpectedAmount = 9500m,
            CategoryId = housingId,
            Merchant = "Swedbank",
            StartDate = new DateOnly(2026, 12, 1),
            Frequency = RecurrenceFrequency.Monthly,
            Interval = 1,
            GenerationMode = RecurringGenerationMode.Automatic
        });

        await recurringService.CreateRuleAsync(new SaveRecurringExpenseRuleRequest
        {
            Name = "El",
            ExpectedAmount = 1200m,
            CategoryId = housingId,
            Merchant = "Vattenfall",
            StartDate = new DateOnly(2026, 12, 15),
            Frequency = RecurrenceFrequency.Monthly,
            Interval = 1,
            GenerationMode = RecurringGenerationMode.ManualConfirmation
        });

        // Dec 2026: Variable expense (even with merchant "Swedbank", must NOT be inferred as recurring!)
        await expenseService.CreateExpenseAsync(new ExpenseDraft
        {
            Amount = 500m,
            Date = new DateOnly(2026, 12, 10),
            CategoryId = groceriesId,
            Merchant = "ICA Maxi"
        });

        // Nov 2026 (previous month): 8000 kr
        await expenseService.CreateExpenseAsync(new ExpenseDraft
        {
            Amount = 8000m,
            Date = new DateOnly(2026, 11, 10),
            CategoryId = housingId,
            Merchant = "Swedbank"
        });

        // Dec 2025 (previous year same month): 10000 kr
        await expenseService.CreateExpenseAsync(new ExpenseDraft
        {
            Amount = 10000m,
            Date = new DateOnly(2025, 12, 10),
            CategoryId = housingId,
            Merchant = "Swedbank"
        });

        var result = await analyticsService.GetAnalyticsAsync(new FinanceAnalyticsQuery
        {
            Preset = AnalyticsPeriodPreset.CurrentMonth
        });

        // Pending 1200 kr reminder excluded; Dec total = 9500 + 500 = 10000 kr
        result.TotalAmount.Should().Be(10000m);
        result.ExpenseCount.Should().Be(2);
        result.RecurringAmount.Should().Be(9500m);
        result.RecurringCount.Should().Be(1);
        result.RecurringSharePercent.Should().Be(95.0m);
        result.VariableAmount.Should().Be(500m);
        result.VariableCount.Should().Be(1);
        result.VariableSharePercent.Should().Be(5.0m);

        // Active recurring rules baseline: 9500 + 1200 = 10700 kr/month
        result.MonthlyRecurringBaseline.Should().Be(10700m);

        // Period comparison vs Nov 2026 (8000 kr -> +2000 kr, +25%)
        result.PreviousPeriodTotalAmount.Should().Be(8000m);
        result.ChangeAmount.Should().Be(2000m);
        result.ChangePercent.Should().Be(25.0m);

        // YoY comparison vs Dec 2025 (10000 kr -> 0 kr, 0%)
        result.HasPreviousYearData.Should().BeTrue();
        result.PreviousYearTotalAmount.Should().Be(10000m);
        result.YearOverYearChangeAmount.Should().Be(0m);
        result.YearOverYearChangePercent.Should().Be(0m);

        result.CategoriesBreakdown.Should().HaveCount(2);
        result.MerchantsBreakdown.Should().Contain(m => m.MerchantName == "Swedbank" && m.TotalAmount == 9500m);
        result.MerchantsBreakdown.Should().Contain(m => m.MerchantName == "ICA Maxi" && m.TotalAmount == 500m);
        result.Insights.Should().NotBeEmpty();
    }

    [Fact]
    public async Task GetAnalyticsAsync_HandlesZeroBaseline_MissingHistory_AndCombinedFilters()
    {
        var groceriesId = await EnsureCategoryAsync("groceries", "Mat & livsmedel");
        var transportId = await EnsureCategoryAsync("transport", "Transport");

        var expenseService = new ExpenseService(_dbFactory, _timeProvider, _notifier, _localDateProvider);
        var analyticsService = new FinanceAnalyticsService(_dbFactory, _timeProvider, _localDateProvider);

        // Empty database -> zero totals, no YoY, no insights
        var empty = await analyticsService.GetAnalyticsAsync(new FinanceAnalyticsQuery
        {
            Preset = AnalyticsPeriodPreset.Last6Months
        });
        empty.TotalAmount.Should().Be(0m);
        empty.HasPreviousYearData.Should().BeFalse();
        empty.ChangePercent.Should().BeNull();
        empty.Insights.Should().BeEmpty();

        // Add expenses in Dec 2026 only (previous period has 0 -> ChangePercent must stay null)
        var e1 = await expenseService.CreateExpenseAsync(new ExpenseDraft
        {
            Amount = 600m,
            Date = new DateOnly(2026, 12, 5),
            CategoryId = groceriesId,
            Merchant = "Willys"
        });
        await expenseService.CreateExpenseAsync(new ExpenseDraft
        {
            Amount = 400m,
            Date = new DateOnly(2026, 12, 6),
            CategoryId = transportId,
            Merchant = "Circle K"
        });

        var filtered = await analyticsService.GetAnalyticsAsync(new FinanceAnalyticsQuery
        {
            Preset = AnalyticsPeriodPreset.Custom,
            FromDate = new DateOnly(2026, 12, 1),
            ToDate = new DateOnly(2026, 12, 31),
            CategoryId = groceriesId,
            Merchant = "willys"
        });

        filtered.TotalAmount.Should().Be(600m);
        filtered.ExpenseCount.Should().Be(1);
        filtered.ChangePercent.Should().BeNull(); // Baseline is 0

        // Edit and delete reflected immediately
        await expenseService.UpdateExpenseAsync(e1.Id, new ExpenseDraft
        {
            Amount = 750m,
            Date = new DateOnly(2026, 12, 5),
            CategoryId = groceriesId,
            Merchant = "Willys"
        });

        var afterEdit = await analyticsService.GetAnalyticsAsync(new FinanceAnalyticsQuery
        {
            Preset = AnalyticsPeriodPreset.CurrentMonth,
            CategoryId = groceriesId
        });
        afterEdit.TotalAmount.Should().Be(750m);

        await expenseService.DeleteExpenseAsync(e1.Id);
        var afterDelete = await analyticsService.GetAnalyticsAsync(new FinanceAnalyticsQuery
        {
            Preset = AnalyticsPeriodPreset.CurrentMonth,
            CategoryId = groceriesId
        });
        afterDelete.TotalAmount.Should().Be(0m);
    }

    [Fact]
    public async Task GetAnalyticsAsync_ThrowsOnInvalidCustomDateRange()
    {
        var analyticsService = new FinanceAnalyticsService(_dbFactory, _timeProvider, _localDateProvider);
        var act = () => analyticsService.GetAnalyticsAsync(new FinanceAnalyticsQuery
        {
            Preset = AnalyticsPeriodPreset.Custom,
            FromDate = new DateOnly(2026, 12, 20),
            ToDate = new DateOnly(2026, 12, 10)
        });

        await act.Should().ThrowAsync<ArgumentException>();
    }

    private async Task<int> EnsureCategoryAsync(string key, string name)
    {
        using var db = _dbFactory.CreateDbContext();
        var cat = await db.ExpenseCategories.FirstOrDefaultAsync(c => c.Key == key);
        if (cat == null)
        {
            cat = new ExpenseCategory
            {
                Key = key,
                Name = name,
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
        public override DateTimeOffset GetUtcNow() => initialUtcNow;
    }

    private sealed class FakeLocalDateProvider(DateOnly today) : ILocalDateProvider
    {
        public DateOnly GetLocalToday() => today;
        public void SetClientLocalDate(DateOnly date) { }
    }
}
