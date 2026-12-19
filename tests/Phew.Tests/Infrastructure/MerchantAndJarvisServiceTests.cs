using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Phew.Core.Interfaces;
using Phew.Core.Models;
using Phew.Core.Services;
using Phew.Infrastructure.Data;
using Phew.Infrastructure.Services;

namespace Phew.Tests.Infrastructure;

public class MerchantAndJarvisServiceTests : IDisposable
{
    private readonly string _dbPath;
    private readonly TestDbContextFactory _dbFactory;

    public MerchantAndJarvisServiceTests()
    {
        _dbPath = Path.Combine(Path.GetTempPath(), $"phew_merch_{Guid.NewGuid():N}.db");
        _dbFactory = new TestDbContextFactory(_dbPath);
    }

    public void Dispose()
    {
        try
        {
            if (File.Exists(_dbPath)) File.Delete(_dbPath);
        }
        catch { }
    }

    private async Task<ExpenseService> CreateServiceAsync(
        FinanceNotifier? notifier = null,
        DateOnly? localToday = null)
    {
        await using var ctx = await _dbFactory.CreateDbContextAsync();
        await DbInitializer.InitializeAsync(ctx, NullLogger.Instance);
        return new ExpenseService(
            _dbFactory,
            TimeProvider.System,
            notifier,
            new FixedLocalDateProvider(localToday ?? new DateOnly(2026, 12, 18)));
    }

    [Fact]
    public async Task ManualExpenseCreation_ShouldCreateMerchantAtomicallyAndNotLeaveOrphanOnFailure()
    {
        var service = await CreateServiceAsync();
        var categories = await service.GetCategoriesAsync();
        var groceries = categories.Single(c => c.Key == "groceries");
        var restaurant = categories.Single(c => c.Key == "restaurants-entertainment");

        // Invalid expense (amount = 0) with new merchant must NOT create merchant
        var invalidAct = () => service.CreateExpenseAsync(new ExpenseDraft
        {
            Amount = 0m,
            Date = new DateOnly(2026, 12, 18),
            Merchant = "NyButik",
            CategoryId = groceries.Id
        });
        await invalidAct.Should().ThrowAsync<ArgumentException>();
        (await service.GetMerchantsAsync(includeArchived: true)).Should().BeEmpty();

        // Valid expense creates merchant with selected category as default
        var first = await service.CreateExpenseAsync(new ExpenseDraft
        {
            Amount = 500m,
            Date = new DateOnly(2026, 12, 18),
            Merchant = "  ICA   Nära Åre ",
            CategoryId = groceries.Id
        });

        first.MerchantId.Should().NotBeNull();
        first.Merchant.Should().Be("ICA Nära Åre");

        var merchants = await service.GetMerchantsAsync();
        merchants.Should().ContainSingle();
        merchants[0].DefaultCategoryId.Should().Be(groceries.Id);

        // Second expense with different casing + category override must link to same merchant without changing its default
        var second = await service.CreateExpenseAsync(new ExpenseDraft
        {
            Amount = 120m,
            Date = new DateOnly(2026, 12, 19),
            Merchant = "ica nära åre",
            CategoryId = restaurant.Id
        });

        second.MerchantId.Should().Be(first.MerchantId);
        second.Merchant.Should().Be("ICA Nära Åre");
        second.CategoryId.Should().Be(restaurant.Id);

        var reloadedMerchant = (await service.GetMerchantsAsync()).Single();
        reloadedMerchant.DefaultCategoryId.Should().Be(groceries.Id);
        reloadedMerchant.ExpenseCount.Should().Be(2);
    }

