using Bunit;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.FluentUI.AspNetCore.Components;
using Phew.Core.Interfaces;
using Phew.Core.Models;
using Phew.Core.Services;
using Phew.Infrastructure.Data;
using Phew.Infrastructure.Push;
using Phew.Infrastructure.Services;
using Phew.Tests.Infrastructure;
using Phew.Web.Components.Pages;
using Phew.Web.Services;

namespace Phew.Tests.Components;

public class CalendarMemberFilterComponentTests : TestContext
{
    private sealed class FixedLocalDateProvider : ILocalDateProvider
    {
        private DateOnly _today;
        public FixedLocalDateProvider(DateOnly today) => _today = today;
        public DateOnly GetLocalToday() => _today;
        public void SetClientLocalDate(DateOnly clientDate) => _today = clientDate;
    }

    private sealed class StubVapidKeyProvider : IVapidKeyProvider
    {
        public Task<VapidKeyPair> GetOrCreateKeysAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(new VapidKeyPair("BTestPublicKey", "TestPrivateKey", VapidOptions.DefaultSubject));
    }

    private sealed class StubWebPushClient : IWebPushClient
    {
        public Task<WebPushSendResult> SendAsync(
            PushSubscriptionEntity subscription,
            string payloadJson,
            int ttlSeconds = 900,
            CancellationToken cancellationToken = default) =>
            Task.FromResult(new WebPushSendResult(true, 201, null, false, false));
    }

    private sealed class TestBundle : IDisposable
    {
        public required TestDbContextFactory DbFactory { get; init; }
        public required CalendarService CalendarService { get; init; }
        public required FamilyMemberService FamilyMemberService { get; init; }

        public void Dispose() => DbFactory.Dispose();
    }

    private TestBundle SetupServices(DateOnly localToday)
    {
        var dbFactory = new TestDbContextFactory();
        using (var db = dbFactory.CreateDbContext())
        {
            DbInitializer.InitializeAsync(db, NullLogger.Instance).GetAwaiter().GetResult();
        }

        var notifier = new CalendarNotifier();
        var familyMemberNotifier = new FamilyMemberNotifier();
        var calendarService = new CalendarService(dbFactory, notifier, NullLogger<CalendarService>.Instance);
        var familyMemberService = new FamilyMemberService(dbFactory, familyMemberNotifier, calendarNotifier: notifier);
        var imageStorage = new MockImageStorageService();
        var recipeService = new RecipeService(dbFactory, imageStorage, NullLogger<RecipeService>.Instance);
        var categoryService = new CategoryService(dbFactory, NullLogger<CategoryService>.Instance);
        var pantryMatcher = new PantryIngredientMatcher();
        var generator = new WeeklyMenuGenerator(new SeededRandomProvider(42), pantryMatcher);
        var weeklyMenuService = new WeeklyMenuService(dbFactory, generator, pantryMatcher, NullLogger<WeeklyMenuService>.Instance);

        Services.AddFluentUIComponents();
        Services.AddScoped<AppNotificationService>();
        Services.AddSingleton<IDbContextFactory<AppDbContext>>(dbFactory);
        Services.AddSingleton<IImageStorageService>(imageStorage);
        Services.AddSingleton<ILocalDateProvider>(new FixedLocalDateProvider(localToday));
        Services.AddSingleton(notifier);
        Services.AddSingleton(familyMemberNotifier);
        Services.AddSingleton(calendarService);
        Services.AddSingleton(familyMemberService);
        Services.AddSingleton(recipeService);
        Services.AddSingleton(categoryService);
        Services.AddSingleton(weeklyMenuService);
        Services.AddSingleton<IVapidKeyProvider>(new StubVapidKeyProvider());
        Services.AddSingleton<IWebPushClient>(new StubWebPushClient());
        Services.AddSingleton<PushSubscriptionService>();
        JSInterop.Mode = JSRuntimeMode.Loose;

        return new TestBundle
        {
            DbFactory = dbFactory,
            CalendarService = calendarService,
            FamilyMemberService = familyMemberService
        };
    }

