using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Phew.Core.Models;
using Phew.Core.Services;
using Phew.Infrastructure.Data;
using Phew.Infrastructure.Services;

namespace Phew.Tests.Infrastructure;

public class ExpenseServiceTests : IDisposable
{
    private readonly string _dbPath;
    private readonly TestDbContextFactory _dbFactory;

    public ExpenseServiceTests()
    {
        _dbPath = Path.Combine(Path.GetTempPath(), $"phew_finance_{Guid.NewGuid():N}.db");
        _dbFactory = new TestDbContextFactory(_dbPath);
    }

    public void Dispose()
    {
        try
        {
            if (File.Exists(_dbPath))
            {
                File.Delete(_dbPath);
            }
        }
        catch { }
    }

    private async Task<ExpenseService> InitializeAndCreateServiceAsync(FinanceNotifier? notifier = null)
    {
        await using var ctx = await _dbFactory.CreateDbContextAsync();
        await DbInitializer.InitializeAsync(ctx, NullLogger.Instance);
        return new ExpenseService(_dbFactory, TimeProvider.System, notifier);
    }

    [Fact]
    public async Task InitializeAsync_ShouldSeedAll12DefaultExpenseCategories()
    {
        var service = await InitializeAndCreateServiceAsync();

        var categories = await service.GetCategoriesAsync();
        categories.Should().HaveCount(12);
        categories.Select(c => c.Key).Should().ContainInOrder(
            "housing",
            "groceries",
            "transportation",
            "children-activities",
            "subscriptions",
            "healthcare",
            "clothing",
            "restaurants-entertainment",
            "travel-holidays",
            "insurance",
            "home-garden",
            "other");
    }

    [Fact]
    public async Task CreateEditDelete_ShouldPersistCorrectlyAndNotify()
    {
        var notifier = new FinanceNotifier();
        var service = await InitializeAndCreateServiceAsync(notifier);
        var categories = await service.GetCategoriesAsync();
        var groceries = categories.Single(c => c.Key == "groceries");
        var housing = categories.Single(c => c.Key == "housing");

        var created = await service.CreateExpenseAsync(new ExpenseDraft
        {
            Amount = 842.50m,
            Date = new DateOnly(2026, 12, 18),
            Merchant = "  ICA Maxi  ",
            CategoryId = groceries.Id,
            Notes = "  Veckohandling  "
        });

        created.Id.Should().BeGreaterThan(0);
        created.Amount.Should().Be(842.50m);
        created.CurrencyCode.Should().Be("SEK");
        created.Merchant.Should().Be("ICA Maxi");
        created.Notes.Should().Be("Veckohandling");
        created.CategoryId.Should().Be(groceries.Id);
        created.CategoryName.Should().Be("Mat & livsmedel");
        created.CreatedAt.Should().NotBe(default);
        created.UpdatedAt.Should().Be(created.CreatedAt);
        notifier.Version.Should().Be(1);

        var updated = await service.UpdateExpenseAsync(created.Id, new ExpenseDraft
        {
            Amount = 1250m,
            Date = new DateOnly(2026, 12, 19),
            Merchant = "Vattenfall",
            CategoryId = housing.Id,
            Notes = null
        });

        updated.Amount.Should().Be(1250m);
        updated.Date.Should().Be(new DateOnly(2026, 12, 19));
        updated.Merchant.Should().Be("Vattenfall");
        updated.CategoryId.Should().Be(housing.Id);
        updated.Notes.Should().BeNull();
        updated.UpdatedAt.Should().BeOnOrAfter(created.CreatedAt);
        notifier.Version.Should().Be(2);

        var deleted = await service.DeleteExpenseAsync(created.Id);
        deleted.Should().BeTrue();
        notifier.Version.Should().Be(3);

        (await service.GetByIdAsync(created.Id)).Should().BeNull();
        (await service.DeleteExpenseAsync(created.Id)).Should().BeFalse();
    }

    [Fact]
    public async Task CreateExpense_WithNonExistentCategory_ShouldThrowArgumentException()
    {
        var service = await InitializeAndCreateServiceAsync();

        var act = () => service.CreateExpenseAsync(new ExpenseDraft
        {
            Amount = 100m,
            Date = new DateOnly(2026, 12, 18),
            CategoryId = 99999
        });

        await act.Should().ThrowAsync<ArgumentException>();
    }