    [Fact]
    public async Task MerchantManagement_RenameAliasesMergeArchiveRestore_ShouldPreserveHistoricalExpenses()
    {
        var service = await CreateServiceAsync();
        var categories = await service.GetCategoriesAsync();
        var groceries = categories.Single(c => c.Key == "groceries");
        var home = categories.Single(c => c.Key == "home-garden");

        var m1 = await service.CreateMerchantAsync(new SaveMerchantRequest { Name = "ICA Maxi", DefaultCategoryId = groceries.Id });
        var m2 = await service.CreateMerchantAsync(new SaveMerchantRequest { Name = "Maxi Stormarknad", DefaultCategoryId = home.Id });

        var e1 = await service.CreateExpenseAsync(new ExpenseDraft { Amount = 400m, Date = new DateOnly(2026, 12, 10), Merchant = "ICA Maxi", CategoryId = groceries.Id });
        var e2 = await service.CreateExpenseAsync(new ExpenseDraft { Amount = 250m, Date = new DateOnly(2026, 12, 11), Merchant = "Maxi Stormarknad", CategoryId = home.Id, Notes = "Blommor" });

        // Add alias and resolve expense through alias
        await service.AddMerchantAliasAsync(m1.Id, "ICA Maxi Staffanstorp");
        var e3 = await service.CreateExpenseAsync(new ExpenseDraft { Amount = 100m, Date = new DateOnly(2026, 12, 12), Merchant = "ica maxi staffanstorp", CategoryId = groceries.Id });
        e3.MerchantId.Should().Be(m1.Id);
        e3.Merchant.Should().Be("ICA Maxi");

        // Merge m2 into m1 -> preserves e2's category (home) and notes, retains "Maxi Stormarknad" as alias
        var merged = await service.MergeMerchantsAsync(m2.Id, m1.Id);
        merged.Id.Should().Be(m1.Id);
        merged.DefaultCategoryId.Should().Be(groceries.Id);
        merged.ExpenseCount.Should().Be(3);
        merged.Aliases.Select(a => a.Alias).Should().Contain("Maxi Stormarknad");

        var reloadedE2 = await service.GetByIdAsync(e2.Id);
        reloadedE2!.MerchantId.Should().Be(m1.Id);
        reloadedE2.CategoryId.Should().Be(home.Id);
        reloadedE2.Notes.Should().Be("Blommor");

        // Archive and restore
        var archived = await service.ArchiveMerchantAsync(m1.Id);
        archived.IsArchived.Should().BeTrue();
        (await service.GetActiveMerchantsForDiscoveryAsync()).Should().BeEmpty();

        var restored = await service.RestoreMerchantAsync(m1.Id);
        restored.IsArchived.Should().BeFalse();
        (await service.GetActiveMerchantsForDiscoveryAsync()).Should().ContainSingle(x => x.Id == m1.Id);
    }

    [Fact]
    public async Task CategoryManagement_ArchiveWithActiveMerchantDefault_ShouldRequireReplacementAndPreserveHistory()
    {
        var service = await CreateServiceAsync();
        var customCat = await service.CreateCategoryAsync(new SaveExpenseCategoryRequest
        {
            Name = "Husdjur",
            IconKey = "paw",
            ColorHex = "#e07a5f"
        });
        customCat.IconKey.Should().Be("paw");
        (await service.GetCategoriesAsync()).Single(c => c.Id == customCat.Id).IconKey.Should().Be("paw");
        var otherCat = (await service.GetCategoriesAsync()).Single(c => c.Key == "other");

        var merchant = await service.CreateMerchantAsync(new SaveMerchantRequest
        {
            Name = "Arken Zoo",
            DefaultCategoryId = customCat.Id
        });
        var expense = await service.CreateExpenseAsync(new ExpenseDraft
        {
            Amount = 350m,
            Date = new DateOnly(2026, 12, 15),
            Merchant = "Arken Zoo",
            CategoryId = customCat.Id
        });

        // Archiving without replacement fails with CategoryArchiveRequiresReplacementException
        var act = () => service.ArchiveCategoryAsync(customCat.Id);
        await act.Should().ThrowAsync<CategoryArchiveRequiresReplacementException>();

        // Archiving with replacement reassigns merchant default while preserving historical expense category
        await service.ArchiveCategoryAsync(customCat.Id, replacementDefaultCategoryId: otherCat.Id);

        var updatedMerchant = (await service.GetMerchantsAsync()).Single(m => m.Id == merchant.Id);
        updatedMerchant.DefaultCategoryId.Should().Be(otherCat.Id);

        var historicalExpense = await service.GetByIdAsync(expense.Id);
        historicalExpense!.CategoryId.Should().Be(customCat.Id);
        historicalExpense.CategoryName.Should().Be("Husdjur");

        // Restore category
        var restored = await service.RestoreCategoryAsync(customCat.Id);
        restored.IsArchived.Should().BeFalse();

        // Category deletion restrictions: built-in or referenced cannot be deleted; unreferenced custom can
        var systemDelete = () => service.DeleteCategoryAsync(otherCat.Id);
        await systemDelete.Should().ThrowAsync<InvalidOperationException>();

        var referencedDelete = () => service.DeleteCategoryAsync(customCat.Id);
        await referencedDelete.Should().ThrowAsync<InvalidOperationException>();

        var unusedCustom = await service.CreateCategoryAsync(new SaveExpenseCategoryRequest { Name = "Tillfällig" });
        (await service.DeleteCategoryAsync(unusedCustom.Id)).Should().BeTrue();
    }