    [Fact]
    public async Task CalendarPage_FilterInteractions_ShouldSupportMemberOrSharedEmptyAllAndReset()
    {
        var monday = new DateOnly(2026, 11, 9);
        using var bundle = SetupServices(monday);

        var anna = await bundle.FamilyMemberService.CreateAsync("Anna");
        var erik = await bundle.FamilyMemberService.CreateAsync("Erik");

        await bundle.CalendarService.CreateEventAsync(new CalendarEventInput
        {
            Title = "Annas yoga",
            StartDate = monday,
            IsAllDay = true,
            ParticipantMemberIds = [anna.Id]
        });

        await bundle.CalendarService.CreateEventAsync(new CalendarEventInput
        {
            Title = "Eriks fotboll",
            StartDate = monday,
            IsAllDay = true,
            ParticipantMemberIds = [erik.Id]
        });

        await bundle.CalendarService.CreateEventAsync(new CalendarEventInput
        {
            Title = "Annas & Eriks bio",
            StartDate = monday,
            IsAllDay = true,
            ParticipantMemberIds = [anna.Id, erik.Id]
        });

        await bundle.CalendarService.CreateEventAsync(new CalendarEventInput
        {
            Title = "Gemensam middag",
            StartDate = monday,
            IsAllDay = true
        });

        var cut = RenderComponent<CalendarPage>();

        // Default: All active, shared checked, reset disabled, all 4 events visible
        cut.WaitForAssertion(() =>
        {
            cut.Find(".calendar-filter-all-chip").GetAttribute("aria-pressed").Should().Be("true");
            cut.Find($".calendar-filter-member-chip[data-member-id='{anna.Id}']").GetAttribute("aria-pressed").Should().Be("true");
            cut.Find($".calendar-filter-member-chip[data-member-id='{erik.Id}']").GetAttribute("aria-pressed").Should().Be("true");
            cut.Find(".calendar-filter-shared-checkbox").HasAttribute("checked").Should().BeTrue();
            cut.Find(".calendar-filter-reset-btn").HasAttribute("disabled").Should().BeTrue();
            cut.FindAll(".calendar-event-item").Should().HaveCount(4);
        });

        // Deselect Erik -> Anna's yoga, Annas & Eriks bio (once), and Gemensam middag remain (3 events)
        cut.Find($".calendar-filter-member-chip[data-member-id='{erik.Id}']").Click();
        cut.WaitForAssertion(() =>
        {
            cut.Find(".calendar-filter-all-chip").GetAttribute("aria-pressed").Should().Be("false");
            cut.Find(".calendar-filter-reset-btn").HasAttribute("disabled").Should().BeFalse();
            cut.Find(".calendar-filter-count").TextContent.Should().Contain("Visar 3 av 4");
            cut.FindAll(".calendar-event-item").Should().HaveCount(3);
            cut.Markup.Should().Contain("Annas yoga");
            cut.Markup.Should().Contain("Annas &amp; Eriks bio");
            cut.Markup.Should().Contain("Gemensam middag");
            cut.Markup.Should().NotContain("Eriks fotboll");
        });

        // Uncheck shared -> only Anna's events remain (2 events)
        cut.Find(".calendar-filter-shared-checkbox").Change(false);
        cut.WaitForAssertion(() =>
        {
            cut.Find(".calendar-filter-count").TextContent.Should().Contain("Visar 2 av 4");
            cut.FindAll(".calendar-event-item").Should().HaveCount(2);
            cut.Markup.Should().NotContain("Gemensam middag");
        });

        // Deselect Anna too -> 0 events, day card stays visible with filtered empty message
        cut.Find($".calendar-filter-member-chip[data-member-id='{anna.Id}']").Click();
        cut.WaitForAssertion(() =>
        {
            cut.FindAll(".calendar-event-item").Should().BeEmpty();
            cut.Find(".calendar-day-card[data-date='2026-11-09'] .calendar-day-empty-text")
                .TextContent.Should().Contain("Inga aktiviteter för valda filter");
        });

        // Re-enable shared with no members selected -> shared-only filtering
        cut.Find(".calendar-filter-shared-checkbox").Change(true);
        cut.WaitForAssertion(() =>
        {
            cut.FindAll(".calendar-event-item").Should().HaveCount(1);
            cut.Markup.Should().Contain("Gemensam middag");
        });

        // Click Alla -> restores all 4 events
        cut.Find(".calendar-filter-all-chip").Click();
        cut.WaitForAssertion(() =>
        {
            cut.Find(".calendar-filter-all-chip").GetAttribute("aria-pressed").Should().Be("true");
            cut.FindAll(".calendar-event-item").Should().HaveCount(4);
        });

        // Toggle Erik off then click Reset -> restores all 4 events
        cut.Find($".calendar-filter-member-chip[data-member-id='{erik.Id}']").Click();
        cut.Find(".calendar-filter-reset-btn").Click();
        cut.WaitForAssertion(() =>
        {
            cut.Find(".calendar-filter-all-chip").GetAttribute("aria-pressed").Should().Be("true");
            cut.FindAll(".calendar-event-item").Should().HaveCount(4);
        });
    }

