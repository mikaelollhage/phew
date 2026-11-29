using Bunit;
using FluentAssertions;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.FluentUI.AspNetCore.Components;
using Phew.Core.Interfaces;
using Phew.Core.Models;
using Phew.Core.Services;
using Phew.Infrastructure.Data;
using Phew.Infrastructure.Services;
using Phew.Tests.Infrastructure;
using Phew.Web.Components.Common;
using Phew.Web.Components.Pages;
using Phew.Web.Services;

namespace Phew.Tests.Components;

public class HomeV05AndQuickNavTests : TestContext
{
    private sealed class FixedLocalDateProvider(DateOnly today) : ILocalDateProvider
    {
        public DateOnly GetLocalToday() => today;
        public void SetClientLocalDate(DateOnly clientDate) { }
    }

    private sealed class TestBundle : IDisposable
    {
        public required TestDbContextFactory DbFactory { get; init; }
        public required WeeklyMenuService MenuService { get; init; }
        public required RecipeService RecipeService { get; init; }
        public required CalendarService CalendarService { get; init; }
        public required CalendarNotifier CalendarNotifier { get; init; }
        public required FamilyMemberService FamilyMemberService { get; init; }

        public void Dispose() => DbFactory.Dispose();
    }

    private async Task<TestBundle> SetupAsync(DateOnly localToday)
    {
        var dbFactory = new TestDbContextFactory();
        await using (var db = dbFactory.CreateDbContext())
        {
            await DbInitializer.InitializeAsync(db, NullLogger.Instance);
        }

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
        var familyMemberService = new FamilyMemberService(dbFactory, familyNotifier, calendarNotifier: calendarNotifier);
        var ratingService = new RecipeRatingService(dbFactory, ratingNotifier);
        var dateProvider = new FixedLocalDateProvider(localToday);
        var dateSyncService = new LocalDateSyncService(dateProvider);

        Services.AddFluentUIComponents();
        Services.AddScoped<AppNotificationService>();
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
        Services.AddSingleton(familyMemberService);
        Services.AddSingleton(ratingService);
        JSInterop.Mode = JSRuntimeMode.Loose;

        return new TestBundle
        {
            DbFactory = dbFactory,
            MenuService = menuService,
            RecipeService = recipeService,
            CalendarService = calendarService,
            CalendarNotifier = calendarNotifier,
            FamilyMemberService = familyMemberService
        };
    }

    [Fact]
    public async Task Home_RendersApprovedSectionOrder_DateQuickNavDinnerCalendar_WithoutStaticCardsOrTomorrow()
    {
        var today = new DateOnly(2026, 11, 29); // Söndag v.48
        using var env = await SetupAsync(today);

        var r1 = await env.RecipeService.CreateRecipeAsync(new Recipe { Title = "Söndagsstek", Servings = 4 });
        var r2 = await env.RecipeService.CreateRecipeAsync(new Recipe { Title = "Måndagsfisk", Servings = 4 });

        var menu = await env.MenuService.GetOrCreateWeekMenuAsync(today);
        menu.Days[6].RecipeId = r1.Id;
        await env.MenuService.ConfirmMenuAsync(menu);

        var nextMonday = today.AddDays(1);
        var nextMenu = await env.MenuService.GetOrCreateWeekMenuAsync(nextMonday);
        nextMenu.Days[0].RecipeId = r2.Id;
        await env.MenuService.ConfirmMenuAsync(nextMenu);

        var cut = RenderComponent<Home>();

        cut.WaitForAssertion(() =>
        {
            cut.Find(".home-date-intro").TextContent.Should().Be("Söndag 29 november");
            cut.Find(".home-week-intro").TextContent.Should().Be("Vecka 48");

            var html = cut.Markup;
            var introIdx = html.IndexOf("home-page-intro", StringComparison.Ordinal);
            var quickNavIdx = html.IndexOf("home-quick-nav-section", StringComparison.Ordinal);
            var dinnerIdx = html.IndexOf("home-dinner-section", StringComparison.Ordinal);
            var calIdx = html.IndexOf("home-calendar-section", StringComparison.Ordinal);

            introIdx.Should().BeGreaterThanOrEqualTo(0);
            quickNavIdx.Should().BeGreaterThan(introIdx);
            dinnerIdx.Should().BeGreaterThan(quickNavIdx);
            calIdx.Should().BeGreaterThan(dinnerIdx);

            // Removed sections must not appear
            cut.FindAll(".home-tomorrow-card").Should().BeEmpty();
            cut.FindAll(".home-shortcuts-section").Should().BeEmpty();
            html.Should().NotContain("Måndagsfisk");
            html.Should().NotContain("Snabbval i vardagen");
        });
    }