    [Fact]
    public async Task MerchantDeletion_ShouldDeleteOnlyWhenUnreferencedByExpenses()
    {
        var service = await CreateServiceAsync();
        var groceries = (await service.GetCategoriesAsync()).Single(c => c.Key == "groceries");

        var unused = await service.CreateMerchantAsync(new SaveMerchantRequest { Name = "Felstavad Butik", DefaultCategoryId = groceries.Id });
        var used = await service.CreateMerchantAsync(new SaveMerchantRequest { Name = "Willys", DefaultCategoryId = groceries.Id });
        await service.CreateExpenseAsync(new ExpenseDraft
        {
            Amount = 200m,
            Date = new DateOnly(2026, 12, 18),
            Merchant = "Willys",
            CategoryId = groceries.Id
        });

        // Merchant with linked expenses cannot be permanently deleted
        var deleteUsed = () => service.DeleteMerchantAsync(used.Id);
        await deleteUsed.Should().ThrowAsync<InvalidOperationException>();
        (await service.GetMerchantsAsync()).Should().ContainSingle(m => m.Id == used.Id);

        // Merchant without linked expenses can be permanently deleted
        (await service.DeleteMerchantAsync(unused.Id)).Should().BeTrue();
        (await service.GetMerchantsAsync(includeArchived: true)).Should().NotContain(m => m.Id == unused.Id);
    }

    [Fact]
    public async Task JarvisQuickRegistration_ShouldEnforceStrictMatchingIdempotencyAndConcurrency()
    {
        var notifier = new FinanceNotifier();
        var service = await CreateServiceAsync(notifier, localToday: new DateOnly(2026, 12, 18));
        var groceries = (await service.GetCategoriesAsync()).Single(c => c.Key == "groceries");
        var willys = await service.CreateMerchantAsync(new SaveMerchantRequest { Name = "Willys", DefaultCategoryId = groceries.Id });
        await service.AddMerchantAliasAsync(willys.Id, "Willys Hemma");

        // Unknown / misspelled merchant -> 422 with advisory suggestions, no merchant created
        var unknown = await service.QuickRegisterExpenseAsync(new QuickExpenseRequest
        {
            Amount = 199m,
            Merchant = "Willis",
            IdempotencyKey = "key-unknown-should-not-consume"
        });
        unknown.StatusCode.Should().Be(422);
        unknown.Error!.Error.Should().Be("merchant_not_found");
        unknown.Error.Suggestions.Should().ContainSingle(s => s.Id == willys.Id && s.Name == "Willys");
        (await service.GetMerchantsAsync()).Should().ContainSingle();

        // Register by alias with idempotency key (default local date 2026-12-18)
        var req = new QuickExpenseRequest
        {
            Amount = 649.50m,
            Merchant = "willys hemma",
            IdempotencyKey = "jarvis-op-1"
        };
        var ok1 = await service.QuickRegisterExpenseAsync(req);
        ok1.StatusCode.Should().Be(201);
        ok1.Response!.MerchantId.Should().Be(willys.Id);
        ok1.Response.Merchant.Should().Be("Willys");
        ok1.Response.Category.Id.Should().Be(groceries.Id);
        ok1.Response.Date.Should().Be(new DateOnly(2026, 12, 18));
        ok1.Response.Source.Should().Be("Jarvis");

        // Replay with same key & payload -> same ExpenseId, no duplicate
        var replay = await service.QuickRegisterExpenseAsync(req);
        replay.StatusCode.Should().Be(201);
        replay.Response!.ExpenseId.Should().Be(ok1.Response.ExpenseId);

        // Same key with different payload -> 409 Conflict
        var conflict = await service.QuickRegisterExpenseAsync(new QuickExpenseRequest
        {
            Amount = 700m,
            Merchant = "Willys",
            IdempotencyKey = "jarvis-op-1"
        });
        conflict.StatusCode.Should().Be(409);
        conflict.Error!.Error.Should().Be("idempotency_conflict");

        // Concurrent duplicate requests with same new key -> single expense created
        var concurrentTasks = Enumerable.Range(0, 5)
            .Select(_ => service.QuickRegisterExpenseAsync(new QuickExpenseRequest
            {
                Amount = 150m,
                MerchantId = willys.Id,
                IdempotencyKey = "jarvis-concurrent-1"
            }));
        var concurrentResults = await Task.WhenAll(concurrentTasks);
        concurrentResults.Select(r => r.Response!.ExpenseId).Distinct().Should().ContainSingle();

        // Idempotency survives restart
        var freshService = new ExpenseService(
            new TestDbContextFactory(_dbPath),
            TimeProvider.System,
            localDateProvider: new FixedLocalDateProvider(new DateOnly(2026, 12, 18)));
        var afterRestart = await freshService.QuickRegisterExpenseAsync(req);
        afterRestart.StatusCode.Should().Be(201);
        afterRestart.Response!.ExpenseId.Should().Be(ok1.Response.ExpenseId);
    }

    private sealed class FixedLocalDateProvider(DateOnly today) : ILocalDateProvider
    {
        public DateOnly GetLocalToday() => today;
        public void SetClientLocalDate(DateOnly clientDate) { }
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