    [Fact]
    public async Task CalendarPage_RecurringSeriesAndExceptions_ShouldFilterByEffectiveOccurrenceParticipants()
    {
        var monday = new DateOnly(2026, 11, 9);
        var wednesday = new DateOnly(2026, 11, 11);
        var friday = new DateOnly(2026, 11, 13);
        using var bundle = SetupServices(monday);

        var anna = await bundle.FamilyMemberService.CreateAsync("Anna");
        var erik = await bundle.FamilyMemberService.CreateAsync("Erik");

        var series = await bundle.CalendarService.CreateEventAsync(new CalendarEventInput
        {
            Title = "Kvällspromenad",
            StartDate = monday,
            IsAllDay = true,
            RecurrenceIntervalWeeks = 1,
            RecurrenceDaysOfWeekMask = IsoWeekdayMask.Monday | IsoWeekdayMask.Wednesday | IsoWeekdayMask.Friday,
            ParticipantMemberIds = [anna.Id]
        });

        // Wednesday exception: override participants to Erik only
        await bundle.CalendarService.UpdateSingleOccurrenceAsync(
            series.Id,
            wednesday,
            new CalendarOccurrenceOverrideInput
            {
                Title = "Kvällspromenad (Erik)",
                Date = wednesday,
                IsAllDay = true,
                ParticipantMemberIds = [erik.Id]
            });

        // Friday exception: explicitly empty participants -> shared event
        await bundle.CalendarService.UpdateSingleOccurrenceAsync(
            series.Id,
            friday,
            new CalendarOccurrenceOverrideInput
            {
                Title = "Kvällspromenad (Gemensam)",
                Date = friday,
                IsAllDay = true,
                ParticipantMemberIds = []
            });

        var cut = RenderComponent<CalendarPage>();
        cut.WaitForAssertion(() => cut.FindAll(".calendar-event-item").Should().HaveCount(3));

        // Filter to Anna only (hide shared) -> Monday stays, Wednesday & Friday hidden
        cut.Find($".calendar-filter-member-chip[data-member-id='{erik.Id}']").Click();
        cut.Find(".calendar-filter-shared-checkbox").Change(false);

        cut.WaitForAssertion(() =>
        {
            cut.FindAll(".calendar-day-card[data-date='2026-11-09'] .calendar-event-item").Should().HaveCount(1);
            cut.FindAll(".calendar-day-card[data-date='2026-11-11'] .calendar-event-item").Should().BeEmpty();
            cut.FindAll(".calendar-day-card[data-date='2026-11-13'] .calendar-event-item").Should().BeEmpty();
        });

        // Enable shared -> Friday's explicitly empty exception appears too
        cut.Find(".calendar-filter-shared-checkbox").Change(true);
        cut.WaitForAssertion(() =>
        {
            cut.FindAll(".calendar-day-card[data-date='2026-11-09'] .calendar-event-item").Should().HaveCount(1);
            cut.FindAll(".calendar-day-card[data-date='2026-11-11'] .calendar-event-item").Should().BeEmpty();
            cut.FindAll(".calendar-day-card[data-date='2026-11-13'] .calendar-event-item").Should().HaveCount(1);
        });
    }

