using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;
using Phew.Core.Models;

namespace Phew.Infrastructure.Data;

public class AppDbContext : DbContext
{
    public AppDbContext(DbContextOptions<AppDbContext> options) : base(options)
    {
    }

    protected override void OnConfiguring(DbContextOptionsBuilder optionsBuilder)
    {
        base.OnConfiguring(optionsBuilder);
        optionsBuilder.ConfigureWarnings(w => w.Ignore(RelationalEventId.PendingModelChangesWarning));
    }

    public DbSet<Recipe> Recipes => Set<Recipe>();
    public DbSet<Ingredient> Ingredients => Set<Ingredient>();
    public DbSet<InstructionStep> Instructions => Set<InstructionStep>();
    public DbSet<Category> Categories => Set<Category>();
    public DbSet<RecipeCategory> RecipeCategories => Set<RecipeCategory>();
    public DbSet<ShoppingListItem> ShoppingListItems => Set<ShoppingListItem>();
    public DbSet<WeeklyMenu> WeeklyMenus => Set<WeeklyMenu>();
    public DbSet<WeeklyMenuDay> WeeklyMenuDays => Set<WeeklyMenuDay>();
    public DbSet<WeeklyMenuDayCategory> WeeklyMenuDayCategories => Set<WeeklyMenuDayCategory>();
    public DbSet<WeeklyMenuPantryItem> WeeklyMenuPantryItems => Set<WeeklyMenuPantryItem>();
    public DbSet<WeeklyMenuShoppingContribution> WeeklyMenuShoppingContributions => Set<WeeklyMenuShoppingContribution>();
    public DbSet<CalendarEvent> CalendarEvents => Set<CalendarEvent>();
    public DbSet<CalendarEventException> CalendarEventExceptions => Set<CalendarEventException>();
    public DbSet<CalendarEventParticipant> CalendarEventParticipants => Set<CalendarEventParticipant>();
    public DbSet<CalendarEventExceptionParticipant> CalendarEventExceptionParticipants => Set<CalendarEventExceptionParticipant>();
    public DbSet<CalendarSource> CalendarSources => Set<CalendarSource>();
    public DbSet<ExternalCalendarAccount> ExternalCalendarAccounts => Set<ExternalCalendarAccount>();
    public DbSet<ExternalCalendarAccountToken> ExternalCalendarAccountTokens => Set<ExternalCalendarAccountToken>();
    public DbSet<ExternalCalendar> ExternalCalendars => Set<ExternalCalendar>();
    public DbSet<ExternalCalendarEvent> ExternalCalendarEvents => Set<ExternalCalendarEvent>();
    public DbSet<ExternalCalendarEventParticipant> ExternalCalendarEventParticipants => Set<ExternalCalendarEventParticipant>();
    public DbSet<PushSubscriptionEntity> PushSubscriptions => Set<PushSubscriptionEntity>();
    public DbSet<CalendarReminderDelivery> CalendarReminderDeliveries => Set<CalendarReminderDelivery>();
    public DbSet<ScheduleReminderRule> ScheduleReminderRules => Set<ScheduleReminderRule>();
    public DbSet<CalendarReminderSystemState> CalendarReminderSystemStates => Set<CalendarReminderSystemState>();
    public DbSet<TodoList> TodoLists => Set<TodoList>();
    public DbSet<TodoItem> TodoItems => Set<TodoItem>();
    public DbSet<FamilyMember> FamilyMembers => Set<FamilyMember>();
    public DbSet<RecipeRating> RecipeRatings => Set<RecipeRating>();
    public DbSet<ShoppingListSyncState> ShoppingListSyncStates => Set<ShoppingListSyncState>();
    public DbSet<ShoppingListSyncClient> ShoppingListSyncClients => Set<ShoppingListSyncClient>();
    public DbSet<ShoppingListSyncReceipt> ShoppingListSyncReceipts => Set<ShoppingListSyncReceipt>();
    public DbSet<ShoppingListSyncItemMapping> ShoppingListSyncItemMappings => Set<ShoppingListSyncItemMapping>();
    public DbSet<OfflineMutationReceipt> OfflineMutationReceipts => Set<OfflineMutationReceipt>();
    public DbSet<ExpenseCategory> ExpenseCategories => Set<ExpenseCategory>();
    public DbSet<Expense> Expenses => Set<Expense>();
    public DbSet<Merchant> Merchants => Set<Merchant>();
    public DbSet<MerchantAlias> MerchantAliases => Set<MerchantAlias>();
    public DbSet<FinanceQuickRegistrationReceipt> FinanceQuickRegistrationReceipts => Set<FinanceQuickRegistrationReceipt>();
    public DbSet<RecurringExpenseRule> RecurringExpenseRules => Set<RecurringExpenseRule>();
    public DbSet<RecurringExpenseOccurrence> RecurringExpenseOccurrences => Set<RecurringExpenseOccurrence>();
    public DbSet<HouseholdBudget> HouseholdBudgets => Set<HouseholdBudget>();

    protected override void ConfigureConventions(ModelConfigurationBuilder configurationBuilder)
    {
        // SQLite cannot ORDER BY DateTimeOffset. Store as UTC ticks (INTEGER) so that
        // sorting and comparisons are translated server-side and remain correct.
        configurationBuilder.Properties<DateTimeOffset>()
            .HaveConversion<UtcTicksDateTimeOffsetConverter>();
    }

    private sealed class UtcTicksDateTimeOffsetConverter : ValueConverter<DateTimeOffset, long>
    {
        public UtcTicksDateTimeOffsetConverter()
            : base(
                v => v.UtcTicks,
                v => new DateTimeOffset(v, TimeSpan.Zero))
        {
        }
    }

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        base.OnModelCreating(modelBuilder);

