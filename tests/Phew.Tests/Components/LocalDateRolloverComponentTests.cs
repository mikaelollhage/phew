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
using Phew.Web.Components.Layout;
using Phew.Web.Components.Pages;
using Phew.Web.Services;

namespace Phew.Tests.Components;

public class LocalDateRolloverComponentTests : TestContext
{
    private sealed class FakeTimeProvider(DateTimeOffset utcNow) : TimeProvider
    {
        private DateTimeOffset _utcNow = utcNow;
        public override DateTimeOffset GetUtcNow() => _utcNow;
        public void Advance(TimeSpan delta) => _utcNow = _utcNow.Add(delta);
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

    private sealed class TestEnv : IDisposable
    {
        public required TestDbContextFactory DbFactory { get; init; }
        public required FakeTimeProvider FakeTime { get; init; }
        public required SwedishLocalDateProvider DateProvider { get; init; }
        public required LocalDateSyncService DateSyncService { get; init; }
        public required WeeklyMenuService MenuService { get; init; }
        public required RecipeService RecipeService { get; init; }
        public required CalendarService CalendarService { get; init; }
        public required FamilyMemberService FamilyMemberService { get; init; }

        public void Dispose() => DbFactory.Dispose();
    }

    private async Task<TestEnv> SetupAsync(DateTimeOffset utcNow)
    {
        var dbFactory = new TestDbContextFactory();
        await using (var db = dbFactory.CreateDbContext())
        {
            await DbInitializer.InitializeAsync(db, NullLogger.Instance);
        }

        var fakeTime = new FakeTimeProvider(utcNow);
        var dateProvider = new SwedishLocalDateProvider(fakeTime);
        var dateSyncService = new LocalDateSyncService(dateProvider);

        var calendarNotifier = new CalendarNotifier();
        var familyNotifier = new FamilyMemberNotifier();
        var ratingNotifier = new RecipeRatingNotifier();
        var imageStorage = new MockImageStorageService();

        var recipeService = new RecipeService(dbFactory, imageStorage, NullLogger<RecipeService>.Instance);
        var categoryService = new CategoryService(dbFactory, NullLogger<CategoryService>.Instance);
        var pantryMatcher = new PantryIngredientMatcher();
        var generator = new WeeklyMenuGenerator(new SeededRandomProvider(42), pantryMatcher);
        var menuService = new WeeklyMenuService(dbFactory, generator, pantryMatcher, NullLogger<WeeklyMenuService>.Instance);
        var calendarService = new CalendarService(dbFactory, calendarNotifier, NullLogger<CalendarService>.Instance);
        var familyService = new FamilyMemberService(dbFactory, familyNotifier, calendarNotifier: calendarNotifier);
        var ratingService = new RecipeRatingService(dbFactory, ratingNotifier);

        Services.AddFluentUIComponents();
        Services.AddScoped<AppNotificationService>();
        Services.AddScoped<AppThemeService>();
        Services.AddSingleton<TimeProvider>(fakeTime);
        Services.AddSingleton<IDbContextFactory<AppDbContext>>(dbFactory);
        Services.AddSingleton<IImageStorageService>(imageStorage);
        Services.AddSingleton<ILocalDateProvider>(dateProvider);
        Services.AddSingleton(dateSyncService);
        Services.AddSingleton(calendarNotifier);
        Services.AddSingleton(familyNotifier);
        Services.AddSingleton(ratingNotifier);
        Services.AddSingleton(recipeService);
        Services.AddSingleton(categoryService);
        Services.AddSingleton(menuService);
        Services.AddSingleton(calendarService);
        Services.AddSingleton(familyService);
        Services.AddSingleton(ratingService);
        Services.AddSingleton<IVapidKeyProvider>(new StubVapidKeyProvider());
        Services.AddSingleton<IWebPushClient>(new StubWebPushClient());
        Services.AddSingleton<PushSubscriptionService>();
        JSInterop.Mode = JSRuntimeMode.Loose;

        return new TestEnv
        {
            DbFactory = dbFactory,
            FakeTime = fakeTime,
            DateProvider = dateProvider,
            DateSyncService = dateSyncService,
            MenuService = menuService,
            RecipeService = recipeService,
            CalendarService = calendarService,
            FamilyMemberService = familyService
        };
    }