    [Fact]
    public async Task CalendarPage_PersistenceAndWeekNavigationAndLiveUpdates_ShouldPreserveFilter()
    {
        var monday = new DateOnly(2026, 11, 9);
        var nextMonday = monday.AddDays(7);
        using var bundle = SetupServices(monday);

        var anna = await bundle.FamilyMemberService.CreateAsync("Anna");
        var erik = await bundle.FamilyMemberService.CreateAsync("Erik");

        await bundle.CalendarService.CreateEventAsync(new CalendarEventInput
        {
            Title = "Annas vecka 46",
            StartDate = monday,
            IsAllDay = true,
            ParticipantMemberIds = [anna.Id]
        });

        await bundle.CalendarService.CreateEventAsync(new CalendarEventInput
        {
            Title = "Eriks vecka 46",
            StartDate = monday,
            IsAllDay = true,
            ParticipantMemberIds = [erik.Id]
        });

        await bundle.CalendarService.CreateEventAsync(new CalendarEventInput
        {
            Title = "Annas vecka 47",
            StartDate = nextMonday,
            IsAllDay = true,
            ParticipantMemberIds = [anna.Id]
        });

        await bundle.CalendarService.CreateEventAsync(new CalendarEventInput
        {
            Title = "Eriks vecka 47",
            StartDate = nextMonday,
            IsAllDay = true,
            ParticipantMemberIds = [erik.Id]
        });

        // Stored preference: only Anna selected, shared hidden
        var storedJson = CalendarMemberFilter.SerializePreference(
            new CalendarMemberFilterState
            {
                IsAllMode = false,
                SelectedMemberIds = new HashSet<int> { anna.Id },
                ShowShared = false
            },
            [anna.Id, erik.Id]);

        JSInterop.Setup<string?>("phew.getCalendarMemberFilter").SetResult(storedJson);
        var saveHandler = JSInterop.Setup<bool>("phew.setCalendarMemberFilter", _ => true).SetResult(true);

        var cut = RenderComponent<CalendarPage>();

        // Restored from localStorage without writing back on init
        cut.WaitForAssertion(() =>
        {
            cut.Markup.Should().Contain("Annas vecka 46");
            cut.Markup.Should().NotContain("Eriks vecka 46");
        });
        saveHandler.Invocations.Should().BeEmpty();

        // Week navigation preserves active filter
        cut.Find(".calendar-next-week-btn").Click();
        cut.WaitForAssertion(() =>
        {
            cut.Markup.Should().Contain("Vecka 47, 2026");
            cut.Markup.Should().Contain("Annas vecka 47");
            cut.Markup.Should().NotContain("Eriks vecka 47");
        });

        // Live calendar update preserves active filter
        await bundle.CalendarService.CreateEventAsync(new CalendarEventInput
        {
            Title = "Eriks nya vecka 47",
            StartDate = nextMonday,
            IsAllDay = true,
            ParticipantMemberIds = [erik.Id]
        });
        await bundle.CalendarService.CreateEventAsync(new CalendarEventInput
        {
            Title = "Annas nya vecka 47",
            StartDate = nextMonday,
            IsAllDay = true,
            ParticipantMemberIds = [anna.Id]
        });

        cut.WaitForAssertion(() =>
        {
            cut.Markup.Should().Contain("Annas nya vecka 47");
            cut.Markup.Should().NotContain("Eriks nya vecka 47");
        });

        // Live family member rename preserves Anna's selection; adding Lisa doesn't auto-select her in custom mode
        await bundle.FamilyMemberService.RenameAsync(anna.Id, "Annika");
        var lisa = await bundle.FamilyMemberService.CreateAsync("Lisa");

        cut.WaitForAssertion(() =>
        {
            cut.Find($".calendar-filter-member-chip[data-member-id='{anna.Id}']").TextContent.Trim().Should().Be("Annika");
            cut.Find($".calendar-filter-member-chip[data-member-id='{anna.Id}']").GetAttribute("aria-pressed").Should().Be("true");
            cut.Find($".calendar-filter-member-chip[data-member-id='{lisa.Id}']").GetAttribute("aria-pressed").Should().Be("false");
        });

        // Permanently deleting Erik prunes cleanly while keeping Annika selected
        await bundle.FamilyMemberService.DeleteAsync(erik.Id);
        cut.WaitForAssertion(() =>
        {
            cut.FindAll($".calendar-filter-member-chip[data-member-id='{erik.Id}']").Should().BeEmpty();
            cut.Find($".calendar-filter-member-chip[data-member-id='{anna.Id}']").GetAttribute("aria-pressed").Should().Be("true");
        });

        // User click persists preference
        cut.Find(".calendar-filter-all-chip").Click();
        cut.WaitForAssertion(() => saveHandler.Invocations.Should().HaveCount(1));
    }

    [Fact]
    public async Task HomePage_ShouldRemainUnaffectedByCalendarMemberFilter()
    {
        var monday = new DateOnly(2026, 11, 9);
        using var bundle = SetupServices(monday);

        var anna = await bundle.FamilyMemberService.CreateAsync("Anna");
        var erik = await bundle.FamilyMemberService.CreateAsync("Erik");

        await bundle.CalendarService.CreateEventAsync(new CalendarEventInput
        {
            Title = "Annas event",
            StartDate = monday,
            IsAllDay = true,
            ParticipantMemberIds = [anna.Id]
        });

        await bundle.CalendarService.CreateEventAsync(new CalendarEventInput
        {
            Title = "Eriks event",
            StartDate = monday,
            IsAllDay = true,
            ParticipantMemberIds = [erik.Id]
        });

        var storedJson = CalendarMemberFilter.SerializePreference(
            new CalendarMemberFilterState
            {
                IsAllMode = false,
                SelectedMemberIds = new HashSet<int> { anna.Id },
                ShowShared = false
            },
            [anna.Id, erik.Id]);
        JSInterop.Setup<string?>("phew.getCalendarMemberFilter").SetResult(storedJson);

        var homeCut = RenderComponent<Home>();
        homeCut.WaitForAssertion(() =>
        {
            homeCut.Markup.Should().Contain("Annas event");
            homeCut.Markup.Should().Contain("Eriks event");
            homeCut.FindAll(".calendar-filter-card").Should().BeEmpty();
        });
    }
}