    [Fact]
    public async Task GetOverview_ShouldComputeExactDecimalMonthlyTotalsAndCategoryBreakdown()
    {
        var service = await InitializeAndCreateServiceAsync();
        var categories = await service.GetCategoriesAsync();
        var groceries = categories.Single(c => c.Key == "groceries");
        var transport = categories.Single(c => c.Key == "transportation");

        // Use decimals that expose binary floating-point rounding bugs if float/double were used
        await service.CreateExpenseAsync(new ExpenseDraft { Amount = 0.10m, Date = new DateOnly(2026, 12, 1), Merchant = "ICA Maxi", CategoryId = groceries.Id });
        await service.CreateExpenseAsync(new ExpenseDraft { Amount = 0.20m, Date = new DateOnly(2026, 12, 10), Merchant = "Willys", CategoryId = groceries.Id });
        await service.CreateExpenseAsync(new ExpenseDraft { Amount = 749.70m, Date = new DateOnly(2026, 12, 15), Merchant = "ICA Maxi", CategoryId = groceries.Id });
        await service.CreateExpenseAsync(new ExpenseDraft { Amount = 250.00m, Date = new DateOnly(2026, 12, 20), Merchant = "Circle K", CategoryId = transport.Id });
        // Different month should not affect December totals
        await service.CreateExpenseAsync(new ExpenseDraft { Amount = 5000.00m, Date = new DateOnly(2026, 11, 25), Merchant = "Hyresvärd", CategoryId = groceries.Id });

        var overview = await service.GetOverviewAsync(2026, 12);

        overview.MonthTotalAmount.Should().Be(1000.00m);
        overview.MonthExpenseCount.Should().Be(4);
        overview.CategoryBreakdown.Should().HaveCount(2);

        overview.CategoryBreakdown[0].CategoryKey.Should().Be("groceries");
        overview.CategoryBreakdown[0].TotalAmount.Should().Be(750.00m);
        overview.CategoryBreakdown[0].ExpenseCount.Should().Be(3);
        overview.CategoryBreakdown[0].SharePercent.Should().Be(75.0m);

        overview.CategoryBreakdown[1].CategoryKey.Should().Be("transportation");
        overview.CategoryBreakdown[1].TotalAmount.Should().Be(250.00m);
        overview.CategoryBreakdown[1].ExpenseCount.Should().Be(1);
        overview.CategoryBreakdown[1].SharePercent.Should().Be(25.0m);

        // ICA Maxi used twice -> should appear first in merchant suggestions
        overview.RecentMerchants.First().Should().Be("ICA Maxi");
    }

    [Fact]
    public async Task Filtering_ShouldSupportCombinableCategoryMerchantAndDateRangeFilters()
    {
        var service = await InitializeAndCreateServiceAsync();
        var categories = await service.GetCategoriesAsync();
        var groceries = categories.Single(c => c.Key == "groceries");
        var healthcare = categories.Single(c => c.Key == "healthcare");

        await service.CreateExpenseAsync(new ExpenseDraft { Amount = 300m, Date = new DateOnly(2026, 11, 28), Merchant = "ICA Nära", CategoryId = groceries.Id });
        await service.CreateExpenseAsync(new ExpenseDraft { Amount = 450m, Date = new DateOnly(2026, 12, 5), Merchant = "ICA Nära", CategoryId = groceries.Id });
        await service.CreateExpenseAsync(new ExpenseDraft { Amount = 200m, Date = new DateOnly(2026, 12, 12), Merchant = "Apoteket", CategoryId = healthcare.Id });
        await service.CreateExpenseAsync(new ExpenseDraft { Amount = 150m, Date = new DateOnly(2026, 12, 18), Merchant = "Willys", CategoryId = groceries.Id });

        // Combine custom date range across months + Swedish character case-insensitive merchant search + category
        var overview = await service.GetOverviewAsync(2026, 12, new ExpenseFilterQuery
        {
            FromDate = new DateOnly(2026, 11, 25),
            ToDate = new DateOnly(2026, 12, 10),
            CategoryId = groceries.Id,
            Merchant = "nära"
        });

        overview.HasActiveFilters.Should().BeTrue();
        overview.Expenses.Should().HaveCount(2);
        overview.FilteredTotalAmount.Should().Be(750m);
        overview.FilteredExpenseCount.Should().Be(2);
        // Month summary remains accurate for December regardless of active filter
        overview.MonthTotalAmount.Should().Be(800m);
        overview.MonthExpenseCount.Should().Be(3);
    }

    [Fact]
    public async Task PersistenceAcrossRestart_ShouldRetainExpensesAndCategoriesInSqlite()
    {
        // First "application run"
        var service1 = await InitializeAndCreateServiceAsync();
        var groceries = (await service1.GetCategoriesAsync()).Single(c => c.Key == "groceries");
        var created = await service1.CreateExpenseAsync(new ExpenseDraft
        {
            Amount = 612.75m,
            Date = new DateOnly(2026, 12, 14),
            Merchant = "Coop",
            CategoryId = groceries.Id,
            Notes = "Frukt och grönt"
        });

        // Second "application run" with brand-new DbContextFactory & ExpenseService against same SQLite file
        var freshFactory = new TestDbContextFactory(_dbPath);
        await using (var ctx = await freshFactory.CreateDbContextAsync())
        {
            await DbInitializer.InitializeAsync(ctx, NullLogger.Instance);
        }

        var service2 = new ExpenseService(freshFactory);
        var loaded = await service2.GetByIdAsync(created.Id);
        loaded.Should().NotBeNull();
        loaded!.Amount.Should().Be(612.75m);
        loaded.Merchant.Should().Be("Coop");
        loaded.CategoryKey.Should().Be("groceries");
        loaded.Notes.Should().Be("Frukt och grönt");
    }

    private sealed class TestDbContextFactory : IDbContextFactory<AppDbContext>
    {
        private readonly DbContextOptions<AppDbContext> _options;

        public TestDbContextFactory(string dbPath)
        {
            _options = new DbContextOptionsBuilder<AppDbContext>()
                .UseSqlite($"Data Source={dbPath}")
                .Options;
        }

        public AppDbContext CreateDbContext() => new(_options);
        public Task<AppDbContext> CreateDbContextAsync(CancellationToken cancellationToken = default) => Task.FromResult(CreateDbContext());
    }
}
