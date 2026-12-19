using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Phew.Core.Interfaces;
using Phew.Core.Models;
using Phew.Core.Services;
using Phew.Infrastructure.Services;
using Phew.Tests.Infrastructure;

namespace Phew.Tests.Finance;

public class BudgetServiceTests : IDisposable
{
    private readonly TestDbContextFactory _dbFactory;
    private readonly FakeTimeProvider _timeProvider;
    private readonly FakeLocalDateProvider _localDateProvider;
    private readonly FinanceNotifier _notifier;

    public BudgetServiceTests()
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
    public async Task SaveAndQueryBudgets_PreservesHistoricalVersions_AndComputesHealthStates()
    {
        var groceriesId = await EnsureCategoryAsync("groceries", "Mat & livsmedel");
        var transportId = await EnsureCategoryAsync("transport", "Transport");

        var budgetService = new BudgetService(_dbFactory, _timeProvider, _notifier);
        var expenseService = new ExpenseService(_dbFactory, _timeProvider, _notifier, _localDateProvider);

        // Set Dec 2026 overall (15000) and groceries (7000) + transport (2500)
        await budgetService.SaveBudgetAsync(new SaveBudgetRequest { CategoryId = null, Amount = 15000m, Year = 2026, Month = 12 });
        await budgetService.SaveBudgetAsync(new SaveBudgetRequest { CategoryId = groceriesId, Amount = 7000m, Year = 2026, Month = 12 });
        await budgetService.SaveBudgetAsync(new SaveBudgetRequest { CategoryId = transportId, Amount = 2500m, Year = 2026, Month = 12 });

        // Edit Jan 2027 groceries to 7500 -> Dec 2026 must remain 7000!
        await budgetService.SaveBudgetAsync(new SaveBudgetRequest { CategoryId = groceriesId, Amount = 7500m, Year = 2027, Month = 1 });

        // Register Dec 2026 expenses: Groceries 6000 (85.7% -> ApproachingLimit), Transport 3000 (120% -> Exceeded)
        await expenseService.CreateExpenseAsync(new ExpenseDraft
        {
            Amount = 6000m,
            Date = new DateOnly(2026, 12, 5),
            CategoryId = groceriesId,
            Merchant = "ICA Maxi"
        });
        await expenseService.CreateExpenseAsync(new ExpenseDraft
        {
            Amount = 3000m,
            Date = new DateOnly(2026, 12, 6),
            CategoryId = transportId,
            Merchant = "Circle K"
        });

        // Nov 2026 (before effective date) must have NO budgets
        var nov = await budgetService.GetOverviewAsync(2026, 11);
        nov.OverallBudget.Should().BeNull();
        nov.CategoryBudgets.Should().BeEmpty();

        // Dec 2026 preserves original 7000 groceries budget; total spending = 9000 / 15000 = 60% (WithinBudget)
        var dec = await budgetService.GetOverviewAsync(2026, 12);
        dec.OverallBudget.Should().NotBeNull();
        dec.OverallBudget!.BudgetAmount.Should().Be(15000m);
        dec.OverallBudget.ActualAmount.Should().Be(9000m);
        dec.OverallBudget.RemainingAmount.Should().Be(6000m);
        dec.OverallBudget.HealthState.Should().Be(BudgetHealthState.WithinBudget);

        var decGroceries = dec.CategoryBudgets.Single(b => b.CategoryId == groceriesId);
        decGroceries.BudgetAmount.Should().Be(7000m);
        decGroceries.HealthState.Should().Be(BudgetHealthState.ApproachingLimit);

        var decTransport = dec.CategoryBudgets.Single(b => b.CategoryId == transportId);
        decTransport.HealthState.Should().Be(BudgetHealthState.Exceeded);

        // Jan 2027 uses 7500 groceries budget and carries forward 15000 overall budget
        var jan = await budgetService.GetOverviewAsync(2027, 1);
        jan.OverallBudget!.BudgetAmount.Should().Be(15000m);
        jan.CategoryBudgets.Single(b => b.CategoryId == groceriesId).BudgetAmount.Should().Be(7500m);
    }

