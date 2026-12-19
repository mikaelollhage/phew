using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.Extensions.Logging.Abstractions;
using Phew.Infrastructure.Data;
using Phew.Core.Models;

namespace Phew.Tests.Infrastructure;

public class MigrationTests : IDisposable
{
    private readonly string _dbPath;

    public MigrationTests()
    {
        _dbPath = Path.Combine(Path.GetTempPath(), $"phew_mig_{Guid.NewGuid():N}.db");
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

    [Fact]
    public async Task ScheduleRulesMigrationKeepsPendingAndDeliveredIndividualReminders()
    {
        await using var db = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>()
            .UseSqlite($"Data Source={_dbPath}").Options);
        var migrator = db.Database.GetService<Microsoft.EntityFrameworkCore.Migrations.IMigrator>();
        await migrator.MigrateAsync("20261219184500_AddShoppingListItemIsUrgent");
        var device = new PushSubscriptionEntity { Endpoint = "https://example.test/device", Auth = "auth", P256dh = "key" };
        var lesson = new ExternalCalendarEvent
        {
            CalendarSource = new() { Provider = CalendarSourceProvider.IcsSubscription,
                SubscriptionType = CalendarSubscriptionType.Schedule, OwnershipScope = CalendarOwnershipScope.Personal,
                OwnerFamilyMember = new() { Name = "Elev" }, DisplayName = "Skola" },
            ExternalEventId = "one", Title = "Bild", StartUtc = DateTimeOffset.UtcNow, EndUtc = DateTimeOffset.UtcNow.AddHours(1)
        };
        db.AddRange(device, lesson);
        await db.SaveChangesAsync();
        foreach (var status in new[] { 0, 2 })
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO CalendarReminderDeliveries
                (ScheduleEventId, ScheduleOwnerId, ScheduleTiming, ScheduleMessage, OccurrenceOriginalDate,
                 OccurrenceDisplayDate, ScheduledTriggerUtc, PushSubscriptionId, Status, NextAttemptAtUtc,
                 ExpiresAtUtc, CreatedAt, UpdatedAt)
                VALUES ({lesson.Id}, {lesson.CalendarSource.OwnerFamilyMemberId}, 0, 'Packa', '2027-01-11',
                 '2027-01-11', 1, {device.Id}, {status}, 1, 2, 1, 1)
                """);
        await db.Database.MigrateAsync();
        var rows = await db.CalendarReminderDeliveries.OrderBy(d => d.Id).ToListAsync();
        rows.Select(d => d.Status).Should().Equal(CalendarReminderDeliveryStatus.Pending, CalendarReminderDeliveryStatus.Sent);
        rows.Should().OnlyContain(d => d.ScheduleRuleId == null && d.ScheduleMessage == "Packa");
        (await db.ScheduleReminderRules.AnyAsync()).Should().BeFalse();
    }

    [Fact]
    public async Task InitializeAsync_ShouldApplyInitialCreateMigrationAndSeedData()
    {
        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseSqlite($"Data Source={_dbPath}")
            .Options;

        await using var context = new AppDbContext(options);

        var pendingBefore = (await context.Database.GetPendingMigrationsAsync()).ToList();
        pendingBefore.Should().Contain(m => m.Contains("InitialCreate"));

        await DbInitializer.InitializeAsync(context, NullLogger.Instance);

        var appliedAfter = (await context.Database.GetAppliedMigrationsAsync()).ToList();
        appliedAfter.Should().Contain(m => m.Contains("InitialCreate"));

        var categoriesCount = await context.Categories.CountAsync();
        categoriesCount.Should().BeGreaterThanOrEqualTo(6);

        var recipesCount = await context.Recipes.CountAsync();
        recipesCount.Should().Be(1);
    }

    [Fact]
    public async Task Migrate_I3_19_WhenExistingShoppingListItemsPresentBefore3B1_ShouldApplyCleanlyWithNullCommentAndQuantityMax()
    {
        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseSqlite($"Data Source={_dbPath}")
            .Options;

        await using var context = new AppDbContext(options);

        // Migrate up to the previous migration (before AddShoppingListItemCommentAndQuantityMax)
        var migrator = context.Database.GetService<Microsoft.EntityFrameworkCore.Migrations.IMigrator>();
        await migrator.MigrateAsync("20261106155000_AddShoppingListItemSortOrder");

        // Insert a legacy ShoppingListItem using raw SQL before Comment and QuantityMax columns exist
        await context.Database.ExecuteSqlRawAsync("""
            INSERT INTO ShoppingListItems (RawText, Quantity, Unit, Name, IsChecked, SortOrder, CreatedAt)
            VALUES ('2 dl mjölk', '2.0', 'dl', 'mjölk', 0, 1, 639297000000000000);
            """);

        // Now apply the latest migration (AddShoppingListItemCommentAndQuantityMax)
        await context.Database.MigrateAsync();

        var appliedAfter = (await context.Database.GetAppliedMigrationsAsync()).ToList();
        appliedAfter.Should().Contain(m => m.Contains("AddShoppingListItemCommentAndQuantityMax"));

        var items = await context.ShoppingListItems.AsNoTracking().ToListAsync();
        items.Should().ContainSingle();
        items[0].Name.Should().Be("mjölk");
        items[0].Quantity.Should().Be(2m);
        items[0].QuantityMax.Should().BeNull();
        items[0].Comment.Should().BeNull();
    }

    [Fact]
    public async Task Migrate_3B2_WhenExistingWeeklyMenusPresentBefore3B2_ShouldApplyCleanlyAndSupportContributions()
    {
        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseSqlite($"Data Source={_dbPath}")
            .Options;

        await using var context = new AppDbContext(options);

        var migrator = context.Database.GetService<Microsoft.EntityFrameworkCore.Migrations.IMigrator>();
        await migrator.MigrateAsync("AddShoppingListItemCommentAndQuantityMax");

        await context.Database.ExecuteSqlRawAsync("""
            INSERT INTO WeeklyMenus (IsoYear, IsoWeek, WeekStartDate, Status, CreatedAt, UpdatedAt)
            VALUES (2026, 45, '2026-11-02', 0, 639297000000000000, 639297000000000000);
            """);

        await context.Database.MigrateAsync();

        var appliedAfter = (await context.Database.GetAppliedMigrationsAsync()).ToList();
        appliedAfter.Should().Contain(m => m.Contains("AddWeeklyMenuShoppingContributions"));

        var menus = await context.WeeklyMenus.Include(m => m.ShoppingContributions).AsNoTracking().ToListAsync();
        menus.Should().ContainSingle();
        menus[0].ShoppingContributions.Should().BeEmpty();
    }

    [Fact]
    public async Task Migrate_AddFamilyCalendar_WhenExistingDatabasePresent_ShouldApplyCleanly()
    {
        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseSqlite($"Data Source={_dbPath}")
            .Options;

        await using var context = new AppDbContext(options);

        var migrator = context.Database.GetService<Microsoft.EntityFrameworkCore.Migrations.IMigrator>();
        await migrator.MigrateAsync("20261108080000_AddWeeklyMenuShoppingContributions");

        await context.Database.MigrateAsync();

        var appliedAfter = (await context.Database.GetAppliedMigrationsAsync()).ToList();
        appliedAfter.Should().Contain(m => m.Contains("AddFamilyCalendar"));

        var count = await context.CalendarEvents.CountAsync();
        count.Should().Be(0);
    }

    [Fact]
    public async Task Migrate_AddFamilyTodoLists_WhenExistingDatabasePresent_ShouldApplyCleanly()
    {
        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseSqlite($"Data Source={_dbPath}")
            .Options;

        await using var context = new AppDbContext(options);

        var migrator = context.Database.GetService<Microsoft.EntityFrameworkCore.Migrations.IMigrator>();
        await migrator.MigrateAsync("20261114161518_AddCalendarWebPush");

        await context.Database.MigrateAsync();

        var appliedAfter = (await context.Database.GetAppliedMigrationsAsync()).ToList();
        appliedAfter.Should().Contain(m => m.Contains("AddFamilyTodoLists"));

        var listCount = await context.TodoLists.CountAsync();
        var itemCount = await context.TodoItems.CountAsync();
        listCount.Should().Be(0);
        itemCount.Should().Be(0);
    }

    [Fact]
    public async Task Migrate_AddFamilyMembers_WhenExistingDatabasePresent_ShouldApplyCleanly()
    {
        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseSqlite($"Data Source={_dbPath}")
            .Options;

        await using var context = new AppDbContext(options);

        var migrator = context.Database.GetService<Microsoft.EntityFrameworkCore.Migrations.IMigrator>();
        await migrator.MigrateAsync("20261115183354_AddFamilyTodoLists");

        await context.Database.MigrateAsync();

        var appliedAfter = (await context.Database.GetAppliedMigrationsAsync()).ToList();
        appliedAfter.Should().Contain(m => m.Contains("AddFamilyMembers"));

        var memberCount = await context.FamilyMembers.CountAsync();
        memberCount.Should().Be(0);
    }

    [Fact]
    public async Task Migrate_AddCalendarEventParticipants_WhenExistingEventsAndMembersPresent_ShouldPreserveData()
    {
        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseSqlite($"Data Source={_dbPath}")
            .Options;

        await using var context = new AppDbContext(options);

        var migrator = context.Database.GetService<Microsoft.EntityFrameworkCore.Migrations.IMigrator>();
        await migrator.MigrateAsync("20261118183412_AddFamilyMembers");

        await context.Database.ExecuteSqlRawAsync("""
            INSERT INTO FamilyMembers (Name, IsActive, SortOrder, CreatedAt, UpdatedAt)
            VALUES ('Anna', 1, 1, 639297000000000000, 639297000000000000);

            INSERT INTO CalendarEvents (Title, StartDate, IsAllDay, RecurrenceIntervalWeeks, RecurrenceDaysOfWeekMask, CreatedAt, UpdatedAt)
            VALUES ('Befintlig händelse', '2026-11-20', 1, 0, 0, 639297000000000000, 639297000000000000);
            """);

        await context.Database.MigrateAsync();

        var appliedAfter = (await context.Database.GetAppliedMigrationsAsync()).ToList();
        appliedAfter.Should().Contain(m => m.Contains("AddCalendarEventParticipants"));

        var existingEvent = await context.CalendarEvents.AsNoTracking().SingleAsync();
        existingEvent.Title.Should().Be("Befintlig händelse");
        var member = await context.FamilyMembers.AsNoTracking().SingleAsync();
        member.Name.Should().Be("Anna");

        (await context.CalendarEventParticipants.CountAsync()).Should().Be(0);
        (await context.CalendarEventExceptionParticipants.CountAsync()).Should().Be(0);
    }

    [Fact]
    public async Task Migrate_AddRecipeRatings_WhenExistingRecipesAndMembersPresent_ShouldPreserveData()
    {
        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseSqlite($"Data Source={_dbPath}")
            .Options;

        await using var context = new AppDbContext(options);

        var migrator = context.Database.GetService<Microsoft.EntityFrameworkCore.Migrations.IMigrator>();
        await migrator.MigrateAsync("20261121142534_AddCalendarEventParticipants");

        await context.Database.ExecuteSqlRawAsync("""
            INSERT INTO FamilyMembers (Name, IsActive, SortOrder, CreatedAt, UpdatedAt)
            VALUES ('Anna', 1, 1, 639297000000000000, 639297000000000000);

            INSERT INTO Recipes (Title, Servings, ServingsUnit, IsFavorite, CreatedAt, UpdatedAt)
            VALUES ('Befintligt recept', 4, 'portioner', 0, 639297000000000000, 639297000000000000);
            """);

        await context.Database.MigrateAsync();

        var appliedAfter = (await context.Database.GetAppliedMigrationsAsync()).ToList();
        appliedAfter.Should().Contain(m => m.Contains("AddRecipeRatings"));

        var recipe = await context.Recipes.AsNoTracking().SingleAsync();
        recipe.Title.Should().Be("Befintligt recept");
        var member = await context.FamilyMembers.AsNoTracking().SingleAsync();
        member.Name.Should().Be("Anna");

        (await context.RecipeRatings.CountAsync()).Should().Be(0);
    }

    [Fact]
    public async Task Migrate_AddFamilyMemberColorKey_WhenPopulatedDatabase_ShouldAssignDeterministicDistinctColorsAndPreserveRelationships()
    {
        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseSqlite($"Data Source={_dbPath}")
            .Options;

        await using var context = new AppDbContext(options);

        var migrator = context.Database.GetService<Microsoft.EntityFrameworkCore.Migrations.IMigrator>();
        await migrator.MigrateAsync("20261121145852_AddRecipeRatings");

        await context.Database.ExecuteSqlRawAsync("""
            INSERT INTO FamilyMembers (Id, Name, IsActive, SortOrder, CreatedAt, UpdatedAt)
            VALUES
                (1, 'Anna', 1, 2, 639297000000000000, 639297000000000000),
                (2, 'Erik', 1, 1, 639297000000000000, 639297000000000000),
                (3, 'Lisa', 0, 0, 639297000000000000, 639297000000000000);

            INSERT INTO Recipes (Id, Title, Servings, ServingsUnit, IsFavorite, CreatedAt, UpdatedAt)
            VALUES (1, 'Pannkakor', 4, 'portioner', 0, 639297000000000000, 639297000000000000);

            INSERT INTO RecipeRatings (RecipeId, FamilyMemberId, Stars, CreatedAt, UpdatedAt)
            VALUES (1, 1, 5, 639297000000000000, 639297000000000000);

            INSERT INTO CalendarEvents (Id, Title, StartDate, IsAllDay, RecurrenceIntervalWeeks, RecurrenceDaysOfWeekMask, CreatedAt, UpdatedAt)
            VALUES (1, 'Träning', '2026-11-21', 1, 0, 0, 639297000000000000, 639297000000000000);

            INSERT INTO CalendarEventParticipants (CalendarEventId, FamilyMemberId)
            VALUES (1, 2);
            """);

        await context.Database.MigrateAsync();

        var appliedAfter = (await context.Database.GetAppliedMigrationsAsync()).ToList();
        appliedAfter.Should().Contain(m => m.Contains("AddFamilyMemberColorKey"));

        var members = await context.FamilyMembers.AsNoTracking().OrderBy(m => m.Id).ToListAsync();
        members.Should().HaveCount(3);
        members[0].ColorKey.Should().Be("sage");
        members[1].ColorKey.Should().Be("lavender");
        members[2].ColorKey.Should().Be("dusty-blue");

        var rating = await context.RecipeRatings.AsNoTracking().SingleAsync();
        rating.FamilyMemberId.Should().Be(1);
        rating.Stars.Should().Be(5);

        var participant = await context.CalendarEventParticipants.AsNoTracking().SingleAsync();
        participant.FamilyMemberId.Should().Be(2);
    }

    [Fact]
    public async Task Migrate_AddHouseholdFinanceFoundation_WhenExistingDatabasePresent_ShouldApplyCleanlyAndSeedCategories()
    {
        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseSqlite($"Data Source={_dbPath}")
            .Options;

        await using var context = new AppDbContext(options);

        var migrator = context.Database.GetService<Microsoft.EntityFrameworkCore.Migrations.IMigrator>();
        await migrator.MigrateAsync("20261208120000_AddTodoItemAssignedFamilyMember");

        await DbInitializer.InitializeAsync(context, NullLogger.Instance);

        var appliedAfter = (await context.Database.GetAppliedMigrationsAsync()).ToList();
        appliedAfter.Should().Contain(m => m.Contains("AddHouseholdFinanceFoundation"));

        var expenseCategories = await context.ExpenseCategories.AsNoTracking().ToListAsync();
        expenseCategories.Should().HaveCount(12);
        (await context.Expenses.CountAsync()).Should().Be(0);
    }

    [Fact]
    public async Task Migrate_AddMerchantRegistryAndJarvis_WhenExistingEcon1ExpensesPresent_ShouldBackfillMerchantsDeterministically()
    {
        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseSqlite($"Data Source={_dbPath}")
            .Options;

        await using var context = new AppDbContext(options);

        var migrator = context.Database.GetService<Microsoft.EntityFrameworkCore.Migrations.IMigrator>();
        await migrator.MigrateAsync("20261218140000_AddHouseholdFinanceFoundation");

        await context.Database.ExecuteSqlRawAsync("""
            INSERT INTO ExpenseCategories (Id, Key, Name, SortOrder, IsSystem, IsArchived, CreatedAt, UpdatedAt)
            VALUES
                (1, 'housing', 'Boende', 1, 1, 0, 639297000000000000, 639297000000000000),
                (2, 'groceries', 'Mat & livsmedel', 2, 1, 0, 639297000000000000, 639297000000000000);

            INSERT INTO Expenses (Amount, CurrencyCode, Date, Merchant, CategoryId, Notes, Source, IsRecurringInstance, CreatedAt, UpdatedAt)
            VALUES
                ('500.00', 'SEK', '2026-12-01', 'Willys', 2, 'Mat 1', 0, 0, 639297000000000000, 639297000000000000),
                ('300.00', 'SEK', '2026-12-05', '  willys ', 2, 'Mat 2', 0, 0, 639297000000000000, 639297000000000000),
                ('200.00', 'SEK', '2026-12-10', 'WILLYS', 1, 'Annat', 0, 0, 639297000000000000, 639297000000000000),
                ('150.00', 'SEK', '2026-12-12', NULL, 1, 'Utan butik', 0, 0, 639297000000000000, 639297000000000000);
            """);

        await DbInitializer.InitializeAsync(context, NullLogger.Instance);

        var appliedAfter = (await context.Database.GetAppliedMigrationsAsync()).ToList();
        appliedAfter.Should().Contain(m => m.Contains("AddMerchantRegistryAndJarvis"));

        var merchants = await context.Merchants.AsNoTracking().ToListAsync();
        merchants.Should().ContainSingle();
        merchants[0].NormalizedName.Should().Be("willys");
        merchants[0].DefaultCategoryId.Should().Be(2); // Most frequent category

        var expenses = await context.Expenses.AsNoTracking().OrderBy(e => e.Date).ToListAsync();
        expenses.Should().HaveCount(4);
        expenses[0].MerchantId.Should().Be(merchants[0].Id);
        expenses[1].MerchantId.Should().Be(merchants[0].Id);
        expenses[2].MerchantId.Should().Be(merchants[0].Id);
        expenses[2].CategoryId.Should().Be(1); // Historical category preserved!
        expenses[3].MerchantId.Should().BeNull();
        expenses.Sum(e => e.Amount).Should().Be(1150.00m);
    }

    [Fact]
    public async Task Migrate_AddCalendarArchitectureAndPersonalProfiles_WhenExistingCalendarDataPresent_ShouldPreserveAllDataAndEnableNewTables()
    {
        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseSqlite($"Data Source={_dbPath}")
            .Options;

        await using var context = new AppDbContext(options);

        var migrator = context.Database.GetService<Microsoft.EntityFrameworkCore.Migrations.IMigrator>();
        await migrator.MigrateAsync("20261219110000_AddHouseholdBudgets");

        await context.Database.ExecuteSqlRawAsync("""
            INSERT INTO FamilyMembers (Id, Name, ColorKey, IsActive, SortOrder, CreatedAt, UpdatedAt)
            VALUES (1, 'Anna', 'lavender', 1, 1, 639297000000000000, 639297000000000000);

            INSERT INTO CalendarEvents (Id, Title, StartDate, IsAllDay, StartTime, EndTime, RecurrenceIntervalWeeks, RecurrenceDaysOfWeekMask, CreatedAt, UpdatedAt)
            VALUES (10, 'Befintlig kalenderhändelse', '2026-12-20', 0, '10:00:00', '11:00:00', 0, 0, 639297000000000000, 639297000000000000);

            INSERT INTO CalendarEventParticipants (CalendarEventId, FamilyMemberId)
            VALUES (10, 1);
            """);

        await context.Database.MigrateAsync();

        var appliedAfter = (await context.Database.GetAppliedMigrationsAsync()).ToList();
        appliedAfter.Should().Contain(m => m.Contains("AddCalendarArchitectureAndPersonalProfiles"));

        var member = await context.FamilyMembers.AsNoTracking().SingleAsync(m => m.Id == 1);
        member.Name.Should().Be("Anna");
        member.ColorKey.Should().Be("lavender");
        member.DefaultCalendarVisibility.Should().Be(Phew.Core.Models.CalendarVisibility.Family);

        var ev = await context.CalendarEvents
            .AsNoTracking()
            .Include(e => e.Participants)
            .SingleAsync(e => e.Id == 10);
        ev.Title.Should().Be("Befintlig kalenderhändelse");
        ev.CalendarSourceId.Should().BeNull();
        ev.OwnerFamilyMemberId.Should().BeNull();
        ev.Visibility.Should().Be(Phew.Core.Models.CalendarVisibility.Family);
        ev.Participants.Should().ContainSingle(p => p.FamilyMemberId == 1);

        (await context.CalendarSources.CountAsync()).Should().Be(0);
        (await context.ExternalCalendarEvents.CountAsync()).Should().Be(0);
        (await context.ExternalCalendarEventParticipants.CountAsync()).Should().Be(0);
    }
}