    [Fact]
    public async Task QuickNavigationSection_DefaultAndPersonalizedAndInfoDisclosure_WorkAsSpecified()
    {
        JSInterop.Mode = JSRuntimeMode.Strict;
        JSInterop.Setup<string[]?>("phewQuickNav.getShortcuts")
            .SetResult(["recipes", "favorites", "categories", "shopping-list"]);

        Services.AddFluentUIComponents();
        var cut = RenderComponent<QuickNavigationSection>();

        cut.WaitForAssertion(() =>
        {
            cut.Find("#home-quick-nav-heading").TextContent.Should().Be("Dina vanligaste sidor");
            var links = cut.FindAll(".home-quick-nav-item");
            links.Should().HaveCount(4);
            links.Select(l => l.GetAttribute("href")).Should().Equal("/recept", "/favoriter", "/kategorier", "/inkopslista");
            links.Select(l => l.QuerySelector(".home-quick-nav-label")!.TextContent).Should().Equal("Recept", "Favoriter", "Kategorier", "Inköpslista");
        });

        // Info disclosure
        var infoBtn = cut.Find("#home-quick-nav-info-btn");
        infoBtn.GetAttribute("aria-expanded").Should().Be("false");
        cut.FindAll("#home-quick-nav-info-panel").Should().BeEmpty();

        infoBtn.Click();
        infoBtn.GetAttribute("aria-expanded").Should().Be("true");
        var panel = cut.Find("#home-quick-nav-info-panel");
        panel.TextContent.Should().Contain("Personliga snabbval");
        panel.TextContent.Should().Contain("Här visas de fyra sidor du använder mest. Genvägarna anpassas automatiskt efter dina vanor. Informationen sparas endast i din webbläsare.");

        // Escape closes info panel
        infoBtn.KeyDown(new KeyboardEventArgs { Key = "Escape" });
        cut.FindAll("#home-quick-nav-info-panel").Should().BeEmpty();
    }

    [Fact]
    public void QuickNavigationSection_WhenJsReturnsInvalidOrDuplicateIds_FallsBackToDefaults()
    {
        JSInterop.Mode = JSRuntimeMode.Strict;
        JSInterop.Setup<string[]?>("phewQuickNav.getShortcuts")
            .SetResult(["unknown", "recipes", "recipes"]);

        Services.AddFluentUIComponents();
        var cut = RenderComponent<QuickNavigationSection>();

        var links = cut.FindAll(".home-quick-nav-item");
        links.Should().HaveCount(4);
        links.Select(l => l.GetAttribute("href")).Should().Equal("/inkopslista", "/kalender", "/veckomeny", "/att-gora");
    }

    [Fact]
    public async Task Home_QuickNavigationOrderDoesNotChangeOnCalendarNotificationRefresh()
    {
        var today = new DateOnly(2026, 11, 29);
        using var env = await SetupAsync(today);

        JSInterop.Setup<string[]?>("phewQuickNav.getShortcuts")
            .SetResult(["recipes", "shopping-list", "calendar", "weekly-menu"]);

        var cut = RenderComponent<Home>();
        cut.WaitForAssertion(() =>
        {
            cut.FindAll(".home-quick-nav-item")
                .Select(l => l.GetAttribute("data-quick-nav-id"))
                .Should().Equal("recipes", "shopping-list", "calendar", "weekly-menu");
        });

        // Trigger calendar notification refresh while Home is visible
        await env.CalendarService.CreateEventAsync(new CalendarEventInput
        {
            Title = "Ny händelse",
            StartDate = today,
            IsAllDay = true
        });

        cut.WaitForAssertion(() => cut.Markup.Should().Contain("Ny händelse"));

        // Shortcuts must remain frozen and not re-evaluated for the current Home visit
        JSInterop.Invocations["phewQuickNav.getShortcuts"].Should().HaveCount(1);
        cut.FindAll(".home-quick-nav-item")
            .Select(l => l.GetAttribute("data-quick-nav-id"))
            .Should().Equal("recipes", "shopping-list", "calendar", "weekly-menu");
    }