    [Fact]
    public async Task Budgets_IntegrateWithRecurringExpenses_PendingReminders_AndExpenseMutations()
    {
        var housingId = await EnsureCategoryAsync("housing", "Boende");
        var groceriesId = await EnsureCategoryAsync("groceries", "Mat & livsmedel");

        var budgetService = new BudgetService(_dbFactory, _timeProvider, _notifier);
        var expenseService = new ExpenseService(_dbFactory, _timeProvider, _notifier, _localDateProvider);
        var recurringService = new RecurringExpenseService(_dbFactory, _timeProvider, _notifier, _localDateProvider);

        await budgetService.SaveBudgetAsync(new SaveBudgetRequest { CategoryId = null, Amount = 12000m, Year = 2026, Month = 12 });
        await budgetService.SaveBudgetAsync(new SaveBudgetRequest { CategoryId = housingId, Amount = 10000m, Year = 2026, Month = 12 });

        // Automatic recurring expense (9500 kr) counts; pending manual reminder (1200 kr) must NOT count
        await recurringService.CreateRuleAsync(new SaveRecurringExpenseRuleRequest
        {
            Name = "Bolån",
            ExpectedAmount = 9500m,
            CategoryId = housingId,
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
            StartDate = new DateOnly(2026, 12, 15),
            Frequency = RecurrenceFrequency.Monthly,
            Interval = 1,
            GenerationMode = RecurringGenerationMode.ManualConfirmation
        });

        var dec = await budgetService.GetOverviewAsync(2026, 12);
        dec.OverallBudget!.ActualAmount.Should().Be(9500m);
        dec.CategoryBudgets.Single(b => b.CategoryId == housingId).ActualAmount.Should().Be(9500m);
        dec.PendingRecurringCount.Should().Be(1);

        // Add manual expense then recategorize and delete -> budget updates accurately
        var created = await expenseService.CreateExpenseAsync(new ExpenseDraft
        {
            Amount = 500m,
            Date = new DateOnly(2026, 12, 10),
            CategoryId = housingId,
            Merchant = "Byggmax"
        });

        (await budgetService.GetOverviewAsync(2026, 12))
            .CategoryBudgets.Single(b => b.CategoryId == housingId).ActualAmount.Should().Be(10000m);

        // Recategorize to groceries
        await expenseService.UpdateExpenseAsync(created.Id, new ExpenseDraft
        {
            Amount = 500m,
            Date = new DateOnly(2026, 12, 10),
            CategoryId = groceriesId,
            Merchant = "Byggmax"
        });

        var afterRecat = await budgetService.GetOverviewAsync(2026, 12);
        afterRecat.CategoryBudgets.Single(b => b.CategoryId == housingId).ActualAmount.Should().Be(9500m);
        afterRecat.OverallBudget!.ActualAmount.Should().Be(10000m);

        // Delete expense
        await expenseService.DeleteExpenseAsync(created.Id);
        (await budgetService.GetOverviewAsync(2026, 12)).OverallBudget!.ActualAmount.Should().Be(9500m);
    }

    [Fact]
    public async Task PauseResumeDelete_Validation_AndRestartPersistence()
    {
        var groceriesId = await EnsureCategoryAsync("groceries", "Mat & livsmedel");
        var budgetService = new BudgetService(_dbFactory, _timeProvider, _notifier);

        // Invalid amounts rejected
        var zeroAct = () => budgetService.SaveBudgetAsync(new SaveBudgetRequest { CategoryId = null, Amount = 0m, Year = 2026, Month = 12 });
        await zeroAct.Should().ThrowAsync<ArgumentException>();

        await budgetService.SaveBudgetAsync(new SaveBudgetRequest { CategoryId = groceriesId, Amount = 5000m, Year = 2026, Month = 12 });

        // Pause in Jan 2027 -> Dec 2026 stays active, Jan 2027 shows paused
        await budgetService.SetBudgetActiveAsync(groceriesId, 2027, 1, isActive: false);
        (await budgetService.GetOverviewAsync(2026, 12)).CategoryBudgets.Should().ContainSingle();
        var jan = await budgetService.GetOverviewAsync(2027, 1);
        jan.CategoryBudgets.Should().BeEmpty();
        jan.PausedBudgets.Should().ContainSingle(b => b.CategoryId == groceriesId && !b.IsActive);

        // Resume in Jan 2027
        await budgetService.SetBudgetActiveAsync(groceriesId, 2027, 1, isActive: true);
        (await budgetService.GetOverviewAsync(2027, 1)).CategoryBudgets.Should().ContainSingle();

        // Restart persistence via new service instance + concurrent updates
        var restartedService = new BudgetService(_dbFactory, _timeProvider, _notifier);
        await Task.WhenAll(
            restartedService.SaveBudgetAsync(new SaveBudgetRequest { CategoryId = groceriesId, Amount = 5200m, Year = 2027, Month = 2 }),
            restartedService.SaveBudgetAsync(new SaveBudgetRequest { CategoryId = groceriesId, Amount = 5300m, Year = 2027, Month = 2 }));

        (await restartedService.GetOverviewAsync(2027, 2)).CategoryBudgets.Should().ContainSingle();

        // Delete budget
        (await restartedService.DeleteBudgetAsync(groceriesId)).Should().BeTrue();
        (await restartedService.GetOverviewAsync(2027, 2)).CategoryBudgets.Should().BeEmpty();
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
