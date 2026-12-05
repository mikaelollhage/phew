using Bunit;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.FluentUI.AspNetCore.Components;
using Microsoft.JSInterop;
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

public class CalendarPageAndHomeTests : TestContext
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

    private sealed class ThrowingJsRuntime : IJSRuntime
    {
        private readonly Exception _exception;
        public ThrowingJsRuntime(Exception exception) => _exception = exception;

        public ValueTask<TValue> InvokeAsync<TValue>(string identifier, object?[]? args) =>
            ValueTask.FromException<TValue>(_exception);

        public ValueTask<TValue> InvokeAsync<TValue>(string identifier, CancellationToken cancellationToken, object?[]? args) =>
            ValueTask.FromException<TValue>(_exception);
    }

    private sealed class TestBundle : IDisposable
    {
        public required TestDbContextFactory DbFactory { get; init; }
        public required CalendarNotifier Notifier { get; init; }
        public required FamilyMemberNotifier FamilyMemberNotifier { get; init; }
        public required CalendarService CalendarService { get; init; }
        public required FamilyMemberService FamilyMemberService { get; init; }
        public required WeeklyMenuService WeeklyMenuService { get; init; }
        public required RecipeService RecipeService { get; init; }
        public required FixedLocalDateProvider DateProvider { get; init; }

        public void Dispose() => DbFactory.Dispose();
    }

    private TestBundle SetupServices(DateOnly localToday, CalendarNotifier? sharedNotifier = null, TestDbContextFactory? sharedDb = null)
    {
        var dbFactory = sharedDb ?? new TestDbContextFactory();
        if (sharedDb == null)
        {
            using var db = dbFactory.CreateDbContext();
            DbInitializer.InitializeAsync(db, NullLogger.Instance).GetAwaiter().GetResult();
        }

        var notifier = sharedNotifier ?? new CalendarNotifier();
        var familyMemberNotifier = new FamilyMemberNotifier();
        var calendarService = new CalendarService(dbFactory, notifier, NullLogger<CalendarService>.Instance);
        var familyMemberService = new FamilyMemberService(dbFactory, familyMemberNotifier, calendarNotifier: notifier);
        var imageStorage = new MockImageStorageService();
        var recipeService = new RecipeService(dbFactory, imageStorage, NullLogger<RecipeService>.Instance);
        var categoryService = new CategoryService(dbFactory, NullLogger<CategoryService>.Instance);
        var pantryMatcher = new PantryIngredientMatcher();
        var generator = new WeeklyMenuGenerator(new SeededRandomProvider(42), pantryMatcher);
        var weeklyMenuService = new WeeklyMenuService(dbFactory, generator, pantryMatcher, NullLogger<WeeklyMenuService>.Instance);
        var dateProvider = new FixedLocalDateProvider(localToday);

        Services.AddFluentUIComponents();
        Services.AddScoped<AppNotificationService>();
        Services.AddSingleton<IDbContextFactory<AppDbContext>>(dbFactory);
        Services.AddSingleton<IImageStorageService>(imageStorage);
        Services.AddSingleton<ILocalDateProvider>(dateProvider);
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
            Notifier = notifier,
            FamilyMemberNotifier = familyMemberNotifier,
            CalendarService = calendarService,
            FamilyMemberService = familyMemberService,
            WeeklyMenuService = weeklyMenuService,
            RecipeService = recipeService,
            DateProvider = dateProvider
        };
    }

    [Fact]
    public void CalendarPage_WeekNavigationAndDateQuery_ShouldDisplayRequestedWeekAndNavigate()
    {
        var today = new DateOnly(2026, 11, 11); // Wednesday, Week 46
        using var bundle = SetupServices(today);

        var nav = Services.GetRequiredService<Microsoft.AspNetCore.Components.NavigationManager>();
        nav.NavigateTo("http://localhost/kalender?datum=2026-11-25"); // Week 48

        var cut = RenderComponent<CalendarPage>();

        cut.WaitForAssertion(() =>
        {
            cut.Markup.Should().Contain("Vecka 48, 2026");
            cut.FindAll(".calendar-day-card").Should().HaveCount(7);
            cut.Find(".calendar-today-week-btn").Should().NotBeNull();
        });

        // Navigate to previous week (Week 47)
        cut.Find(".calendar-prev-week-btn").Click();
        cut.WaitForAssertion(() => cut.Markup.Should().Contain("Vecka 47, 2026"));

        // Navigate to next week (Week 48)
        cut.Find(".calendar-next-week-btn").Click();
        cut.WaitForAssertion(() => cut.Markup.Should().Contain("Vecka 48, 2026"));

        // Return to current week (Week 46) and verify today highlight
        cut.Find(".calendar-today-week-btn").Click();
        cut.WaitForAssertion(() =>
        {
            cut.Markup.Should().Contain("Vecka 46, 2026");
            cut.Find(".calendar-day-card[data-date='2026-11-11']").ClassList.Should().Contain("is-today");
            cut.FindAll(".calendar-today-week-btn").Should().BeEmpty();
        });
    }

    [Fact]
    public async Task CalendarPage_ShouldSortAllDayBeforeTimedAndRenderMetadataAndEmptyDays()
    {
        var today = new DateOnly(2026, 11, 9); // Monday, Week 46
        using var bundle = SetupServices(today);

        var erik = await bundle.FamilyMemberService.CreateAsync("Erik");
        var anna = await bundle.FamilyMemberService.CreateAsync("Anna");

        await bundle.CalendarService.CreateEventAsync(new CalendarEventInput
        {
            Title = "Kvällsträning",
            StartDate = today,
            IsAllDay = false,
            StartTime = new TimeOnly(18, 0),
            EndTime = new TimeOnly(19, 30),
            Location = "Hallen",
            ParticipantMemberIds = [erik.Id, anna.Id],
            ReminderMinutesBefore = CalendarReminderOptions.Minutes30
        });

        await bundle.CalendarService.CreateEventAsync(new CalendarEventInput
        {
            Title = "Födelsedag",
            StartDate = today,
            IsAllDay = true,
            ReminderMinutesBefore = CalendarReminderOptions.AllDayPreviousEvening1800,
            RecurrenceIntervalWeeks = 1,
            RecurrenceDaysOfWeekMask = IsoWeekdayMask.Monday
        });

        await bundle.CalendarService.CreateEventAsync(new CalendarEventInput
        {
            Title = "Morgonmöte",
            StartDate = today,
            IsAllDay = false,
            StartTime = new TimeOnly(8, 30)
        });

        var cut = RenderComponent<CalendarPage>();

        cut.WaitForAssertion(() =>
        {
            var mondayCard = cut.Find(".calendar-day-card[data-date='2026-11-09']");
            var titles = mondayCard.QuerySelectorAll(".calendar-event-title").Select(e => e.TextContent.Trim()).ToList();
            titles.Should().Equal("Födelsedag", "Morgonmöte", "Kvällsträning");

            mondayCard.TextContent.Should().Contain("Heldag");
            mondayCard.TextContent.Should().Contain("08:30");
            mondayCard.TextContent.Should().Contain("18:00–19:30");
            // Collapsed state hides location and shows discreet participant count for 2+ people
            mondayCard.TextContent.Should().NotContain("Hallen");
            mondayCard.QuerySelectorAll(".calendar-event-participant-text")[2].TextContent.Trim().Should().Be("2 deltagare");
            mondayCard.QuerySelectorAll(".calendar-row-indicator").Should().NotBeEmpty();
            mondayCard.QuerySelector(".calendar-recurring-indicator svg").Should().NotBeNull();
            mondayCard.QuerySelector(".calendar-reminder-indicator svg").Should().NotBeNull();
            mondayCard.TextContent.Should().NotContain("🔁");
            mondayCard.TextContent.Should().NotContain("🔔");

            var tuesdayCard = cut.Find(".calendar-day-card[data-date='2026-11-10']");
            tuesdayCard.TextContent.Should().Contain("Inga aktiviteter");
        });

        // Expanding Kvällsträning reveals location and full member names
        cut.FindAll(".calendar-day-card[data-date='2026-11-09'] .calendar-event-summary-btn").ElementAt(2).Click();
        cut.WaitForAssertion(() =>
        {
            var mondayCard = cut.Find(".calendar-day-card[data-date='2026-11-09']");
            mondayCard.TextContent.Should().Contain("Hallen");
            mondayCard.TextContent.Should().Contain("Erik");
            mondayCard.TextContent.Should().Contain("Anna");
        });
    }

    [Fact]
    public async Task CalendarPage_CreateEditDeleteOneTimeEvent_AndFormValidation()
    {
        var today = new DateOnly(2026, 11, 10); // Tuesday, Week 46
        using var bundle = SetupServices(today);
        var lisa = await bundle.FamilyMemberService.CreateAsync("Lisa");

        var cut = RenderComponent<CalendarPage>();
        cut.WaitForAssertion(() => cut.FindAll(".calendar-day-card").Should().HaveCount(7));

        // Open quick-add on Tuesday
        cut.Find(".calendar-day-card[data-date='2026-11-10'] .calendar-day-add-btn").Click();
        cut.Find(".calendar-form-dialog").Should().NotBeNull();

        // Submit empty title -> contextual Swedish validation message on title field
        cut.Find("form.calendar-form-body").Submit();
        cut.WaitForAssertion(() =>
        {
            cut.Find("#calendar-event-title-error").TextContent.Should().Contain("Rubrik måste anges.");
            cut.Find("#calendar-event-title").GetAttribute("aria-invalid").Should().Be("true");
            cut.Find("#calendar-event-title").GetAttribute("aria-describedby").Should().Be("calendar-event-title-error");
        });

        // Fill valid event with registered family member and all-day reminder
        cut.Find("#calendar-event-title").Change("Utflykt");
        cut.Find("#calendar-event-allday").Change(true);
        cut.Find("#calendar-event-location").Change("Skogen");
        cut.Find($".calendar-member-toggle-chip[data-member-id='{lisa.Id}']").Click();
        cut.Find("#calendar-event-reminder").Change(CalendarReminderOptions.AllDaySameDay0900.ToString());
        cut.Find("form.calendar-form-body").Submit();

        cut.WaitForAssertion(() =>
        {
            cut.FindAll(".calendar-form-dialog").Should().BeEmpty();
            var tuesday = cut.Find(".calendar-day-card[data-date='2026-11-10']");
            tuesday.TextContent.Should().Contain("Utflykt");
            tuesday.TextContent.Should().Contain("Lisa");
            tuesday.TextContent.Should().NotContain("Skogen");
            var feedback = cut.Find(".weekly-feedback-banner.rb-feedback-success");
            feedback.ClassList.Should().Contain("rb-feedback-floating");
            feedback.TextContent.Should().Contain("Händelsen sparades.");
        });

        // Expand event to view location and Edit/Delete actions
        cut.Find(".calendar-day-card[data-date='2026-11-10'] .calendar-event-summary-btn").Click();
        cut.WaitForAssertion(() =>
            cut.Find(".calendar-day-card[data-date='2026-11-10']").TextContent.Should().Contain("Skogen"));

        // Edit one-time event from expanded details
        cut.Find(".calendar-day-card[data-date='2026-11-10'] .calendar-event-edit-btn").Click();
        cut.WaitForAssertion(() => cut.Find("#calendar-event-title").GetAttribute("value").Should().Be("Utflykt"));
        cut.Find("#calendar-event-title").Change("Skogsutflykt");
        cut.Find("form.calendar-form-body").Submit();

        cut.WaitForAssertion(() =>
        {
            cut.Find(".calendar-day-card[data-date='2026-11-10']").TextContent.Should().Contain("Skogsutflykt");
            cut.Find(".weekly-feedback-banner.rb-feedback-success.rb-feedback-floating")
                .TextContent.Should().Contain("Händelsen sparades.");
        });

        // Delete one-time event from expanded details (remains expanded across same-week edit)
        cut.Find(".calendar-day-card[data-date='2026-11-10'] .calendar-event-delete-btn").Click();
        cut.WaitForAssertion(() => cut.Find(".modal-dialog-custom").TextContent.Should().Contain("Radera händelse?"));
        cut.Find(".modal-dialog-custom .btn-danger-custom").Click();

        cut.WaitForAssertion(() =>
        {
            cut.Find(".calendar-day-card[data-date='2026-11-10']").TextContent.Should().Contain("Inga aktiviteter");
            cut.Find(".weekly-feedback-banner.rb-feedback-success.rb-feedback-floating")
                .TextContent.Should().Contain("togs bort");
        });
    }

    [Fact]
    public async Task CalendarPage_RecurringEvent_SingleOccurrenceMoveAndSeriesEditAndDelete()
    {
        var monday = new DateOnly(2026, 11, 9);
        using var bundle = SetupServices(monday);

        var maya = await bundle.FamilyMemberService.CreateAsync("Maya");

        await bundle.CalendarService.CreateEventAsync(new CalendarEventInput
        {
            Title = "Pianolektion",
            StartDate = monday,
            IsAllDay = false,
            StartTime = new TimeOnly(16, 0),
            EndTime = new TimeOnly(16, 45),
            ParticipantMemberIds = [maya.Id],
            RecurrenceIntervalWeeks = 1,
            RecurrenceDaysOfWeekMask = IsoWeekdayMask.Monday | IsoWeekdayMask.Wednesday
        });

        var cut = RenderComponent<CalendarPage>();
        cut.WaitForAssertion(() =>
        {
            cut.Find(".calendar-day-card[data-date='2026-11-09']").TextContent.Should().Contain("Pianolektion");
            cut.Find(".calendar-day-card[data-date='2026-11-11']").TextContent.Should().Contain("Pianolektion");
        });

        // Edit Monday occurrence -> choose "Endast detta tillfälle" and move to Tuesday 2026-11-10
        cut.Find(".calendar-day-card[data-date='2026-11-09'] .calendar-event-summary-btn").Click();
        cut.Find(".calendar-day-card[data-date='2026-11-09'] .calendar-event-edit-btn").Click();
        cut.WaitForAssertion(() => cut.Find(".calendar-scope-dialog").Should().NotBeNull());
        cut.Find(".calendar-scope-single-btn").Click();

        cut.WaitForAssertion(() => cut.Find(".calendar-form-dialog").Should().NotBeNull());
        cut.Find("#calendar-event-title").Change("Pianolektion (flyttad)");
        cut.Find("#calendar-event-date").Change("2026-11-10");
        cut.Find("form.calendar-form-body").Submit();

        cut.WaitForAssertion(() =>
        {
            cut.Find(".calendar-day-card[data-date='2026-11-09']").TextContent.Should().Contain("Inga aktiviteter");
            cut.Find(".calendar-day-card[data-date='2026-11-10']").TextContent.Should().Contain("Pianolektion (flyttad)");
            cut.Find(".calendar-day-card[data-date='2026-11-11']").TextContent.Should().Contain("Pianolektion");
        });

        // Delete Wednesday occurrence -> choose "Endast detta tillfälle"
        cut.Find(".calendar-day-card[data-date='2026-11-11'] .calendar-event-summary-btn").Click();
        cut.Find(".calendar-day-card[data-date='2026-11-11'] .calendar-event-delete-btn").Click();
        cut.WaitForAssertion(() => cut.Find(".calendar-scope-dialog").Should().NotBeNull());
        cut.Find(".calendar-scope-single-btn").Click();

        cut.WaitForAssertion(() =>
        {
            cut.Find(".calendar-day-card[data-date='2026-11-11']").TextContent.Should().Contain("Inga aktiviteter");
            cut.Find(".calendar-day-card[data-date='2026-11-10']").TextContent.Should().Contain("Pianolektion (flyttad)");
        });

        // Delete remaining occurrence -> choose "Hela serien"
        var tuesdaySummaryBtn = cut.Find(".calendar-day-card[data-date='2026-11-10'] .calendar-event-summary-btn");
        if (tuesdaySummaryBtn.GetAttribute("aria-expanded") != "true")
        {
            tuesdaySummaryBtn.Click();
        }
        cut.Find(".calendar-day-card[data-date='2026-11-10'] .calendar-event-delete-btn").Click();
        cut.WaitForAssertion(() => cut.Find(".calendar-scope-dialog").Should().NotBeNull());
        cut.Find(".calendar-scope-series-btn").Click();

        cut.WaitForAssertion(() =>
            cut.Find(".calendar-day-card[data-date='2026-11-10']").TextContent.Should().Contain("Inga aktiviteter"));
    }

    [Fact]
    public async Task CalendarPage_ShouldNotRenderDinnerPreviews_EvenWhenWeeklyMenuIsConfirmed()
    {
        var monday = new DateOnly(2026, 11, 9);
        using var bundle = SetupServices(monday);

        var recipe = await bundle.RecipeService.CreateRecipeAsync(new Recipe
        {
            Title = "Korv stroganoff",
            Servings = 4,
            ServingsUnit = "portioner"
        });

        var menu = await bundle.WeeklyMenuService.GetOrCreateWeekMenuAsync(monday);
        menu.Days[0].RecipeId = recipe.Id;
        await bundle.WeeklyMenuService.ConfirmMenuAsync(menu);

        var cut = RenderComponent<CalendarPage>();

        cut.WaitForAssertion(() =>
        {
            var mondayCard = cut.Find(".calendar-day-card[data-date='2026-11-09']");
            mondayCard.QuerySelectorAll(".calendar-dinner-row").Should().BeEmpty();
            mondayCard.TextContent.Should().NotContain("Middag:");
            mondayCard.TextContent.Should().NotContain("Korv stroganoff");
            mondayCard.TextContent.Should().NotContain("Veckomeny");
            mondayCard.QuerySelector($"a[href='/recept/{recipe.Id}']").Should().BeNull();
            mondayCard.QuerySelector("a[href='/veckomeny?datum=2026-11-09']").Should().BeNull();
            mondayCard.TextContent.Should().Contain("Inga aktiviteter");

            var tuesdayCard = cut.Find(".calendar-day-card[data-date='2026-11-10']");
            tuesdayCard.QuerySelectorAll(".calendar-dinner-row").Should().BeEmpty();
            tuesdayCard.TextContent.Should().Contain("Inga aktiviteter");
        });
    }

    [Fact]
    public async Task Home_WithAndWithoutCalendarEvents_RendersTodaysDinnerAndCalendarSummary()
    {
        var monday = new DateOnly(2026, 11, 9);
        using var bundle = SetupServices(monday);

        var recipe = await bundle.RecipeService.CreateRecipeAsync(new Recipe
        {
            Title = "Köttfärssås",
            Servings = 4,
            ServingsUnit = "portioner"
        });

        var menu = await bundle.WeeklyMenuService.GetOrCreateWeekMenuAsync(monday);
        menu.Days[0].RecipeId = recipe.Id;
        await bundle.WeeklyMenuService.ConfirmMenuAsync(menu);

        var cut = RenderComponent<Home>();
        cut.WaitForAssertion(() =>
        {
            cut.Markup.Should().Contain("Köttfärssås");
            cut.Find(".home-calendar-section").TextContent.Should().Contain("En lugn dag idag");
            cut.Find(".home-calendar-section").TextContent.Should().Contain("Inga planerade aktiviteter.");
            cut.Find("a.home-calendar-open-link").GetAttribute("href").Should().Be("/kalender");
        });

        // Add events for today and later this week -> Home should update via CalendarNotifier
        await bundle.CalendarService.CreateEventAsync(new CalendarEventInput
        {
            Title = "Föräldramöte",
            StartDate = monday,
            IsAllDay = false,
            StartTime = new TimeOnly(18, 30)
        });

        await bundle.CalendarService.CreateEventAsync(new CalendarEventInput
        {
            Title = "Fredagsmys",
            StartDate = monday.AddDays(4),
            IsAllDay = true
        });

        cut.WaitForAssertion(() =>
        {
            var calSection = cut.Find(".home-calendar-section");
            calSection.TextContent.Should().Contain("Föräldramöte");
            calSection.TextContent.Should().Contain("Resten av veckan");
        });

        cut.Find("#home-calendar-rest-of-week-toggle").Click();
        cut.Find("#home-calendar-rest-of-week").TextContent.Should().Contain("Fredagsmys");
    }

    [Fact]
    public async Task CalendarPage_RealtimeNotifierAndDisposal_UpdatesFromOtherSessionAndUnsubscribesCleanly()
    {
        var monday = new DateOnly(2026, 11, 9);
        using var sharedDb = new TestDbContextFactory();
        await using (var db = sharedDb.CreateDbContext())
        {
            await DbInitializer.InitializeAsync(db, NullLogger.Instance);
        }

        var sharedNotifier = new CalendarNotifier();
        using var bundle = SetupServices(monday, sharedNotifier, sharedDb);

        var cut = RenderComponent<CalendarPage>();
        cut.WaitForAssertion(() => cut.FindAll(".calendar-day-card").Should().HaveCount(7));

        // Simulate another Blazor session creating an event
        var secondService = new CalendarService(sharedDb, sharedNotifier, NullLogger<CalendarService>.Instance);
        await secondService.CreateEventAsync(new CalendarEventInput
        {
            Title = "Synkad händelse",
            StartDate = monday,
            IsAllDay = true
        });

        cut.WaitForAssertion(() =>
            cut.Find(".calendar-day-card[data-date='2026-11-09']").TextContent.Should().Contain("Synkad händelse"));

        // Dispose component and verify subsequent notifications do not throw
        await cut.Instance.DisposeAsync();
        await secondService.CreateEventAsync(new CalendarEventInput
        {
            Title = "Efter dispose",
            StartDate = monday,
            IsAllDay = true
        });
    }

    [Fact]
    public void CalendarPage_WhenJsInteropThrowsDisconnected_ShouldNotCrash()
    {
        var monday = new DateOnly(2026, 11, 9);
        using var bundle = SetupServices(monday);
        Services.AddSingleton<IJSRuntime>(new ThrowingJsRuntime(new JSDisconnectedException("Disconnected")));

        var cut = RenderComponent<CalendarPage>();
        cut.WaitForAssertion(() => cut.Find(".calendar-page-title").TextContent.Trim().Should().Be("Kalender"));
    }

    [Fact]
    public async Task CalendarPage_ExpandableEventCards_ShouldSupportMultipleExpandedPersonBadgesAndWeekReset()
    {
        var monday = new DateOnly(2026, 11, 9);
        using var bundle = SetupServices(monday);

        await bundle.CalendarService.CreateEventAsync(new CalendarEventInput
        {
            Title = "Innebandy",
            StartDate = monday,
            IsAllDay = false,
            StartTime = new TimeOnly(16, 45),
            EndTime = new TimeOnly(18, 0),
            Notes = "Glöm inte klubba"
        });

        var leo = await bundle.FamilyMemberService.CreateAsync("Leo");
        var maya = await bundle.FamilyMemberService.CreateAsync("Maya");
        var erik = await bundle.FamilyMemberService.CreateAsync("Erik");

        await bundle.CalendarService.CreateEventAsync(new CalendarEventInput
        {
            Title = "Simträning",
            StartDate = monday,
            IsAllDay = false,
            StartTime = new TimeOnly(18, 30),
            EndTime = new TimeOnly(19, 30),
            Location = "Badhuset",
            ParticipantMemberIds = [leo.Id]
        });

        await bundle.CalendarService.CreateEventAsync(new CalendarEventInput
        {
            Title = "Familjemiddag",
            StartDate = monday,
            IsAllDay = false,
            StartTime = new TimeOnly(19, 45),
            ParticipantMemberIds = [leo.Id, maya.Id, erik.Id],
            RecurrenceIntervalWeeks = 1,
            RecurrenceDaysOfWeekMask = IsoWeekdayMask.Monday | IsoWeekdayMask.Wednesday
        });

        var cut = RenderComponent<CalendarPage>();
        cut.WaitForAssertion(() => cut.FindAll(".calendar-event-item").Should().HaveCount(4));

        var mondayItems = cut.FindAll(".calendar-day-card[data-date='2026-11-09'] .calendar-event-item").ToList();
        mondayItems.Should().HaveCount(3);

        // 0 people -> Gemensam; 1 person -> name; 3 people -> "3 deltagare"
        mondayItems[0].QuerySelector(".calendar-event-participant-text")!.TextContent.Trim().Should().Be("Gemensam");
        mondayItems[1].QuerySelector(".calendar-event-participant-text")!.TextContent.Trim().Should().Be("Leo");
        var multiText = mondayItems[2].QuerySelector(".calendar-event-participant-text")!;
        multiText.TextContent.Trim().Should().Be("3 deltagare");
        multiText.GetAttribute("title").Should().Be("Leo, Maya, Erik");

        // All collapsed initially; no legacy expand button, floating menus, or permanently visible edit/delete buttons
        cut.FindAll(".calendar-event-expand-btn").Should().BeEmpty();
        cut.FindAll(".calendar-event-details").Should().BeEmpty();
        cut.FindAll(".calendar-event-edit-btn").Should().BeEmpty();
        cut.FindAll(".calendar-event-delete-btn").Should().BeEmpty();
        cut.FindAll(".calendar-event-menu-popover").Should().BeEmpty();

        // Summary row is a native button with aria-expanded="false" and no nested interactive elements
        var firstSummaryBtn = mondayItems[0].QuerySelector("button.calendar-event-summary-btn[type='button']")!;
        firstSummaryBtn.Should().NotBeNull();
        firstSummaryBtn.GetAttribute("aria-expanded").Should().Be("false");
        firstSummaryBtn.QuerySelectorAll("button, a, input, select, textarea").Should().BeEmpty();
        firstSummaryBtn.QuerySelector(".calendar-event-chevron")!.ClassList.Should().NotContain("is-expanded");

        // Expand first and third event simultaneously by clicking summary row
        cut.FindAll(".calendar-day-card[data-date='2026-11-09'] .calendar-event-summary-btn").ElementAt(0).Click();
        cut.FindAll(".calendar-day-card[data-date='2026-11-09'] .calendar-event-summary-btn").ElementAt(2).Click();

        cut.WaitForAssertion(() =>
        {
            var expanded = cut.FindAll(".calendar-event-item.is-expanded").ToList();
            expanded.Should().HaveCount(2);
            expanded[0].QuerySelector(".calendar-event-summary-btn")!.GetAttribute("aria-expanded").Should().Be("true");
            expanded[0].QuerySelector(".calendar-event-chevron")!.ClassList.Should().Contain("is-expanded");
            expanded[0].TextContent.Should().Contain("Glöm inte klubba");
            expanded[0].QuerySelectorAll(".calendar-event-members").Should().BeEmpty();
            expanded[0].QuerySelector(".calendar-event-edit-btn").Should().NotBeNull();
            expanded[0].QuerySelector(".calendar-event-delete-btn").Should().NotBeNull();

            var multiMembersSection = expanded[1].QuerySelector(".calendar-event-members")!;
            multiMembersSection.Should().NotBeNull();
            multiMembersSection.TextContent.Should().Contain("Leo");
            multiMembersSection.TextContent.Should().Contain("Maya");
            multiMembersSection.TextContent.Should().Contain("Erik");

            // Wednesday occurrence of the same recurring event remains collapsed
            var wednesdayItem = cut.Find(".calendar-day-card[data-date='2026-11-11'] .calendar-event-item");
            wednesdayItem.ClassList.Should().NotContain("is-expanded");
            wednesdayItem.QuerySelector(".calendar-event-summary-btn")!.GetAttribute("aria-expanded").Should().Be("false");
        });

        // Collapse first event via summary row; third stays expanded
        cut.FindAll(".calendar-day-card[data-date='2026-11-09'] .calendar-event-summary-btn").ElementAt(0).Click();
        cut.WaitForAssertion(() =>
        {
            cut.FindAll(".calendar-event-item.is-expanded").Should().HaveCount(1);
            cut.FindAll(".calendar-day-card[data-date='2026-11-09'] .calendar-event-summary-btn").ElementAt(0)
                .GetAttribute("aria-expanded").Should().Be("false");
        });

        // Navigating to another week and back clears expanded state
        cut.Find(".calendar-next-week-btn").Click();
        cut.WaitForAssertion(() => cut.Markup.Should().Contain("Vecka 47, 2026"));
        cut.FindAll(".calendar-event-item.is-expanded").Should().BeEmpty();

        cut.Find(".calendar-prev-week-btn").Click();
        cut.WaitForAssertion(() => cut.Markup.Should().Contain("Vecka 46, 2026"));
        cut.FindAll(".calendar-event-item.is-expanded").Should().BeEmpty();
    }

    [Fact]
    public async Task CalendarPage_SingleParticipantEvent_ShouldShowNameInSummaryOnlyAndNotDuplicateInExpandedDetails()
    {
        var monday = new DateOnly(2026, 11, 9);
        using var bundle = SetupServices(monday);

        var leo = await bundle.FamilyMemberService.CreateAsync("Leo");
        var maya = await bundle.FamilyMemberService.CreateAsync("Maya");

        await bundle.CalendarService.CreateEventAsync(new CalendarEventInput
        {
            Title = "Simträning",
            StartDate = monday,
            IsAllDay = false,
            StartTime = new TimeOnly(17, 0),
            Location = "Badhuset",
            ParticipantMemberIds = [leo.Id]
        });

        await bundle.CalendarService.CreateEventAsync(new CalendarEventInput
        {
            Title = "Läxläsning",
            StartDate = monday,
            IsAllDay = false,
            StartTime = new TimeOnly(18, 30),
            ParticipantMemberIds = [maya.Id]
        });

        var cut = RenderComponent<CalendarPage>();
        cut.WaitForAssertion(() =>
            cut.FindAll(".calendar-day-card[data-date='2026-11-09'] .calendar-event-item").Should().HaveCount(2));

        // Expand both single-participant events
        cut.FindAll(".calendar-day-card[data-date='2026-11-09'] .calendar-event-summary-btn").ElementAt(0).Click();
        cut.FindAll(".calendar-day-card[data-date='2026-11-09'] .calendar-event-summary-btn").ElementAt(1).Click();

        cut.WaitForAssertion(() =>
        {
            var items = cut.FindAll(".calendar-day-card[data-date='2026-11-09'] .calendar-event-item.is-expanded").ToList();
            items.Should().HaveCount(2);

            // Event with location + 1 participant: name in summary, location in details, no participant section in details
            items[0].QuerySelector(".calendar-event-summary-btn .calendar-event-participant-text")!.TextContent.Trim().Should().Be("Leo");
            var firstDetails = items[0].QuerySelector(".calendar-event-details")!;
            firstDetails.QuerySelector(".calendar-event-location")!.TextContent.Should().Contain("Badhuset");
            firstDetails.QuerySelectorAll(".calendar-event-members").Should().BeEmpty();
            firstDetails.TextContent.Should().NotContain("Leo");
            firstDetails.QuerySelector(".calendar-event-edit-btn").Should().NotBeNull();
            firstDetails.QuerySelector(".calendar-event-delete-btn").Should().NotBeNull();

            // Event with no location/notes + 1 participant: name in summary, no empty meta container in details
            items[1].QuerySelector(".calendar-event-summary-btn .calendar-event-participant-text")!.TextContent.Trim().Should().Be("Maya");
            var secondDetails = items[1].QuerySelector(".calendar-event-details")!;
            secondDetails.QuerySelectorAll(".calendar-event-details-meta").Should().BeEmpty();
            secondDetails.QuerySelectorAll(".calendar-event-members").Should().BeEmpty();
            secondDetails.TextContent.Should().NotContain("Maya");
            secondDetails.QuerySelector(".calendar-event-edit-btn").Should().NotBeNull();
            secondDetails.QuerySelector(".calendar-event-delete-btn").Should().NotBeNull();
        });
    }

    [Fact]
    public async Task CalendarPage_EventModal_ShouldListAllActiveMembersUnselectedByDefault_AndPersistEditRemoval()
    {
        var monday = new DateOnly(2026, 11, 9);
        using var bundle = SetupServices(monday);
        var anna = await bundle.FamilyMemberService.CreateAsync("Anna");
        var erik = await bundle.FamilyMemberService.CreateAsync("Erik");

        var cut = RenderComponent<CalendarPage>();
        cut.WaitForAssertion(() => cut.Find(".calendar-new-event-btn").Should().NotBeNull());

        // Open New Event modal
        cut.Find(".calendar-new-event-btn").Click();
        cut.WaitForAssertion(() => cut.Find(".calendar-form-dialog").Should().NotBeNull());

        // No free-text member input; all active members appear unselected by default
        cut.FindAll("#calendar-event-member-input").Should().BeEmpty();
        var chips = cut.FindAll(".calendar-member-toggle-chip").ToList();
        chips.Should().HaveCount(2);
        chips.Should().OnlyContain(c => c.GetAttribute("aria-pressed") == "false");
        chips.Should().OnlyContain(c => c.QuerySelector(".calendar-member-toggle-indicator")!.TextContent.Trim() == "+");

        // Select Anna and Erik, submit
        cut.Find("#calendar-event-title").Change("Familjeutflykt");
        cut.Find($".calendar-member-toggle-chip[data-member-id='{anna.Id}']").Click();
        cut.Find($".calendar-member-toggle-chip[data-member-id='{erik.Id}']").Click();
        cut.Find($".calendar-member-toggle-chip[data-member-id='{anna.Id}'] .calendar-member-toggle-indicator")
            .TextContent.Trim().Should().Be("✓");
        cut.Find("form.calendar-form-body").Submit();

        cut.WaitForAssertion(() =>
        {
            var participant = cut.Find(".calendar-day-card[data-date='2026-11-09'] .calendar-event-participant-text");
            participant.TextContent.Trim().Should().Be("2 deltagare");
        });

        // Edit event: saved participants are selected, remove Erik, save
        cut.Find(".calendar-day-card[data-date='2026-11-09'] .calendar-event-summary-btn").Click();
        cut.Find(".calendar-day-card[data-date='2026-11-09'] .calendar-event-edit-btn").Click();
        cut.WaitForAssertion(() => cut.Find(".calendar-form-dialog").Should().NotBeNull());

        cut.Find($".calendar-member-toggle-chip[data-member-id='{anna.Id}']").GetAttribute("aria-pressed").Should().Be("true");
        cut.Find($".calendar-member-toggle-chip[data-member-id='{erik.Id}']").GetAttribute("aria-pressed").Should().Be("true");

        cut.Find($".calendar-member-toggle-chip[data-member-id='{erik.Id}']").Click();
        cut.Find("form.calendar-form-body").Submit();

        cut.WaitForAssertion(() =>
        {
            var participant = cut.Find(".calendar-day-card[data-date='2026-11-09'] .calendar-event-participant-text");
            participant.TextContent.Trim().Should().Be("Anna");
        });
    }

    [Fact]
    public void CalendarPage_WhenNoFamilyMembersRegistered_ShouldShowEmptyStateWithSettingsLink()
    {
        var monday = new DateOnly(2026, 11, 9);
        using var bundle = SetupServices(monday);

        var cut = RenderComponent<CalendarPage>();
        cut.WaitForAssertion(() => cut.Find(".calendar-new-event-btn").Should().NotBeNull());
        cut.Find(".calendar-new-event-btn").Click();

        cut.WaitForAssertion(() =>
        {
            var empty = cut.Find(".calendar-participants-empty");
            empty.TextContent.Should().Contain("Inga familjemedlemmar registrerade ännu.");
            empty.QuerySelector("a[href='/installningar']").Should().NotBeNull();
        });
    }

    [Fact]
    public async Task CalendarPage_And_Home_WhenMemberRenamedOrDeleted_ShouldLiveRefreshDisplayedNames()
    {
        var monday = new DateOnly(2026, 11, 9);
        using var bundle = SetupServices(monday);
        var anna = await bundle.FamilyMemberService.CreateAsync("Anna");
        var erik = await bundle.FamilyMemberService.CreateAsync("Erik");

        await bundle.CalendarService.CreateEventAsync(new CalendarEventInput
        {
            Title = "Middag",
            StartDate = monday,
            IsAllDay = true,
            ParticipantMemberIds = [anna.Id, erik.Id]
        });

        var calCut = RenderComponent<CalendarPage>();
        var homeCut = RenderComponent<Home>();

        calCut.WaitForAssertion(() =>
            calCut.Find(".calendar-day-card[data-date='2026-11-09'] .calendar-event-participant-text")
                .GetAttribute("title").Should().Be("Anna, Erik"));
        homeCut.WaitForAssertion(() => homeCut.Markup.Should().Contain("Anna, Erik"));

        // Rename Anna -> Annika
        await bundle.FamilyMemberService.RenameAsync(anna.Id, "Annika");
        calCut.WaitForAssertion(() =>
            calCut.Find(".calendar-day-card[data-date='2026-11-09'] .calendar-event-participant-text")
                .GetAttribute("title").Should().Be("Annika, Erik"));
        homeCut.WaitForAssertion(() => homeCut.Markup.Should().Contain("Annika, Erik"));

        // Permanently delete Erik -> event stays, only Annika remains
        await bundle.FamilyMemberService.DeleteAsync(erik.Id);
        calCut.WaitForAssertion(() =>
            calCut.Find(".calendar-day-card[data-date='2026-11-09'] .calendar-event-participant-text")
                .TextContent.Trim().Should().Be("Annika"));
        homeCut.WaitForAssertion(() =>
        {
            homeCut.Markup.Should().Contain("Annika");
            homeCut.Markup.Should().NotContain("Erik");
        });
    }

    [Fact]
    public async Task CalendarPage_ExpandedDetails_ShouldShowPlaceholderOnlyWhenNoAdditionalDetailsExist()
    {
        var monday = new DateOnly(2026, 11, 9);
        using var bundle = SetupServices(monday);
        var saga = await bundle.FamilyMemberService.CreateAsync("Saga");
        var erik = await bundle.FamilyMemberService.CreateAsync("Erik");

        // 1. Shared event with no location or notes -> empty details placeholder
        await bundle.CalendarService.CreateEventAsync(new CalendarEventInput
        {
            Title = "Balett",
            StartDate = monday,
            IsAllDay = false,
            StartTime = new TimeOnly(17, 0),
            ParticipantMemberIds = []
        });

        // 2. Single participant event with no location or notes -> name in summary, placeholder in expanded details
        await bundle.CalendarService.CreateEventAsync(new CalendarEventInput
        {
            Title = "Simning",
            StartDate = monday,
            IsAllDay = false,
            StartTime = new TimeOnly(18, 0),
            ParticipantMemberIds = [saga.Id]
        });

        // 3. Multiple participant event with no location or notes -> chips in details, NO placeholder
        await bundle.CalendarService.CreateEventAsync(new CalendarEventInput
        {
            Title = "Middag",
            StartDate = monday,
            IsAllDay = false,
            StartTime = new TimeOnly(19, 0),
            ParticipantMemberIds = [saga.Id, erik.Id]
        });

        // 4. Event with notes -> notes in details, NO placeholder
        await bundle.CalendarService.CreateEventAsync(new CalendarEventInput
        {
            Title = "Läkarbesök",
            StartDate = monday,
            IsAllDay = false,
            StartTime = new TimeOnly(20, 0),
            Notes = "Ta med legitimation",
            ParticipantMemberIds = [saga.Id]
        });

        var cut = RenderComponent<CalendarPage>();
        cut.WaitForAssertion(() =>
            cut.FindAll(".calendar-day-card[data-date='2026-11-09'] .calendar-event-item").Should().HaveCount(4));

        for (var i = 0; i < 4; i++)
        {
            cut.FindAll(".calendar-day-card[data-date='2026-11-09'] .calendar-event-summary-btn").ElementAt(i).Click();
        }

        cut.WaitForAssertion(() =>
        {
            var items = cut.FindAll(".calendar-day-card[data-date='2026-11-09'] .calendar-event-item.is-expanded").ToList();
            items.Should().HaveCount(4);

            // Event 1: no participants, no location, no notes -> placeholder shown + actions preserved
            items[0].QuerySelector(".calendar-event-empty-details")!.TextContent.Trim().Should().Be("Ingen övrig information.");
            items[0].QuerySelector(".calendar-event-edit-btn").Should().NotBeNull();
            items[0].QuerySelector(".calendar-event-delete-btn").Should().NotBeNull();

            // Event 2: 1 participant in summary, no location/notes -> placeholder shown in details + Saga in summary
            items[1].QuerySelector(".calendar-event-summary-btn .calendar-event-participant-text")!.TextContent.Trim().Should().Be("Saga");
            items[1].QuerySelector(".calendar-event-empty-details")!.TextContent.Trim().Should().Be("Ingen övrig information.");

            // Event 3: 2 participants -> participant chips shown, NO placeholder
            items[2].QuerySelector(".calendar-event-members").Should().NotBeNull();
            items[2].QuerySelectorAll(".calendar-event-empty-details").Should().BeEmpty();
            items[2].TextContent.Should().NotContain("Ingen övrig information.");

            // Event 4: notes -> notes shown, NO placeholder
            items[3].QuerySelector(".calendar-event-notes")!.TextContent.Should().Contain("Ta med legitimation");
            items[3].QuerySelectorAll(".calendar-event-empty-details").Should().BeEmpty();
            items[3].TextContent.Should().NotContain("Ingen övrig information.");
        });
    }

    [Fact]
    public async Task CalendarPage_LegacyRecurringEvent_ShouldDisplayAndPreserveLegacyParticipantsInEditModal()
    {
        var monday = new DateOnly(2026, 11, 9);
        using var bundle = SetupServices(monday);
        var saga = await bundle.FamilyMemberService.CreateAsync("Saga");
        var erik = await bundle.FamilyMemberService.CreateAsync("Erik");

        await using (var db = bundle.DbFactory.CreateDbContext())
        {
            db.CalendarEvents.Add(new CalendarEvent
            {
                Title = "Balett",
                StartDate = monday,
                IsAllDay = false,
                StartTime = new TimeOnly(17, 0),
                FamilyMembersCsv = "Saga",
                RecurrenceIntervalWeeks = 1,
                RecurrenceDaysOfWeekMask = (int)IsoWeekdayMask.Monday
            });
            await db.SaveChangesAsync();
        }

        var cut = RenderComponent<CalendarPage>();
        cut.WaitForAssertion(() =>
        {
            var participant = cut.Find(".calendar-day-card[data-date='2026-11-09'] .calendar-event-participant-text");
            participant.TextContent.Trim().Should().Be("Saga");
            participant.TextContent.Trim().Should().NotBe("Gemensam");
        });

        // Expand and click Edit -> Series
        cut.Find(".calendar-day-card[data-date='2026-11-09'] .calendar-event-summary-btn").Click();
        cut.Find(".calendar-day-card[data-date='2026-11-09'] .calendar-event-edit-btn").Click();
        cut.WaitForAssertion(() => cut.Find(".calendar-scope-actions").Should().NotBeNull());
        cut.FindAll(".calendar-scope-actions button").ElementAt(1).Click(); // Entire series

        cut.WaitForAssertion(() =>
        {
            var legacyNote = cut.Find(".calendar-participants-legacy-note");
            legacyNote.TextContent.Should().Contain("Saga");
        });

        // Save without selecting relational chips -> legacy "Saga" is preserved, not silently discarded
        cut.Find("form.calendar-form-body").Submit();
        cut.WaitForAssertion(() => cut.FindAll(".calendar-form-dialog").Should().BeEmpty());
        cut.Find(".calendar-day-card[data-date='2026-11-09'] .calendar-event-participant-text")
            .TextContent.Trim().Should().Be("Saga");

        // Turning off shared events should not match legacy personal event as shared, nor match Erik
        cut.FindAll(".calendar-filter-chip").First(b => b.TextContent.Contains("Erik")).Click();
        cut.WaitForAssertion(() =>
            cut.FindAll(".calendar-day-card[data-date='2026-11-09'] .calendar-event-item").Should().BeEmpty());
        _ = saga;
    }

    [Fact]
    public async Task CalendarPage_MinimalistLayout_ShouldRenderHeadingWeekNavSentenceCaseDaysTodayAndLongTitles()
    {
        var today = new DateOnly(2026, 11, 26); // Thursday, Week 48
        using var bundle = SetupServices(today);

        await bundle.CalendarService.CreateEventAsync(new CalendarEventInput
        {
            Title = "Mycket lång händelsetitel som behöver kunna radbrytas naturligt utan att klippas av på smala mobila vyer",
            StartDate = today,
            IsAllDay = false,
            StartTime = new TimeOnly(14, 15),
            EndTime = new TimeOnly(15, 45)
        });

        var cut = RenderComponent<CalendarPage>();
        cut.WaitForAssertion(() =>
        {
            cut.Find(".calendar-page-title").TextContent.Trim().Should().Be("Kalender");
            cut.Find(".calendar-new-event-btn").TextContent.Trim().Should().Be("+ Ny händelse");
            cut.Find(".calendar-week-label").TextContent.Trim().Should().Be("Vecka 48, 2026");
            cut.Find(".calendar-week-range").TextContent.Trim().Should().Be("23–29 november");

            cut.Find(".calendar-prev-week-btn").GetAttribute("aria-label").Should().Be("Föregående vecka");
            cut.Find(".calendar-next-week-btn").GetAttribute("aria-label").Should().Be("Nästa vecka");

            var todaySection = cut.Find(".calendar-day-section[data-date='2026-11-26']");
            todaySection.QuerySelector(".calendar-day-heading")!.TextContent.Trim().Should().Be("Torsdag 26 november");
            todaySection.QuerySelector(".calendar-day-today-indicator")!.TextContent.Trim().Should().Be("Idag");
            todaySection.QuerySelector(".calendar-day-add-btn")!.GetAttribute("aria-label").Should().Contain("torsdag 26 november");
            todaySection.QuerySelector(".calendar-event-title")!.TextContent.Should()
                .Contain("Mycket lång händelsetitel som behöver kunna radbrytas naturligt utan att klippas av på smala mobila vyer");
            todaySection.QuerySelector(".calendar-event-participant-text")!.TextContent.Trim().Should().Be("Gemensam");
        });
    }

    [Fact]
    public async Task CalendarPage_SwipeWeek_ShouldNavigateAcrossYearBoundariesAndPreserveFilters()
    {
        // Week 53 of 2026 starts 2026-12-28 (ends 2027-01-03)
        var today = new DateOnly(2026, 12, 30);
        using var bundle = SetupServices(today);

        var erik = await bundle.FamilyMemberService.CreateAsync("Erik");
        var saga = await bundle.FamilyMemberService.CreateAsync("Saga");

        await bundle.CalendarService.CreateEventAsync(new CalendarEventInput
        {
            Title = "Eriks nyårsafton",
            StartDate = new DateOnly(2026, 12, 31),
            IsAllDay = true,
            ParticipantMemberIds = [erik.Id]
        });
        await bundle.CalendarService.CreateEventAsync(new CalendarEventInput
        {
            Title = "Sagas januarimöte",
            StartDate = new DateOnly(2027, 1, 5), // Week 1, 2027
            IsAllDay = true,
            ParticipantMemberIds = [saga.Id]
        });
        await bundle.CalendarService.CreateEventAsync(new CalendarEventInput
        {
            Title = "Eriks januariträning",
            StartDate = new DateOnly(2027, 1, 6), // Week 1, 2027
            IsAllDay = true,
            ParticipantMemberIds = [erik.Id]
        });

        var cut = RenderComponent<CalendarPage>();
        cut.WaitForAssertion(() => cut.Find(".calendar-week-label").TextContent.Trim().Should().Be("Vecka 53, 2026"));

        // Deselect Saga so only Erik remains selected
        cut.FindAll(".calendar-filter-chip").First(b => b.TextContent.Contains("Saga")).Click();
        cut.WaitForAssertion(() =>
        {
            cut.Find(".calendar-filter-count").TextContent.Should().Contain("Visar 1 av 1");
        });

        // Swipe left (+1) -> Week 1, 2027, preserving Erik filter
        await cut.InvokeAsync(() => cut.Instance.OnSwipeWeekAsync(1));
        cut.WaitForAssertion(() =>
        {
            cut.Find(".calendar-week-label").TextContent.Trim().Should().Be("Vecka 1, 2027");
            cut.Find(".calendar-filter-count").TextContent.Should().Contain("Visar 1 av 2");
            var titles = cut.FindAll(".calendar-event-title").Select(e => e.TextContent.Trim()).ToList();
            titles.Should().Contain("Eriks januariträning");
            titles.Should().NotContain("Sagas januarimöte");
        });

        // Swipe right (-1) -> back to Week 53, 2026, still preserving Erik filter
        await cut.InvokeAsync(() => cut.Instance.OnSwipeWeekAsync(-1));
        cut.WaitForAssertion(() =>
        {
            cut.Find(".calendar-week-label").TextContent.Trim().Should().Be("Vecka 53, 2026");
            cut.FindAll(".calendar-event-title").Select(e => e.TextContent.Trim()).Should().Contain("Eriks nyårsafton");
        });
    }

    [Fact]
    public async Task CalendarPage_SwipeWeek_WhenModalOpen_ShouldIgnoreNavigation()
    {
        var today = new DateOnly(2026, 11, 26); // Week 48
        using var bundle = SetupServices(today);

        var cut = RenderComponent<CalendarPage>();
        cut.WaitForAssertion(() => cut.Find(".calendar-week-label").TextContent.Trim().Should().Be("Vecka 48, 2026"));

        // Open new event modal
        cut.Find(".calendar-new-event-btn").Click();
        cut.WaitForAssertion(() => cut.FindAll(".calendar-form-dialog").Should().HaveCount(1));

        await cut.InvokeAsync(() => cut.Instance.OnSwipeWeekAsync(1));

        cut.Find(".calendar-week-label").TextContent.Trim().Should().Be("Vecka 48, 2026");
    }

    [Fact]
    public async Task CalendarPage_SwipeInterop_ShouldAttachAndDetachOnDispose()
    {
        var today = new DateOnly(2026, 11, 26);
        using var bundle = SetupServices(today);
        JSInterop.Setup<string?>("phewSwipe.attach", _ => true).SetResult("swipe-1");

        var cut = RenderComponent<CalendarPage>();
        cut.WaitForAssertion(() =>
        {
            JSInterop.Invocations.Should().Contain(i => i.Identifier == "phewSwipe.attach");
        });

        await cut.Instance.DisposeAsync();

        JSInterop.Invocations.Should().Contain(i => i.Identifier == "phewSwipe.detach");
    }

    [Fact]
    public async Task CalendarEventFormModal_SingleOccurrence_StartTimeAfterEndTime_ShowsContextualErrorAndScrollsOnSave()
    {
        var monday = new DateOnly(2026, 11, 9);
        using var bundle = SetupServices(monday);
        var lisa = await bundle.FamilyMemberService.CreateAsync("Lisa");

        var created = await bundle.CalendarService.CreateEventAsync(new CalendarEventInput
        {
            Title = "Simskola",
            StartDate = monday,
            IsAllDay = false,
            StartTime = new TimeOnly(10, 0),
            EndTime = new TimeOnly(11, 30),
            Location = "Simhallen",
            Notes = "Ta med handduk",
            ParticipantMemberIds = [lisa.Id],
            RecurrenceIntervalWeeks = 1,
            RecurrenceDaysOfWeekMask = IsoWeekdayMask.Monday
        });

        var cut = RenderComponent<CalendarPage>();
        cut.WaitForAssertion(() => cut.FindAll(".calendar-event-summary-btn").Should().HaveCount(1));

        // Open single occurrence edit
        cut.Find(".calendar-event-summary-btn").Click();
        cut.Find(".calendar-event-edit-btn").Click();
        cut.WaitForAssertion(() => cut.Find(".calendar-scope-actions").Should().NotBeNull());
        cut.Find(".calendar-scope-actions button").Click(); // "Endast detta tillfälle"
        cut.WaitForAssertion(() => cut.Find("#calendar-event-start-time").Should().NotBeNull());

        // Initially no errors
        cut.FindAll(".field-validation-error").Should().BeEmpty();
        cut.Find("#calendar-event-end-time").HasAttribute("aria-invalid").Should().BeFalse();

        // Owner changes start time to 13:00 while end time remains 11:30
        cut.Find("#calendar-event-start-time").Change("13:00");

        cut.WaitForAssertion(() =>
        {
            var err = cut.Find("#calendar-event-end-time-error");
            err.TextContent.Should().Contain("Sluttiden måste vara senare än starttiden.");
            err.TextContent.Should().NotContain("Parameter");
            err.TextContent.Should().NotContain("endTime");
            var endInput = cut.Find("#calendar-event-end-time");
            endInput.GetAttribute("aria-invalid").Should().Be("true");
            endInput.GetAttribute("aria-describedby").Should().Be("calendar-event-end-time-error");
        });

        // Edit notes to verify form draft is preserved on failed save
        cut.Find("#calendar-event-notes").Change("Uppdaterad anteckning");

        // Attempt to save invalid form
        cut.Find("form.calendar-form-body").Submit();

        cut.WaitForAssertion(() =>
        {
            // Modal stays open, values preserved, scroll helper invoked
            cut.FindAll(".calendar-form-dialog").Should().HaveCount(1);
            cut.Find("#calendar-event-notes").GetAttribute("value").Should().Be("Uppdaterad anteckning");
            JSInterop.Invocations.Should().Contain(i =>
                i.Identifier == "phew.scrollModalFieldIntoView" &&
                i.Arguments.Count >= 3 &&
                Equals(i.Arguments[1], "calendar-event-end-time") &&
                Equals(i.Arguments[2], "calendar-event-end-time-error"));
        });

        // Verify database was not modified with invalid times
        var afterFailed = await bundle.CalendarService.GetOccurrencesAsync(monday, monday.AddDays(13));
        afterFailed.First(o => o.Date == monday).StartTime.Should().Be(new TimeOnly(10, 0));

        // Correct end time to 14:30 -> error clears promptly
        cut.Find("#calendar-event-end-time").Change("14:30");
        cut.WaitForAssertion(() =>
        {
            cut.FindAll("#calendar-event-end-time-error").Should().BeEmpty();
            cut.Find("#calendar-event-end-time").HasAttribute("aria-invalid").Should().BeFalse();
        });

        // Save succeeds and only the intended occurrence changed
        cut.Find("form.calendar-form-body").Submit();
        cut.WaitForAssertion(() => cut.FindAll(".calendar-form-dialog").Should().BeEmpty());

        var afterSave = await bundle.CalendarService.GetOccurrencesAsync(monday, monday.AddDays(13));
        var firstOcc = afterSave.First(o => o.CalendarEventId == created.Id && o.Date == monday);
        var secondOcc = afterSave.First(o => o.CalendarEventId == created.Id && o.Date == monday.AddDays(7));
        firstOcc.StartTime.Should().Be(new TimeOnly(13, 0));
        firstOcc.EndTime.Should().Be(new TimeOnly(14, 30));
        firstOcc.Notes.Should().Be("Uppdaterad anteckning");
        secondOcc.StartTime.Should().Be(new TimeOnly(10, 0));
        secondOcc.EndTime.Should().Be(new TimeOnly(11, 30));
    }

    [Fact]
    public async Task CalendarEventFormModal_StartTimeRevalidatesEndTime_AndOptionalEndTimeAndAllDayWork()
    {
        var today = new DateOnly(2026, 11, 10);
        using var bundle = SetupServices(today);

        var cut = RenderComponent<CalendarPage>();
        cut.WaitForAssertion(() => cut.FindAll(".calendar-day-card").Should().HaveCount(7));

        cut.Find(".calendar-day-card[data-date='2026-11-10'] .calendar-day-add-btn").Click();
        cut.WaitForAssertion(() => cut.Find("#calendar-event-title").Should().NotBeNull());

        cut.Find("#calendar-event-title").Change("Möte");
        cut.Find("#calendar-event-start-time").Change("13:00");
        cut.Find("#calendar-event-end-time").Change("11:30");

        cut.WaitForAssertion(() =>
            cut.Find("#calendar-event-end-time-error").TextContent.Should().Contain("Sluttiden måste vara senare än starttiden."));

        // Changing start time back to 10:00 clears the end-time error
        cut.Find("#calendar-event-start-time").Change("10:00");
        cut.WaitForAssertion(() => cut.FindAll("#calendar-event-end-time-error").Should().BeEmpty());

        // Make it invalid again, then clear optional end time -> valid and saves
        cut.Find("#calendar-event-start-time").Change("13:00");
        cut.WaitForAssertion(() => cut.Find("#calendar-event-end-time-error").Should().NotBeNull());

        cut.Find("#calendar-event-end-time").Change(string.Empty);
        cut.WaitForAssertion(() => cut.FindAll("#calendar-event-end-time-error").Should().BeEmpty());

        cut.Find("form.calendar-form-body").Submit();
        cut.WaitForAssertion(() => cut.FindAll(".calendar-form-dialog").Should().BeEmpty());

        var saved = await bundle.CalendarService.GetOccurrencesAsync(today, today);
        saved.Should().ContainSingle(o => o.Title == "Möte" && o.StartTime == new TimeOnly(13, 0) && o.EndTime == null);

        // New event: invalid end time then toggle All-day -> clears time errors and saves as all-day
        cut.Find(".calendar-day-card[data-date='2026-11-10'] .calendar-day-add-btn").Click();
        cut.WaitForAssertion(() => cut.Find("#calendar-event-title").Should().NotBeNull());
        cut.Find("#calendar-event-title").Change("Heldagsevent");
        cut.Find("#calendar-event-start-time").Change("15:00");
        cut.Find("#calendar-event-end-time").Change("12:00");
        cut.WaitForAssertion(() => cut.Find("#calendar-event-end-time-error").Should().NotBeNull());

        cut.Find("#calendar-event-allday").Change(true);
        cut.WaitForAssertion(() => cut.FindAll("#calendar-event-end-time-error").Should().BeEmpty());

        cut.Find("form.calendar-form-body").Submit();
        cut.WaitForAssertion(() => cut.FindAll(".calendar-form-dialog").Should().BeEmpty());

        var afterAllDay = await bundle.CalendarService.GetOccurrencesAsync(today, today);
        afterAllDay.Should().Contain(o => o.Title == "Heldagsevent" && o.IsAllDay && o.StartTime == null && o.EndTime == null);
    }

    [Fact]
    public async Task CalendarEventFormModal_DeletedEventOnSave_ShowsSafeOperationalErrorAndPreservesDraft()
    {
        var today = new DateOnly(2026, 11, 10);
        using var bundle = SetupServices(today);

        var created = await bundle.CalendarService.CreateEventAsync(new CalendarEventInput
        {
            Title = "Tandläkare",
            StartDate = today,
            IsAllDay = false,
            StartTime = new TimeOnly(10, 0),
            EndTime = new TimeOnly(11, 0)
        });

        var cut = RenderComponent<CalendarPage>();
        cut.WaitForAssertion(() => cut.FindAll(".calendar-event-summary-btn").Should().HaveCount(1));

        cut.Find(".calendar-event-summary-btn").Click();
        cut.Find(".calendar-event-edit-btn").Click();
        cut.WaitForAssertion(() => cut.Find("#calendar-event-title").Should().NotBeNull());

        // Delete the event behind the scenes before saving
        await bundle.CalendarService.DeleteEventAsync(created.Id);

        cut.Find("#calendar-event-title").Change("Tandläkare uppdaterad");
        cut.Find("form.calendar-form-body").Submit();

        cut.WaitForAssertion(() =>
        {
            cut.FindAll(".calendar-form-dialog").Should().HaveCount(1);
            var opErr = cut.Find("#calendar-form-operational-error");
            opErr.GetAttribute("role").Should().Be("alert");
            opErr.TextContent.Should().Contain("Händelsen kunde inte hittas. Den kan ha tagits bort.");
            opErr.TextContent.Should().NotContain(created.Id.ToString());
            cut.Find("#calendar-event-title").GetAttribute("value").Should().Be("Tandläkare uppdaterad");
        });
    }
}