    [Fact]
    public async Task Home_RecipeWithoutImageAndCalendarHybridFeatures_RenderCleanlyWithoutEmojis()
    {
        var today = new DateOnly(2026, 11, 25); // Onsdag v.48
        using var env = await SetupAsync(today);

        var anna = await env.FamilyMemberService.CreateAsync("Anna");
        var recipe = await env.RecipeService.CreateRecipeAsync(new Recipe
        {
            Title = "Långt receptnamn utan bild med grönsaker och örter",
            Servings = 4
        });

        var menu = await env.MenuService.GetOrCreateWeekMenuAsync(today);
        menu.Days[2].RecipeId = recipe.Id;
        await env.MenuService.SaveDraftAsync(menu);

        await env.CalendarService.CreateEventAsync(new CalendarEventInput
        {
            Title = "Fotbollsträning",
            StartDate = today,
            IsAllDay = false,
            StartTime = new TimeOnly(17, 30),
            EndTime = new TimeOnly(18, 45),
            Location = "IP Plan 2",
            ParticipantMemberIds = [anna.Id],
            RecurrenceIntervalWeeks = 1,
            RecurrenceDaysOfWeekMask = IsoWeekdayMask.Wednesday,
            ReminderMinutesBefore = 30
        });

        await env.CalendarService.CreateEventAsync(new CalendarEventInput
        {
            Title = "Fredagsmys",
            StartDate = today.AddDays(2),
            IsAllDay = true
        });

        var cut = RenderComponent<Home>();

        cut.WaitForAssertion(() =>
        {
            // Preliminary dinner without image
            var dinnerCard = cut.Find(".todays-dinner-card");
            dinnerCard.ClassList.Should().Contain("no-image");
            dinnerCard.QuerySelectorAll("img").Should().BeEmpty();
            cut.Find(".home-dinner-status").TextContent.Should().Contain("Preliminär meny");

            // Calendar Hybrid today
            var calSection = cut.Find(".home-calendar-section");
            calSection.TextContent.Should().Contain("Idag · 1 aktivitet");
            calSection.TextContent.Should().Contain("17:30–18:45");
            calSection.TextContent.Should().Contain("Fotbollsträning");
            calSection.TextContent.Should().Contain("Anna");
            calSection.TextContent.Should().Contain("IP Plan 2");
            calSection.QuerySelectorAll(".calendar-recurring-indicator").Should().HaveCount(1);
            calSection.QuerySelectorAll(".calendar-reminder-indicator").Should().HaveCount(1);

            // No emojis in calendar metadata
            calSection.OuterHtml.Should().NotContain("🔁");
            calSection.OuterHtml.Should().NotContain("🔔");
            calSection.OuterHtml.Should().NotContain("📍");

            // Rest of week collapsed by default
            var toggle = cut.Find("#home-calendar-rest-of-week-toggle");
            toggle.GetAttribute("aria-expanded").Should().Be("false");
            toggle.TextContent.Should().Contain("(1)");
            cut.FindAll("#home-calendar-rest-of-week").Should().BeEmpty();

            // Expand rest of week
            toggle.Click();
            toggle.GetAttribute("aria-expanded").Should().Be("true");
            var restPanel = cut.Find("#home-calendar-rest-of-week");
            restPanel.TextContent.Should().Contain("Fredag 27 november");
            restPanel.TextContent.Should().Contain("Fredagsmys");

            // Open calendar link
            cut.Find(".home-calendar-open-link").GetAttribute("href").Should().Be("/kalender");
        });
    }

    [Fact]
    public async Task Home_EmptyCalendarTodayAndEmptyWeek_ShowsQuietDayAndEmptyRestMessage()
    {
        var today = new DateOnly(2026, 11, 29);
        using var env = await SetupAsync(today);

        var cut = RenderComponent<Home>();

        cut.WaitForAssertion(() =>
        {
            var cal = cut.Find(".home-calendar-section");
            cal.TextContent.Should().Contain("En lugn dag idag");
            cal.TextContent.Should().Contain("Inga planerade aktiviteter.");

            var toggle = cut.Find("#home-calendar-rest-of-week-toggle");
            toggle.Click();
            cut.Find("#home-calendar-rest-of-week").TextContent.Should().Contain("Inga fler händelser denna vecka.");
        });
    }

    [Fact]
    public async Task WeeklyMenuService_GetTodaysPlannedMealAsync_ReturnsOnlyRequestedDay()
    {
        var today = new DateOnly(2026, 11, 2);
        using var env = await SetupAsync(today);

        var none = await env.MenuService.GetTodaysPlannedMealAsync(today);
        none.HasSavedMenu.Should().BeFalse();
        none.HasRecipe.Should().BeFalse();

        var recipe = await env.RecipeService.CreateRecipeAsync(new Recipe { Title = "Pannkakor", Servings = 4 });
        var menu = await env.MenuService.GetOrCreateWeekMenuAsync(today);
        menu.Days[0].RecipeId = recipe.Id;
        menu.Days[0].Servings = 5;
        await env.MenuService.ConfirmMenuAsync(menu);

        var confirmed = await env.MenuService.GetTodaysPlannedMealAsync(today);
        confirmed.HasSavedMenu.Should().BeTrue();
        confirmed.IsConfirmed.Should().BeTrue();
        confirmed.HasRecipe.Should().BeTrue();
        confirmed.Recipe!.Title.Should().Be("Pannkakor");
        confirmed.Servings.Should().Be(5);
    }
}