    [Fact]
    public async Task Home_ShouldRefreshDateDinnersAndCalendarSummary_AcrossMidnightRollover()
    {
        // Monday 2026-11-02 22:55 UTC = 23:55 CET in Europe/Stockholm (W45)
        using var env = await SetupAsync(new DateTimeOffset(2026, 11, 2, 22, 55, 0, TimeSpan.Zero));
        env.DateSyncService.UpdateClientDate(new DateOnly(2026, 11, 2), "Europe/Stockholm");

        var r1 = await env.RecipeService.CreateRecipeAsync(new Recipe { Title = "Måndagspasta", Servings = 4, ServingsUnit = "port" });
        var r2 = await env.RecipeService.CreateRecipeAsync(new Recipe { Title = "Tisdagssoppa", Servings = 4, ServingsUnit = "port" });
        var r3 = await env.RecipeService.CreateRecipeAsync(new Recipe { Title = "Onsdagsgryta", Servings = 4, ServingsUnit = "port" });

        var menu = await env.MenuService.GetOrCreateWeekMenuAsync(new DateOnly(2026, 11, 2));
        menu.Days[0].RecipeId = r1.Id;
        menu.Days[1].RecipeId = r2.Id;
        menu.Days[2].RecipeId = r3.Id;
        await env.MenuService.ConfirmMenuAsync(menu);

        await env.CalendarService.CreateEventAsync(new CalendarEventInput
        {
            Title = "Tisdagsträning",
            StartDate = new DateOnly(2026, 11, 3),
            IsAllDay = false,
            StartTime = new TimeOnly(18, 0)
        });

        await env.CalendarService.CreateEventAsync(new CalendarEventInput
        {
            Title = "Onsdagsmöte",
            StartDate = new DateOnly(2026, 11, 4),
            IsAllDay = false,
            StartTime = new TimeOnly(19, 0)
        });

        var cut = RenderComponent<Home>();
        cut.WaitForAssertion(() =>
        {
            cut.Find(".home-date-intro").TextContent.Should().Contain("Måndag 2 november");
            cut.Find(".home-week-intro").TextContent.Should().Contain("Vecka 45");
            cut.Markup.Should().Contain("Måndagspasta");
            cut.Markup.Should().NotContain("Tisdagssoppa");
            cut.Markup.Should().Contain("En lugn dag idag");
        });

        // Advance past midnight to Tuesday 2026-11-03 00:05 CET
        env.FakeTime.Advance(TimeSpan.FromMinutes(10));
        var changed = env.DateSyncService.UpdateClientDate(new DateOnly(2026, 11, 3), "Europe/Stockholm");
        changed.Should().BeTrue();

        cut.WaitForAssertion(() =>
        {
            cut.Find(".home-date-intro").TextContent.Should().Contain("Tisdag 3 november");
            cut.Find(".home-week-intro").TextContent.Should().Contain("Vecka 45");
            cut.Markup.Should().Contain("Tisdagssoppa");
            cut.Markup.Should().NotContain("Onsdagsgryta");
            cut.Markup.Should().Contain("Tisdagsträning");
        });
    }

    [Fact]
    public async Task LocalDateSyncService_WhenDateUnchanged_DoesNotEmitEvent()
    {
        using var env = await SetupAsync(new DateTimeOffset(2026, 11, 2, 12, 0, 0, TimeSpan.Zero));
        env.DateSyncService.UpdateClientDate(new DateOnly(2026, 11, 2), "Europe/Stockholm");

        var eventCount = 0;
        env.DateSyncService.OnDateChanged += _ => eventCount++;

        var changed = env.DateSyncService.UpdateClientDate(new DateOnly(2026, 11, 2), "Europe/Stockholm");
        changed.Should().BeFalse();
        eventCount.Should().Be(0);
    }

    [Fact]
    public async Task CalendarPage_SundayToMondayRollover_FollowsCurrentWeekAndUpdatesTodayIndicator()
    {
        // Sunday 2026-11-08 22:55 UTC = 23:55 CET (Vecka 45)
        using var env = await SetupAsync(new DateTimeOffset(2026, 11, 8, 22, 55, 0, TimeSpan.Zero));
        env.DateSyncService.UpdateClientDate(new DateOnly(2026, 11, 8), "Europe/Stockholm");

        var cut = RenderComponent<CalendarPage>();
        cut.WaitForAssertion(() =>
        {
            cut.Markup.Should().Contain("Vecka 45, 2026");
            cut.FindAll(".calendar-day-today-indicator").Should().ContainSingle();
            cut.Find(".calendar-day-card.is-today").TextContent.Should().Contain("Söndag 8 november");
        });

        // Advance past midnight to Monday 2026-11-09 00:05 CET (Vecka 46)
        env.FakeTime.Advance(TimeSpan.FromMinutes(10));
        env.DateSyncService.UpdateClientDate(new DateOnly(2026, 11, 9), "Europe/Stockholm");

        cut.WaitForAssertion(() =>
        {
            cut.Markup.Should().Contain("Vecka 46, 2026");
            cut.FindAll(".calendar-day-today-indicator").Should().ContainSingle();
            cut.Find(".calendar-day-card.is-today").TextContent.Should().Contain("Måndag 9 november");
        });
    }