        // Recipe
        modelBuilder.Entity<Recipe>(entity =>
        {
            entity.HasKey(e => e.Id);
            entity.Property(e => e.Title).IsRequired().HasMaxLength(200);
            entity.Property(e => e.SourceUrl).HasMaxLength(2000);
            entity.Property(e => e.SourceHost).HasMaxLength(100);
            entity.Property(e => e.ImagePath).HasMaxLength(500);
            entity.Property(e => e.ServingsUnit).IsRequired().HasMaxLength(50);
            entity.HasIndex(e => e.Title);
            entity.HasIndex(e => e.IsFavorite);

            entity.HasMany(e => e.Ingredients)
                .WithOne(e => e.Recipe)
                .HasForeignKey(e => e.RecipeId)
                .OnDelete(DeleteBehavior.Cascade);

            entity.HasMany(e => e.Instructions)
                .WithOne(e => e.Recipe)
                .HasForeignKey(e => e.RecipeId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        // Ingredient
        modelBuilder.Entity<Ingredient>(entity =>
        {
            entity.HasKey(e => e.Id);
            entity.Property(e => e.RawText).IsRequired();
            entity.Property(e => e.Name).IsRequired().HasMaxLength(200);
            entity.Property(e => e.Unit).HasMaxLength(30);
            entity.Property(e => e.Comment).HasMaxLength(200);
            entity.Property(e => e.Preparation).HasMaxLength(200);
            entity.Property(e => e.GroupHeader).HasMaxLength(100);
            entity.Property(e => e.Quantity).HasPrecision(10, 2);
            entity.Property(e => e.QuantityMax).HasPrecision(10, 2);
        });

        // InstructionStep
        modelBuilder.Entity<InstructionStep>(entity =>
        {
            entity.HasKey(e => e.Id);
            entity.Property(e => e.InstructionText).IsRequired();
            entity.Property(e => e.GroupHeader).HasMaxLength(100);
        });

        // Category
        modelBuilder.Entity<Category>(entity =>
        {
            entity.HasKey(e => e.Id);
            entity.Property(e => e.Name).IsRequired().HasMaxLength(100);
            entity.Property(e => e.ColorHex).HasMaxLength(9);
            entity.HasIndex(e => e.Name).IsUnique();
        });

        // RecipeCategory (Join Table)
        modelBuilder.Entity<RecipeCategory>(entity =>
        {
            entity.HasKey(rc => new { rc.RecipeId, rc.CategoryId });

            entity.HasOne(rc => rc.Recipe)
                .WithMany(r => r.RecipeCategories)
                .HasForeignKey(rc => rc.RecipeId)
                .OnDelete(DeleteBehavior.Cascade);

            entity.HasOne(rc => rc.Category)
                .WithMany(c => c.RecipeCategories)
                .HasForeignKey(rc => rc.CategoryId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        // ShoppingListItem
        modelBuilder.Entity<ShoppingListItem>(entity =>
        {
            entity.HasKey(e => e.Id);
            entity.Property(e => e.RawText).IsRequired();
            entity.Property(e => e.Name).IsRequired().HasMaxLength(200);
            entity.Property(e => e.Unit).HasMaxLength(30);
            entity.Property(e => e.Comment).HasMaxLength(500);
            entity.Property(e => e.Department).HasMaxLength(100);
            entity.Property(e => e.Quantity).HasPrecision(10, 2);
            entity.Property(e => e.QuantityMax).HasPrecision(10, 2);
            entity.Property(e => e.SortOrder).HasDefaultValue(0);
            entity.Property(e => e.IsUrgent).HasDefaultValue(false);

            entity.HasOne(e => e.Recipe)
                .WithMany()
                .HasForeignKey(e => e.RecipeId)
                .OnDelete(DeleteBehavior.SetNull);
        });

        // WeeklyMenu
        modelBuilder.Entity<WeeklyMenu>(entity =>
        {
            entity.HasKey(e => e.Id);
            entity.HasIndex(e => e.WeekStartDate).IsUnique();
            entity.HasIndex(e => new { e.IsoYear, e.IsoWeek }).IsUnique();
            entity.HasIndex(e => e.Status);

            entity.HasMany(e => e.Days)
                .WithOne(d => d.WeeklyMenu)
                .HasForeignKey(d => d.WeeklyMenuId)
                .OnDelete(DeleteBehavior.Cascade);

            entity.HasMany(e => e.PantryItems)
                .WithOne(p => p.WeeklyMenu)
                .HasForeignKey(p => p.WeeklyMenuId)
                .OnDelete(DeleteBehavior.Cascade);

            entity.HasMany(e => e.ShoppingContributions)
                .WithOne(c => c.WeeklyMenu)
                .HasForeignKey(c => c.WeeklyMenuId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        // WeeklyMenuDay
        modelBuilder.Entity<WeeklyMenuDay>(entity =>
        {
            entity.HasKey(e => e.Id);
            entity.HasIndex(e => new { e.WeeklyMenuId, e.DayIndex }).IsUnique();
            entity.HasIndex(e => new { e.WeeklyMenuId, e.Date }).IsUnique();

            entity.HasOne(e => e.Recipe)
                .WithMany()
                .HasForeignKey(e => e.RecipeId)
                .OnDelete(DeleteBehavior.SetNull);
        });

        // WeeklyMenuDayCategory (Join Table)
        modelBuilder.Entity<WeeklyMenuDayCategory>(entity =>
        {
            entity.HasKey(dc => new { dc.WeeklyMenuDayId, dc.CategoryId });

            entity.HasOne(dc => dc.WeeklyMenuDay)
                .WithMany(d => d.SelectedCategories)
                .HasForeignKey(dc => dc.WeeklyMenuDayId)
                .OnDelete(DeleteBehavior.Cascade);

            entity.HasOne(dc => dc.Category)
                .WithMany()
                .HasForeignKey(dc => dc.CategoryId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        // WeeklyMenuPantryItem
        modelBuilder.Entity<WeeklyMenuPantryItem>(entity =>
        {
            entity.HasKey(e => e.Id);
            entity.Property(e => e.IngredientName).IsRequired().HasMaxLength(150);
        });

        // WeeklyMenuShoppingContribution
        modelBuilder.Entity<WeeklyMenuShoppingContribution>(entity =>
        {
            entity.HasKey(e => e.Id);
            entity.Property(e => e.ContributionKey).IsRequired().HasMaxLength(250);
            entity.Property(e => e.Unit).HasMaxLength(30);
            entity.Property(e => e.AddedQuantity).HasPrecision(10, 2);
            entity.Property(e => e.AddedQuantityMax).HasPrecision(10, 2);
            entity.HasIndex(e => new { e.WeeklyMenuId, e.DayIndex, e.RecipeId, e.ContributionKey }).IsUnique();
            entity.HasIndex(e => e.WeekStartDate);
        });

        // CalendarEvent
        modelBuilder.Entity<CalendarEvent>(entity =>
        {
            entity.ToTable(t =>
            {
                t.HasCheckConstraint(
                    "CK_CalendarEvents_RecurrenceIntervalWeeks",
                    "RecurrenceIntervalWeeks >= 0 AND RecurrenceIntervalWeeks <= 52");
                t.HasCheckConstraint(
                    "CK_CalendarEvents_AllDayTimes",
                    "(IsAllDay = 1 AND StartTime IS NULL AND EndTime IS NULL) OR (IsAllDay = 0 AND StartTime IS NOT NULL)");
            });

            entity.HasKey(e => e.Id);
            entity.Property(e => e.Title).IsRequired().HasMaxLength(CalendarEvent.MaxTitleLength);
            entity.Property(e => e.Location).HasMaxLength(CalendarEvent.MaxLocationLength);
            entity.Property(e => e.Notes).HasMaxLength(CalendarEvent.MaxNotesLength);
            entity.Property(e => e.FamilyMembersCsv).HasMaxLength(CalendarEvent.MaxFamilyMembersCsvLength);
            entity.Property(e => e.IsAllDay).HasDefaultValue(false);
            entity.Property(e => e.RecurrenceIntervalWeeks).HasDefaultValue(0);
            entity.Property(e => e.RecurrenceDaysOfWeekMask).HasDefaultValue(0);
            entity.Property(e => e.Visibility).HasDefaultValue(CalendarVisibility.Family);

            entity.HasIndex(e => new { e.StartDate, e.RecurrenceEndDate })
                .HasDatabaseName("IX_CalendarEvents_StartDate_RecurrenceEndDate");
            entity.HasIndex(e => e.RecurrenceIntervalWeeks)
                .HasDatabaseName("IX_CalendarEvents_RecurrenceIntervalWeeks");
            entity.HasIndex(e => e.CalendarSourceId)
                .HasDatabaseName("IX_CalendarEvents_CalendarSourceId");
            entity.HasIndex(e => e.OwnerFamilyMemberId)
                .HasDatabaseName("IX_CalendarEvents_OwnerFamilyMemberId");

            entity.HasOne(e => e.CalendarSource)
                .WithMany()
                .HasForeignKey(e => e.CalendarSourceId)
                .OnDelete(DeleteBehavior.SetNull);

            entity.HasOne(e => e.OwnerFamilyMember)
                .WithMany()
                .HasForeignKey(e => e.OwnerFamilyMemberId)
                .OnDelete(DeleteBehavior.SetNull);

            entity.HasMany(e => e.Exceptions)
                .WithOne(ex => ex.CalendarEvent)
                .HasForeignKey(ex => ex.CalendarEventId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        // CalendarEventException
        modelBuilder.Entity<CalendarEventException>(entity =>
        {
            entity.HasKey(e => e.Id);
            entity.Property(e => e.OverrideTitle).HasMaxLength(CalendarEvent.MaxTitleLength);
            entity.Property(e => e.OverrideLocation).HasMaxLength(CalendarEvent.MaxLocationLength);
            entity.Property(e => e.OverrideNotes).HasMaxLength(CalendarEvent.MaxNotesLength);
            entity.Property(e => e.OverrideFamilyMembersCsv).HasMaxLength(CalendarEvent.MaxFamilyMembersCsvLength);
            entity.Property(e => e.IsCancelled).HasDefaultValue(false);
            entity.Property(e => e.OverrideReminderCleared).HasDefaultValue(false);
            entity.Property(e => e.OverrideParticipants).HasDefaultValue(false);

            entity.HasIndex(e => new { e.CalendarEventId, e.OriginalDate })
                .IsUnique()
                .HasDatabaseName("IX_CalendarEventExceptions_CalendarEventId_OriginalDate");
            entity.HasIndex(e => e.OverrideDate)
                .HasDatabaseName("IX_CalendarEventExceptions_OverrideDate");
        });

        // CalendarEventParticipant (Join Table)
        modelBuilder.Entity<CalendarEventParticipant>(entity =>
        {
            entity.HasKey(p => new { p.CalendarEventId, p.FamilyMemberId });

            entity.HasIndex(p => p.FamilyMemberId)
                .HasDatabaseName("IX_CalendarEventParticipants_FamilyMemberId");

            entity.HasOne(p => p.CalendarEvent)
                .WithMany(e => e.Participants)
                .HasForeignKey(p => p.CalendarEventId)
                .OnDelete(DeleteBehavior.Cascade);

            entity.HasOne(p => p.FamilyMember)
                .WithMany()
                .HasForeignKey(p => p.FamilyMemberId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        // CalendarEventExceptionParticipant (Join Table)
        modelBuilder.Entity<CalendarEventExceptionParticipant>(entity =>
        {
            entity.HasKey(p => new { p.CalendarEventExceptionId, p.FamilyMemberId });

            entity.HasIndex(p => p.FamilyMemberId)
                .HasDatabaseName("IX_CalendarEventExceptionParticipants_FamilyMemberId");

            entity.HasOne(p => p.CalendarEventException)
                .WithMany(ex => ex.Participants)
                .HasForeignKey(p => p.CalendarEventExceptionId)
                .OnDelete(DeleteBehavior.Cascade);

            entity.HasOne(p => p.FamilyMember)
                .WithMany()
                .HasForeignKey(p => p.FamilyMemberId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        // PushSubscriptionEntity
        modelBuilder.Entity<PushSubscriptionEntity>(entity =>
        {
            entity.HasKey(e => e.Id);
            entity.Property(e => e.Endpoint).IsRequired().HasMaxLength(PushSubscriptionEntity.MaxEndpointLength);
            entity.Property(e => e.P256dh).IsRequired().HasMaxLength(PushSubscriptionEntity.MaxP256dhLength);
            entity.Property(e => e.Auth).IsRequired().HasMaxLength(PushSubscriptionEntity.MaxAuthLength);
            entity.Property(e => e.DeviceLabel).HasMaxLength(PushSubscriptionEntity.MaxDeviceLabelLength);
            entity.Property(e => e.IsActive).HasDefaultValue(true);
            entity.Property(e => e.ConsecutiveFailures).HasDefaultValue(0);

            entity.HasIndex(e => e.Endpoint)
                .IsUnique()
                .HasDatabaseName("IX_PushSubscriptions_Endpoint");
            entity.HasIndex(e => e.IsActive)
                .HasDatabaseName("IX_PushSubscriptions_IsActive");
        });

        modelBuilder.Entity<ScheduleReminderRule>(entity =>
        {
            entity.HasOne<PushSubscriptionEntity>().WithMany().HasForeignKey(r => r.PushSubscriptionId).OnDelete(DeleteBehavior.Cascade);
            entity.HasOne<CalendarSource>().WithMany().HasForeignKey(r => r.SourceId).OnDelete(DeleteBehavior.Cascade);
            entity.HasOne<FamilyMember>().WithMany().HasForeignKey(r => r.OwnerId).OnDelete(DeleteBehavior.Cascade);
            entity.HasIndex(r => new { r.SourceId, r.OwnerId, r.Code });
        });

        // CalendarReminderDelivery
        modelBuilder.Entity<CalendarReminderDelivery>(entity =>
        {
            entity.HasKey(e => e.Id);
            entity.Property(e => e.Status).IsRequired();
            entity.Property(e => e.AttemptCount).HasDefaultValue(0);
            entity.Property(e => e.LeaseToken).HasMaxLength(CalendarReminderDelivery.MaxLeaseTokenLength);
            entity.Property(e => e.LastError).HasMaxLength(CalendarReminderDelivery.MaxLastErrorLength);
            entity.Property(e => e.ScheduleMessage).HasMaxLength(CalendarReminderDelivery.MaxMessageLength);
            entity.HasOne(e => e.ScheduleEvent).WithMany().HasForeignKey(e => e.ScheduleEventId)
                .OnDelete(DeleteBehavior.Cascade);
            entity.HasIndex(e => new { e.ScheduleEventId, e.PushSubscriptionId });
            entity.HasIndex(e => new { e.ScheduleRuleId, e.ScheduleEventId }).IsUnique();
            entity.ToTable(t => t.HasCheckConstraint("CK_Reminder_Target",
                "(CalendarEventId IS NOT NULL AND ScheduleEventId IS NULL) OR " +
                "(CalendarEventId IS NULL AND ScheduleEventId IS NOT NULL AND ScheduleOwnerId IS NOT NULL AND ScheduleTiming IS NOT NULL)"));

            entity.HasIndex(e => new
            {
                e.CalendarEventId,
                e.OccurrenceOriginalDate,
                e.ScheduledTriggerUtc,
                e.PushSubscriptionId
            })
                .IsUnique()
                .HasDatabaseName("IX_CalendarReminderDeliveries_UniqueOccurrenceDevice");

            entity.HasIndex(e => new { e.Status, e.NextAttemptAtUtc, e.LockedUntilUtc })
                .HasDatabaseName("IX_CalendarReminderDeliveries_WorkQueue");

            entity.HasIndex(e => new { e.Status, e.ExpiresAtUtc })
                .HasDatabaseName("IX_CalendarReminderDeliveries_Expiry");

            entity.HasIndex(e => e.CreatedAt)
                .HasDatabaseName("IX_CalendarReminderDeliveries_CreatedAt");

            entity.HasOne(e => e.CalendarEvent)
                .WithMany()
                .HasForeignKey(e => e.CalendarEventId)
                .OnDelete(DeleteBehavior.Cascade);

            entity.HasOne(e => e.PushSubscription)
                .WithMany()
                .HasForeignKey(e => e.PushSubscriptionId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        // CalendarReminderSystemState
        modelBuilder.Entity<CalendarReminderSystemState>(entity =>
        {
            entity.HasKey(e => e.Id);
            entity.Property(e => e.Id).ValueGeneratedNever();
        });

        // TodoList
        modelBuilder.Entity<TodoList>(entity =>
        {
            entity.HasKey(e => e.Id);
            entity.Property(e => e.Name).IsRequired().HasMaxLength(TodoList.MaxNameLength);
            entity.Property(e => e.SortOrder).HasDefaultValue(0);
            entity.Property(e => e.IsArchived).HasDefaultValue(false);

            entity.HasIndex(e => new { e.IsArchived, e.SortOrder })
                .HasDatabaseName("IX_TodoLists_IsArchived_SortOrder");

            entity.HasMany(e => e.Items)
                .WithOne(i => i.TodoList)
                .HasForeignKey(i => i.TodoListId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        // TodoItem
        modelBuilder.Entity<TodoItem>(entity =>
        {
            entity.HasKey(e => e.Id);
            entity.Property(e => e.Title).IsRequired().HasMaxLength(TodoItem.MaxTitleLength);
            entity.Property(e => e.Notes).HasMaxLength(TodoItem.MaxNotesLength);
            entity.Property(e => e.IsCompleted).HasDefaultValue(false);
            entity.Property(e => e.SortOrder).HasDefaultValue(0);

            entity.HasIndex(e => new { e.TodoListId, e.SortOrder })
                .HasDatabaseName("IX_TodoItems_TodoListId_SortOrder");

            entity.HasIndex(e => e.AssignedFamilyMemberId)
                .HasDatabaseName("IX_TodoItems_AssignedFamilyMemberId");

            entity.HasOne(e => e.AssignedFamilyMember)
                .WithMany()
                .HasForeignKey(e => e.AssignedFamilyMemberId)
                .OnDelete(DeleteBehavior.SetNull);
        });

        // FamilyMember
        modelBuilder.Entity<FamilyMember>(entity =>
        {
            entity.HasKey(e => e.Id);
            entity.Property(e => e.Name)
                .IsRequired()
                .HasMaxLength(FamilyMember.MaxNameLength)
                .UseCollation("NOCASE");
            entity.Property(e => e.ColorKey)
                .IsRequired()
                .HasMaxLength(FamilyMember.MaxColorKeyLength)
                .HasDefaultValue(FamilyMemberColorPalette.DefaultKey);
            entity.Property(e => e.IsActive).HasDefaultValue(true);
            entity.Property(e => e.SortOrder).HasDefaultValue(0);
            entity.Property(e => e.DefaultCalendarVisibility).HasDefaultValue(CalendarVisibility.Family);

            entity.HasIndex(e => e.Name)
                .IsUnique()
                .HasDatabaseName("IX_FamilyMembers_Name");

            entity.HasIndex(e => new { e.IsActive, e.SortOrder })
                .HasDatabaseName("IX_FamilyMembers_IsActive_SortOrder");
        });

        // RecipeRating
        modelBuilder.Entity<RecipeRating>(entity =>
        {
            entity.HasKey(e => e.Id);
            entity.Property(e => e.Stars).IsRequired();

            entity.ToTable(t => t.HasCheckConstraint(
                "CK_RecipeRatings_Stars",
                $"Stars >= {RecipeRating.MinStars} AND Stars <= {RecipeRating.MaxStars}"));

            entity.HasIndex(e => new { e.RecipeId, e.FamilyMemberId })
                .IsUnique()
                .HasDatabaseName("IX_RecipeRatings_RecipeId_FamilyMemberId");

            entity.HasIndex(e => e.FamilyMemberId)
                .HasDatabaseName("IX_RecipeRatings_FamilyMemberId");

            entity.HasOne(e => e.Recipe)
                .WithMany(r => r.Ratings)
                .HasForeignKey(e => e.RecipeId)
                .OnDelete(DeleteBehavior.Cascade);

            entity.HasOne(e => e.FamilyMember)
                .WithMany()
                .HasForeignKey(e => e.FamilyMemberId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        // ShoppingListSyncState (singleton row Id = 1)
        modelBuilder.Entity<ShoppingListSyncState>(entity =>
        {
            entity.HasKey(e => e.Id);
            entity.Property(e => e.Id).ValueGeneratedNever();
            entity.Property(e => e.DatasetId).IsRequired().HasMaxLength(ShoppingListSyncProtocol.MaxIdentityTokenLength);
            entity.Property(e => e.SyncEpoch).IsRequired().HasMaxLength(ShoppingListSyncProtocol.MaxIdentityTokenLength);
            entity.Property(e => e.ServerRevision).IsRequired();
        });

        // ShoppingListSyncClient
        modelBuilder.Entity<ShoppingListSyncClient>(entity =>
        {
            entity.HasKey(e => e.ClientId);
            entity.Property(e => e.ClientId).IsRequired().HasMaxLength(ShoppingListSyncProtocol.MaxClientIdLength);
            entity.Property(e => e.LastAcceptedSeq).IsRequired();
        });

        // ShoppingListSyncReceipt
        modelBuilder.Entity<ShoppingListSyncReceipt>(entity =>
        {
            entity.HasKey(e => e.Id);
            entity.Property(e => e.ClientId).IsRequired().HasMaxLength(ShoppingListSyncProtocol.MaxClientIdLength);
            entity.Property(e => e.OpId).IsRequired().HasMaxLength(ShoppingListSyncProtocol.MaxOpIdLength);
            entity.Property(e => e.OperationType).IsRequired().HasMaxLength(32);
            entity.Property(e => e.PayloadHash).IsRequired().HasMaxLength(64);
            entity.Property(e => e.Outcome).IsRequired().HasMaxLength(64);
            entity.Property(e => e.LocalItemId).HasMaxLength(ShoppingListSyncProtocol.MaxLocalItemIdLength);

            entity.HasIndex(e => new { e.ClientId, e.OpId })
                .IsUnique()
                .HasDatabaseName("IX_ShoppingListSyncReceipts_ClientId_OpId");
        });

        // ShoppingListSyncItemMapping
        modelBuilder.Entity<ShoppingListSyncItemMapping>(entity =>
        {
            entity.HasKey(e => e.Id);
            entity.Property(e => e.ClientId).IsRequired().HasMaxLength(ShoppingListSyncProtocol.MaxClientIdLength);
            entity.Property(e => e.LocalItemId).IsRequired().HasMaxLength(ShoppingListSyncProtocol.MaxLocalItemIdLength);
            entity.Property(e => e.InitialQuantity).HasPrecision(10, 2);
            entity.Property(e => e.InitialQuantityMax).HasPrecision(10, 2);
            entity.Property(e => e.InitialUnit).HasMaxLength(30);
            entity.Property(e => e.InitialName).IsRequired().HasMaxLength(200);

            entity.HasIndex(e => new { e.ClientId, e.LocalItemId })
                .IsUnique()
                .HasDatabaseName("IX_ShoppingListSyncItemMappings_ClientId_LocalItemId");
        });

        // OfflineMutationReceipt (durable restart-safe idempotency for Todo and Calendar offline mutations)
        modelBuilder.Entity<OfflineMutationReceipt>(entity =>
        {
            entity.HasKey(e => new { e.Module, e.OperationId });
            entity.Property(e => e.Module).IsRequired().HasMaxLength(OfflineMutationReceipt.MaxModuleLength);
            entity.Property(e => e.OperationId).IsRequired().HasMaxLength(OfflineMutationReceipt.MaxOperationIdLength);
            entity.Property(e => e.EntityId).IsRequired();
            entity.Property(e => e.RestoreGeneration).IsRequired();
            entity.Property(e => e.CreatedAt).IsRequired();

            entity.HasIndex(e => e.CreatedAt)
                .HasDatabaseName("IX_OfflineMutationReceipts_CreatedAt");
        });

        // ExpenseCategory (Household Finance)
        modelBuilder.Entity<ExpenseCategory>(entity =>
        {
            entity.HasKey(e => e.Id);
            entity.Property(e => e.Key)
                .IsRequired()
                .HasMaxLength(ExpenseCategory.MaxKeyLength);
            entity.Property(e => e.Name)
                .IsRequired()
                .HasMaxLength(ExpenseCategory.MaxNameLength)
                .UseCollation("NOCASE");
            entity.Property(e => e.IconKey).HasMaxLength(ExpenseCategory.MaxIconKeyLength);
            entity.Property(e => e.ColorHex).HasMaxLength(ExpenseCategory.MaxColorHexLength);
            entity.Property(e => e.SortOrder).HasDefaultValue(0);
            entity.Property(e => e.IsSystem).HasDefaultValue(true);
            entity.Property(e => e.IsArchived).HasDefaultValue(false);
            entity.Property(e => e.CreatedAt).IsRequired();
            entity.Property(e => e.UpdatedAt).IsRequired();

            entity.HasIndex(e => e.Key)
                .IsUnique()
                .HasDatabaseName("IX_ExpenseCategories_Key");
            entity.HasIndex(e => e.Name)
                .IsUnique()
                .HasDatabaseName("IX_ExpenseCategories_Name");
            entity.HasIndex(e => new { e.IsArchived, e.SortOrder })
                .HasDatabaseName("IX_ExpenseCategories_IsArchived_SortOrder");
        });

        // Expense (Household Finance)
        modelBuilder.Entity<Expense>(entity =>
        {
            entity.HasKey(e => e.Id);
            entity.Property(e => e.Amount)
                .IsRequired()
                .HasPrecision(18, 2);
            entity.Property(e => e.CurrencyCode)
                .IsRequired()
                .HasMaxLength(Expense.MaxCurrencyCodeLength)
                .HasDefaultValue(Expense.DefaultCurrencyCode);
            entity.Property(e => e.Date).IsRequired();
            entity.Property(e => e.Merchant)
                .HasMaxLength(Expense.MaxMerchantLength)
                .UseCollation("NOCASE");
            entity.Property(e => e.Notes).HasMaxLength(Expense.MaxNotesLength);
            entity.Property(e => e.Source)
                .IsRequired()
                .HasDefaultValue(ExpenseSource.Manual);
            entity.Property(e => e.IsRecurringInstance).HasDefaultValue(false);
            entity.Property(e => e.CreatedAt).IsRequired();
            entity.Property(e => e.UpdatedAt).IsRequired();

            entity.HasIndex(e => e.Date)
                .HasDatabaseName("IX_Expenses_Date");
            entity.HasIndex(e => new { e.CategoryId, e.Date })
                .HasDatabaseName("IX_Expenses_CategoryId_Date");
            entity.HasIndex(e => e.Merchant)
                .HasDatabaseName("IX_Expenses_Merchant");
            entity.HasIndex(e => e.PaidByFamilyMemberId)
                .HasDatabaseName("IX_Expenses_PaidByFamilyMemberId");
            entity.HasIndex(e => e.MerchantId)
                .HasDatabaseName("IX_Expenses_MerchantId");
            entity.HasIndex(e => e.RecurringRuleId)
                .HasDatabaseName("IX_Expenses_RecurringRuleId");

            entity.HasOne(e => e.Category)
                .WithMany(c => c.Expenses)
                .HasForeignKey(e => e.CategoryId)
                .OnDelete(DeleteBehavior.Restrict);

            entity.HasOne(e => e.MerchantEntity)
                .WithMany(m => m.Expenses)
                .HasForeignKey(e => e.MerchantId)
                .OnDelete(DeleteBehavior.SetNull);

            entity.HasOne(e => e.RecurringRule)
                .WithMany(r => r.Expenses)
                .HasForeignKey(e => e.RecurringRuleId)
                .OnDelete(DeleteBehavior.SetNull);

            entity.HasOne(e => e.PaidByFamilyMember)
                .WithMany()
                .HasForeignKey(e => e.PaidByFamilyMemberId)
                .OnDelete(DeleteBehavior.SetNull);
        });

        // Merchant (Household Finance Registry)
        modelBuilder.Entity<Merchant>(entity =>
        {
            entity.HasKey(e => e.Id);
            entity.Property(e => e.Name)
                .IsRequired()
                .HasMaxLength(Merchant.MaxNameLength);
            entity.Property(e => e.NormalizedName)
                .IsRequired()
                .HasMaxLength(Merchant.MaxNameLength);
            entity.Property(e => e.IsArchived).HasDefaultValue(false);
            entity.Property(e => e.CreatedAt).IsRequired();
            entity.Property(e => e.UpdatedAt).IsRequired();

            entity.HasIndex(e => e.NormalizedName)
                .IsUnique()
                .HasDatabaseName("IX_Merchants_NormalizedName");
            entity.HasIndex(e => new { e.IsArchived, e.NormalizedName })
                .HasDatabaseName("IX_Merchants_IsArchived_NormalizedName");
            entity.HasIndex(e => e.DefaultCategoryId)
                .HasDatabaseName("IX_Merchants_DefaultCategoryId");

            entity.HasOne(e => e.DefaultCategory)
                .WithMany()
                .HasForeignKey(e => e.DefaultCategoryId)
                .OnDelete(DeleteBehavior.Restrict);
        });

        // MerchantAlias
        modelBuilder.Entity<MerchantAlias>(entity =>
        {
            entity.HasKey(e => e.Id);
            entity.Property(e => e.Alias)
                .IsRequired()
                .HasMaxLength(MerchantAlias.MaxAliasLength);
            entity.Property(e => e.NormalizedAlias)
                .IsRequired()
                .HasMaxLength(MerchantAlias.MaxAliasLength);
            entity.Property(e => e.CreatedAt).IsRequired();

            entity.HasIndex(e => e.NormalizedAlias)
                .IsUnique()
                .HasDatabaseName("IX_MerchantAliases_NormalizedAlias");
            entity.HasIndex(e => e.MerchantId)
                .HasDatabaseName("IX_MerchantAliases_MerchantId");

            entity.HasOne(e => e.Merchant)
                .WithMany(m => m.Aliases)
                .HasForeignKey(e => e.MerchantId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        // FinanceQuickRegistrationReceipt (durable Jarvis idempotency)
        modelBuilder.Entity<FinanceQuickRegistrationReceipt>(entity =>
        {
            entity.HasKey(e => e.IdempotencyKey);
            entity.Property(e => e.IdempotencyKey)
                .IsRequired()
                .HasMaxLength(FinanceQuickRegistrationReceipt.MaxIdempotencyKeyLength);
            entity.Property(e => e.PayloadHash)
                .IsRequired()
                .HasMaxLength(FinanceQuickRegistrationReceipt.MaxPayloadHashLength);
            entity.Property(e => e.ExpenseId).IsRequired();
            entity.Property(e => e.ResponseJson).IsRequired();
            entity.Property(e => e.CreatedAt).IsRequired();

            entity.HasIndex(e => e.CreatedAt)
                .HasDatabaseName("IX_FinanceQuickRegistrationReceipts_CreatedAt");
        });

        // RecurringExpenseRule (ECON-2)
        modelBuilder.Entity<RecurringExpenseRule>(entity =>
        {
            entity.HasKey(e => e.Id);
            entity.Property(e => e.Name)
                .IsRequired()
                .HasMaxLength(RecurringExpenseRule.MaxNameLength);
            entity.Property(e => e.MerchantName)
                .HasMaxLength(Expense.MaxMerchantLength);
            entity.Property(e => e.ExpectedAmount)
                .IsRequired()
                .HasPrecision(18, 2);
            entity.Property(e => e.CurrencyCode)
                .IsRequired()
                .HasMaxLength(Expense.MaxCurrencyCodeLength)
                .HasDefaultValue(Expense.DefaultCurrencyCode);
            entity.Property(e => e.StartDate).IsRequired();
            entity.Property(e => e.Frequency).IsRequired();
            entity.Property(e => e.Interval)
                .IsRequired()
                .HasDefaultValue(1);
            entity.Property(e => e.Notes).HasMaxLength(Expense.MaxNotesLength);
            entity.Property(e => e.Status)
                .IsRequired()
                .HasDefaultValue(RecurringExpenseStatus.Active);
            entity.Property(e => e.GenerationMode)
                .IsRequired()
                .HasDefaultValue(RecurringGenerationMode.Automatic);
            entity.Property(e => e.CreatedAt).IsRequired();
            entity.Property(e => e.UpdatedAt).IsRequired();

            entity.HasIndex(e => new { e.Status, e.StartDate })
                .HasDatabaseName("IX_RecurringExpenseRules_Status_StartDate");
            entity.HasIndex(e => e.CategoryId)
                .HasDatabaseName("IX_RecurringExpenseRules_CategoryId");
            entity.HasIndex(e => e.MerchantId)
                .HasDatabaseName("IX_RecurringExpenseRules_MerchantId");

            entity.HasOne(e => e.Category)
                .WithMany()
                .HasForeignKey(e => e.CategoryId)
                .OnDelete(DeleteBehavior.Restrict);

            entity.HasOne(e => e.MerchantEntity)
                .WithMany()
                .HasForeignKey(e => e.MerchantId)
                .OnDelete(DeleteBehavior.SetNull);
        });

        // RecurringExpenseOccurrence (ECON-2)
        modelBuilder.Entity<RecurringExpenseOccurrence>(entity =>
        {
            entity.HasKey(e => e.Id);
            entity.Property(e => e.ScheduledDate).IsRequired();
            entity.Property(e => e.Status)
                .IsRequired()
                .HasDefaultValue(RecurringOccurrenceStatus.Pending);
            entity.Property(e => e.ExpectedAmount)
                .IsRequired()
                .HasPrecision(18, 2);
            entity.Property(e => e.ResolvedAmount).HasPrecision(18, 2);
            entity.Property(e => e.ResolvedMerchantName).HasMaxLength(Expense.MaxMerchantLength);
            entity.Property(e => e.ResolvedNotes).HasMaxLength(Expense.MaxNotesLength);
            entity.Property(e => e.CreatedAt).IsRequired();
            entity.Property(e => e.UpdatedAt).IsRequired();

            entity.HasIndex(e => new { e.RecurringRuleId, e.ScheduledDate })
                .IsUnique()
                .HasDatabaseName("IX_RecurringExpenseOccurrences_RuleId_ScheduledDate");
            entity.HasIndex(e => new { e.Status, e.ScheduledDate })
                .HasDatabaseName("IX_RecurringExpenseOccurrences_Status_ScheduledDate");
            entity.HasIndex(e => e.ExpenseId)
                .IsUnique()
                .HasDatabaseName("IX_RecurringExpenseOccurrences_ExpenseId");

            entity.HasOne(e => e.RecurringRule)
                .WithMany(r => r.Occurrences)
                .HasForeignKey(e => e.RecurringRuleId)
                .OnDelete(DeleteBehavior.Cascade);

            entity.HasOne(e => e.ResolvedCategory)
                .WithMany()
                .HasForeignKey(e => e.ResolvedCategoryId)
                .OnDelete(DeleteBehavior.Restrict);

            entity.HasOne(e => e.ResolvedMerchantEntity)
                .WithMany()
                .HasForeignKey(e => e.ResolvedMerchantId)
                .OnDelete(DeleteBehavior.SetNull);

            entity.HasOne(e => e.Expense)
                .WithMany()
                .HasForeignKey(e => e.ExpenseId)
                .OnDelete(DeleteBehavior.SetNull);
        });

        // HouseholdBudget (ECON-4)
        modelBuilder.Entity<HouseholdBudget>(entity =>
        {
            entity.HasKey(e => e.Id);
            entity.Property(e => e.Amount)
                .IsRequired()
                .HasPrecision(18, 2);
            entity.Property(e => e.CurrencyCode)
                .IsRequired()
                .HasMaxLength(Expense.MaxCurrencyCodeLength)
                .HasDefaultValue(Expense.DefaultCurrencyCode);
            entity.Property(e => e.EffectiveFromYear).IsRequired();
            entity.Property(e => e.EffectiveFromMonth).IsRequired();
            entity.Property(e => e.EffectiveFromKey).IsRequired();
            entity.Property(e => e.IsActive).HasDefaultValue(true);
            entity.Property(e => e.Notes).HasMaxLength(HouseholdBudget.MaxNotesLength);
            entity.Property(e => e.CreatedAt).IsRequired();
            entity.Property(e => e.UpdatedAt).IsRequired();

            entity.HasIndex(e => e.EffectiveFromKey)
                .IsUnique()
                .HasFilter("\"CategoryId\" IS NULL")
                .HasDatabaseName("IX_HouseholdBudgets_Overall_EffectiveFromKey");

            entity.HasIndex(e => new { e.CategoryId, e.EffectiveFromKey })
                .IsUnique()
                .HasFilter("\"CategoryId\" IS NOT NULL")
                .HasDatabaseName("IX_HouseholdBudgets_CategoryId_EffectiveFromKey");

            entity.HasOne(e => e.Category)
                .WithMany()
                .HasForeignKey(e => e.CategoryId)
                .OnDelete(DeleteBehavior.Restrict);
        });

        // CalendarSource (CAL-2.1)
        modelBuilder.Entity<CalendarSource>(entity =>
        {
            entity.ToTable(t =>
            {
                t.HasCheckConstraint(
                    "CK_CalendarSources_OwnershipScope",
                    "(OwnershipScope = 0 AND OwnerFamilyMemberId IS NULL) OR (OwnershipScope = 1 AND OwnerFamilyMemberId IS NOT NULL)");
                t.HasCheckConstraint(
                    "CK_CalendarSources_SharedFamilyProvider",
                    "Provider <> 4 OR OwnershipScope = 0");
            });

            entity.HasKey(e => e.Id);
            entity.Property(e => e.Provider).IsRequired();
            entity.Property(e => e.SubscriptionType).HasDefaultValue(CalendarSubscriptionType.Calendar);
            entity.Property(e => e.OwnershipScope).IsRequired();
            entity.Property(e => e.ExternalCalendarId).HasMaxLength(CalendarSource.MaxExternalCalendarIdLength);
            entity.Property(e => e.DisplayName).IsRequired().HasMaxLength(CalendarSource.MaxDisplayNameLength);
            entity.Property(e => e.ColorKey).HasMaxLength(CalendarSource.MaxColorKeyLength);
            entity.Property(e => e.IsEnabled).HasDefaultValue(true);
            entity.Property(e => e.DefaultVisibility).HasDefaultValue(CalendarVisibility.Family);
            entity.Property(e => e.RemindersEnabled).HasDefaultValue(true);
            entity.Property(e => e.AllowDuplicateReminders).HasDefaultValue(false);
            entity.Property(e => e.SyncStatus).HasDefaultValue(CalendarSyncStatus.NotApplicable);
            entity.Property(e => e.LastSyncError).HasMaxLength(CalendarSource.MaxLastSyncErrorLength);
            entity.Property(e => e.SyncMetadataJson).HasMaxLength(CalendarSource.MaxSyncMetadataJsonLength);
            entity.Property(e => e.ProviderAccountHint).HasMaxLength(CalendarSource.MaxProviderAccountHintLength);
            entity.Property(e => e.CreatedAt).IsRequired();
            entity.Property(e => e.UpdatedAt).IsRequired();

            entity.HasIndex(e => new { e.OwnershipScope, e.OwnerFamilyMemberId })
                .HasDatabaseName("IX_CalendarSources_OwnershipScope_OwnerFamilyMemberId");
            entity.HasIndex(e => e.Provider)
                .HasDatabaseName("IX_CalendarSources_Provider");
            entity.HasIndex(e => e.IsEnabled)
                .HasDatabaseName("IX_CalendarSources_IsEnabled");
            entity.HasIndex(e => new { e.SubscriptionType, e.IsEnabled })
                .HasDatabaseName("IX_CalendarSources_SubscriptionType_IsEnabled");
            entity.HasIndex(e => e.ExternalCalendarAccountId)
                .HasDatabaseName("IX_CalendarSources_ExternalCalendarAccountId");

            entity.HasIndex(e => new { e.ExternalCalendarAccountId, e.ExternalCalendarId })
                .IsUnique()
                .HasFilter("\"ExternalCalendarAccountId\" IS NOT NULL AND \"ExternalCalendarId\" IS NOT NULL")
                .HasDatabaseName("IX_CalendarSources_Account_ExternalCalendarId");

            entity.HasIndex(e => new { e.Provider, e.OwnerFamilyMemberId, e.ExternalCalendarId })
                .IsUnique()
                .HasFilter("\"ExternalCalendarAccountId\" IS NULL AND \"OwnerFamilyMemberId\" IS NOT NULL AND \"ExternalCalendarId\" IS NOT NULL")
                .HasDatabaseName("IX_CalendarSources_Personal_Provider_ExternalCalendarId");

            entity.HasIndex(e => new { e.Provider, e.ExternalCalendarId })
                .IsUnique()
                .HasFilter("\"ExternalCalendarAccountId\" IS NULL AND \"OwnerFamilyMemberId\" IS NULL AND \"ExternalCalendarId\" IS NOT NULL")
                .HasDatabaseName("IX_CalendarSources_Household_Provider_ExternalCalendarId");

            entity.HasOne(e => e.OwnerFamilyMember)
                .WithMany()
                .HasForeignKey(e => e.OwnerFamilyMemberId)
                .OnDelete(DeleteBehavior.Restrict);

            entity.HasOne(e => e.ExternalCalendarAccount)
                .WithMany(a => a.CalendarSources)
                .HasForeignKey(e => e.ExternalCalendarAccountId)
                .OnDelete(DeleteBehavior.Cascade);

            entity.HasMany(e => e.ExternalEvents)
                .WithOne(ev => ev.CalendarSource)
                .HasForeignKey(ev => ev.CalendarSourceId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        // ExternalCalendarAccount (CAL-2.4.0)
        modelBuilder.Entity<ExternalCalendarAccount>(entity =>
        {
            entity.ToTable(t =>
            {
                t.HasCheckConstraint(
                    "CK_ExternalCalendarAccounts_Ownership",
                    "(IsHouseholdAccount = 1 AND OwnerFamilyMemberId IS NULL) OR (IsHouseholdAccount = 0 AND OwnerFamilyMemberId IS NOT NULL)");
                t.HasCheckConstraint(
                    "CK_ExternalCalendarAccounts_ExternalProvider",
                    "Provider IN (1, 2, 3, 5)");
            });

            entity.HasKey(e => e.Id);
            entity.Property(e => e.Provider).IsRequired();
            entity.Property(e => e.DisplayName).IsRequired().HasMaxLength(ExternalCalendarAccount.MaxDisplayNameLength);
            entity.Property(e => e.ExternalAccountIdentifier).IsRequired().HasMaxLength(ExternalCalendarAccount.MaxExternalAccountIdentifierLength);
            entity.Property(e => e.AccountHint).HasMaxLength(ExternalCalendarAccount.MaxAccountHintLength);
            entity.Property(e => e.IsHouseholdAccount).HasDefaultValue(false);
            entity.Property(e => e.ConnectionStatus).HasDefaultValue(ExternalAccountConnectionStatus.PendingAuthorization);
            entity.Property(e => e.LastErrorMessage).HasMaxLength(ExternalCalendarAccount.MaxLastErrorMessageLength);
            entity.Property(e => e.CreatedAt).IsRequired();
            entity.Property(e => e.UpdatedAt).IsRequired();

            entity.HasIndex(e => e.OwnerFamilyMemberId)
                .HasDatabaseName("IX_ExternalCalendarAccounts_OwnerFamilyMemberId");
            entity.HasIndex(e => new { e.Provider, e.ConnectionStatus })
                .HasDatabaseName("IX_ExternalCalendarAccounts_Provider_ConnectionStatus");

            entity.HasIndex(e => new { e.Provider, e.OwnerFamilyMemberId, e.ExternalAccountIdentifier })
                .IsUnique()
                .HasFilter("\"IsHouseholdAccount\" = 0 AND \"OwnerFamilyMemberId\" IS NOT NULL")
                .HasDatabaseName("IX_ExternalCalendarAccounts_Personal_Unique");

            entity.HasIndex(e => new { e.Provider, e.ExternalAccountIdentifier })
                .IsUnique()
                .HasFilter("\"IsHouseholdAccount\" = 1 AND \"OwnerFamilyMemberId\" IS NULL")
                .HasDatabaseName("IX_ExternalCalendarAccounts_Household_Unique");

            entity.HasOne(e => e.OwnerFamilyMember)
                .WithMany()
                .HasForeignKey(e => e.OwnerFamilyMemberId)
                .OnDelete(DeleteBehavior.Restrict);

            entity.HasOne(e => e.Token)
                .WithOne(t => t.ExternalCalendarAccount)
                .HasForeignKey<ExternalCalendarAccountToken>(t => t.ExternalCalendarAccountId)
                .OnDelete(DeleteBehavior.Cascade);

            entity.HasMany(e => e.Calendars)
                .WithOne(c => c.ExternalCalendarAccount)
                .HasForeignKey(c => c.ExternalCalendarAccountId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        // ExternalCalendarAccountToken (CAL-2.4.0)
        modelBuilder.Entity<ExternalCalendarAccountToken>(entity =>
        {
            entity.HasKey(e => e.Id);
            entity.Property(e => e.EncryptedAccessToken).HasMaxLength(ExternalCalendarAccountToken.MaxEncryptedTokenLength);
            entity.Property(e => e.EncryptedRefreshToken).HasMaxLength(ExternalCalendarAccountToken.MaxEncryptedTokenLength);
            entity.Property(e => e.GrantedScopes).HasMaxLength(ExternalCalendarAccountToken.MaxGrantedScopesLength);
            entity.Property(e => e.EncryptionVersion).HasDefaultValue(ExternalCalendarAccountToken.CurrentEncryptionVersion);
            entity.Property(e => e.UpdatedAt).IsRequired();

            entity.HasIndex(e => e.ExternalCalendarAccountId)
                .IsUnique()
                .HasDatabaseName("IX_ExternalCalendarAccountTokens_AccountId");
        });

        // ExternalCalendar (CAL-2.4.0)
        modelBuilder.Entity<ExternalCalendar>(entity =>
        {
            entity.HasKey(e => e.Id);
            entity.Property(e => e.ProviderCalendarIdentifier).IsRequired().HasMaxLength(ExternalCalendar.MaxProviderCalendarIdentifierLength);
            entity.Property(e => e.DisplayName).IsRequired().HasMaxLength(ExternalCalendar.MaxDisplayNameLength);
            entity.Property(e => e.Description).HasMaxLength(ExternalCalendar.MaxDescriptionLength);
            entity.Property(e => e.ProviderColorHex).HasMaxLength(ExternalCalendar.MaxColorHexLength);
            entity.Property(e => e.IsReadOnly).HasDefaultValue(true);
            entity.Property(e => e.SyncCursor).HasMaxLength(ExternalCalendar.MaxSyncCursorLength);
            entity.Property(e => e.ConsecutiveFailureCount).HasDefaultValue(0);
            entity.Property(e => e.LastSyncError).HasMaxLength(ExternalCalendar.MaxLastSyncErrorLength);
            entity.Property(e => e.LastSyncOutcomeMessage).HasMaxLength(ExternalCalendar.MaxLastSyncOutcomeMessageLength);
            entity.Property(e => e.CreatedAt).IsRequired();
            entity.Property(e => e.UpdatedAt).IsRequired();

            entity.HasIndex(e => e.NextScheduledSyncAtUtc)
                .HasDatabaseName("IX_ExternalCalendars_NextScheduledSyncAtUtc");

            entity.HasIndex(e => new { e.ExternalCalendarAccountId, e.ProviderCalendarIdentifier })
                .IsUnique()
                .HasDatabaseName("IX_ExternalCalendars_AccountId_ProviderCalendarId");

            entity.HasIndex(e => e.CalendarSourceId)
                .IsUnique()
                .HasDatabaseName("IX_ExternalCalendars_CalendarSourceId");

            entity.HasOne(e => e.CalendarSource)
                .WithOne(s => s.ExternalCalendar)
                .HasForeignKey<ExternalCalendar>(e => e.CalendarSourceId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        // ExternalCalendarEvent (CAL-2.1)
        modelBuilder.Entity<ExternalCalendarEvent>(entity =>
        {
            entity.HasKey(e => e.Id);
            entity.Property(e => e.ExternalEventId).IsRequired().HasMaxLength(ExternalCalendarEvent.MaxExternalEventIdLength);
            entity.Property(e => e.ExternalSeriesMasterId).HasMaxLength(ExternalCalendarEvent.MaxExternalSeriesMasterIdLength);
            entity.Property(e => e.Title).IsRequired().HasMaxLength(ExternalCalendarEvent.MaxTitleLength);
            entity.Property(e => e.Description).HasMaxLength(ExternalCalendarEvent.MaxDescriptionLength);
            entity.Property(e => e.StartUtc).IsRequired();
            entity.Property(e => e.EndUtc).IsRequired();
            entity.Property(e => e.TimeZoneId)
                .IsRequired()
                .HasMaxLength(ExternalCalendarEvent.MaxTimeZoneIdLength)
                .HasDefaultValue(ExternalCalendarEvent.DefaultTimeZoneId);
            entity.Property(e => e.IsAllDay).HasDefaultValue(false);
            entity.Property(e => e.Location).HasMaxLength(ExternalCalendarEvent.MaxLocationLength);
            entity.Property(e => e.IsCancelled).HasDefaultValue(false);
            entity.Property(e => e.IsDeletedAtProvider).HasDefaultValue(false);
            entity.Property(e => e.RecurrenceRule).HasMaxLength(ExternalCalendarEvent.MaxRecurrenceRuleLength);
            entity.Property(e => e.ProviderRecurrenceReference).HasMaxLength(ExternalCalendarEvent.MaxProviderRecurrenceReferenceLength);
            entity.Property(e => e.ProviderETag).HasMaxLength(ExternalCalendarEvent.MaxProviderETagLength);
            entity.Property(e => e.IsProviderPrivate).HasDefaultValue(false);
            entity.Property(e => e.LastSyncedAtUtc).IsRequired();
            entity.Property(e => e.CreatedAt).IsRequired();
            entity.Property(e => e.UpdatedAt).IsRequired();

            entity.HasIndex(e => new { e.CalendarSourceId, e.ExternalEventId })
                .IsUnique()
                .HasDatabaseName("IX_ExternalCalendarEvents_CalendarSourceId_ExternalEventId");
            entity.HasIndex(e => new { e.StartUtc, e.EndUtc })
                .HasDatabaseName("IX_ExternalCalendarEvents_StartUtc_EndUtc");
            entity.HasIndex(e => new { e.CalendarSourceId, e.IsCancelled, e.IsDeletedAtProvider })
                .HasDatabaseName("IX_ExternalCalendarEvents_Source_ActiveState");
            entity.HasIndex(e => e.OwnerFamilyMemberId)
                .HasDatabaseName("IX_ExternalCalendarEvents_OwnerFamilyMemberId");

            entity.HasOne(e => e.OwnerFamilyMember)
                .WithMany()
                .HasForeignKey(e => e.OwnerFamilyMemberId)
                .OnDelete(DeleteBehavior.SetNull);
        });

        // ExternalCalendarEventParticipant (CAL-2.1 Join Table)
        modelBuilder.Entity<ExternalCalendarEventParticipant>(entity =>
        {
            entity.HasKey(p => new { p.ExternalCalendarEventId, p.FamilyMemberId });

            entity.HasIndex(p => p.FamilyMemberId)
                .HasDatabaseName("IX_ExternalCalendarEventParticipants_FamilyMemberId");

            entity.HasOne(p => p.ExternalCalendarEvent)
                .WithMany(e => e.Participants)
                .HasForeignKey(p => p.ExternalCalendarEventId)
                .OnDelete(DeleteBehavior.Cascade);

            entity.HasOne(p => p.FamilyMember)
                .WithMany()
                .HasForeignKey(p => p.FamilyMemberId)
                .OnDelete(DeleteBehavior.Cascade);
        });
    }
}