    [Fact]
    public async Task CalendarPage_WhenViewingOtherWeek_DoesNotJumpAwayOnRolloverAndPreservesFilter()
    {
        // Sunday 2026-11-08 22:55 UTC = 23:55 CET (Vecka 45)
        using var env = await SetupAsync(new DateTimeOffset(2026, 11, 8, 22, 55, 0, TimeSpan.Zero));
        env.DateSyncService.UpdateClientDate(new DateOnly(2026, 11, 8), "Europe/Stockholm");

        var member = await env.FamilyMemberService.CreateAsync("Saga");
        await env.CalendarService.CreateEventAsync(new CalendarEventInput
        {
            Title = "Sagas träning",
            StartDate = new DateOnly(2026, 11, 18), // Week 47
            IsAllDay = false,
            StartTime = new TimeOnly(17, 0),
            ParticipantMemberIds = [member.Id]
        });

        await env.CalendarService.CreateEventAsync(new CalendarEventInput
        {
            Title = "Gemensam middag",
            StartDate = new DateOnly(2026, 11, 18), // Week 47
            IsAllDay = false,
            StartTime = new TimeOnly(19, 0)
        });

        var cut = RenderComponent<CalendarPage>();
        cut.WaitForAssertion(() => cut.Markup.Should().Contain("Vecka 45, 2026"));

        // Navigate deliberately to Week 47 (2 clicks forward)
        var nextBtn = cut.Find("button[aria-label='Nästa vecka']");
        await cut.InvokeAsync(() => nextBtn.Click());
        await cut.InvokeAsync(() => cut.Find("button[aria-label='Nästa vecka']").Click());

        cut.WaitForAssertion(() =>
        {
            cut.Markup.Should().Contain("Vecka 47, 2026");
            cut.Markup.Should().Contain("Sagas träning");
            cut.Markup.Should().Contain("Gemensam middag");
        });

        // Hide shared events while keeping member filter active
        var sharedCheckbox = cut.Find("input.calendar-filter-shared-checkbox");
        await cut.InvokeAsync(() => sharedCheckbox.Change(false));

        cut.WaitForAssertion(() =>
        {
            cut.Markup.Should().Contain("Sagas träning");
            cut.Markup.Should().NotContain("Gemensam middag");
        });

        // Rollover across Sunday->Monday to Week 46: user must stay on Week 47 with filter intact
        env.FakeTime.Advance(TimeSpan.FromMinutes(10));
        env.DateSyncService.UpdateClientDate(new DateOnly(2026, 11, 9), "Europe/Stockholm");

        cut.WaitForAssertion(() =>
        {
            cut.Markup.Should().Contain("Vecka 47, 2026");
            cut.Markup.Should().Contain("Sagas träning");
            cut.Markup.Should().NotContain("Gemensam middag");
        });
    }

    [Fact]
    public async Task MainLayout_OnClientLocalDateChangedAsync_UpdatesSyncServiceAndDisposesCleanly()
    {
        using var env = await SetupAsync(new DateTimeOffset(2026, 11, 2, 22, 55, 0, TimeSpan.Zero));
        var cut = RenderComponent<MainLayout>(p => p.Add(x => x.Body, builder => builder.AddContent(0, "Body")));

        // Verify phewLocalDate.init was invoked
        JSInterop.Invocations.Should().Contain(i => i.Identifier == "phewLocalDate.init");

        env.FakeTime.Advance(TimeSpan.FromMinutes(10));
        await cut.InvokeAsync(() => cut.Instance.OnClientLocalDateChangedAsync("2026-11-03", "Europe/Stockholm"));
        env.DateSyncService.CurrentDate.Should().Be(new DateOnly(2026, 11, 3));

        // Invalid date string is safely ignored
        await cut.InvokeAsync(() => cut.Instance.OnClientLocalDateChangedAsync("not-a-date", "Europe/Stockholm"));
        env.DateSyncService.CurrentDate.Should().Be(new DateOnly(2026, 11, 3));

        await cut.Instance.DisposeAsync();
        JSInterop.Invocations.Should().Contain(i => i.Identifier == "phewLocalDate.dispose");
    }
}
