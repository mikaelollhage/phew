using System.Net;
using System.Net.Http.Json;
using Bunit;
using FluentAssertions;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.FluentUI.AspNetCore.Components;
using Microsoft.JSInterop;
using Phew.Client.Components.Calendar;
using Phew.Client.Components.Layout;
using Phew.Client.Components.Recipes;
using Phew.Client.Models;
using Phew.Client.Pages;
using Phew.Client.Services;
using Phew.Core.Interfaces;
using Phew.Core.Models;
using Phew.Core.Services;

namespace Phew.Tests.Components;

/// <summary>
/// Production bUnit tests exercising actual Phew.Client WebAssembly components and pages
/// against stubbed HTTP API handlers and loose JS interop.
/// </summary>
public class WasmProductionComponentTests : TestContext
{
    private readonly StubHttpMessageHandler _httpHandler = new();

    public WasmProductionComponentTests()
    {
        JSInterop.Mode = JSRuntimeMode.Loose;
        Services.AddFluentUIComponents();

        var httpClient = new HttpClient(_httpHandler) { BaseAddress = new Uri("http://localhost/") };
        Services.AddSingleton(httpClient);
        Services.AddSingleton(TimeProvider.System);
        Services.AddSingleton<Phew.Core.Interfaces.ILocalDateProvider, SwedishLocalDateProvider>();
        Services.AddSingleton<ServingCalculator>();
        Services.AddSingleton<AppNotificationService>();
        Services.AddSingleton<AppThemeService>();
        Services.AddSingleton<ConnectivityService>();
        Services.AddSingleton<LocalDateSyncService>();
        Services.AddSingleton<RealtimeEventService>();
        Services.AddSingleton<ShoppingListClient>();
        Services.AddSingleton<TodoClient>();
        Services.AddSingleton<RecipeAndHomeClient>();
        Services.AddSingleton<CalendarAndMenuClient>();
        Services.AddSingleton<AdminClient>();

        SeedDefaultApiResponses();
    }

    private void SeedDefaultApiResponses()
    {
        _httpHandler.MapGet("/api/v1/categories", () => new List<CategorySummaryDto>
        {
            new() { Id = 1, Name = "Vardagsmat", ColorHex = "#4caf50", RecipeCount = 2 },
            new() { Id = 2, Name = "Fest & Helg", ColorHex = "#e07a5f", RecipeCount = 1 }
        });

        _httpHandler.MapGet("/api/v1/family-members", () => new List<FamilyMemberSummaryDto>
        {
            new() { Id = 1, Name = "Anna", ColorKey = FamilyMemberColorPalette.DefaultKey, IsActive = true },
            new() { Id = 2, Name = "Erik", ColorKey = "ocean", IsActive = true }
        });

        _httpHandler.MapGet("/api/v1/push/status", () => new PushStatusResponseDto
        {
            IsSubscribed = false,
            ActiveDeviceCount = 0,
            MaxActiveDevices = 5,
            VapidPublicKey = "test-vapid-key"
        });

        _httpHandler.MapGet("/api/v1/backups", () => new BackupOverviewDto
        {
            LocalDestination = new DestinationStatusDto
            {
                DestinationId = "local",
                DisplayName = BackupStorageLabels.Local,
                IsConfigured = true,
                IsAvailable = true,
                VerifiedBackupCount = 1,
                StatusMessage = "Tillgänglig"
            },
            ExternalDestination = new DestinationStatusDto
            {
                DestinationId = "external",
                DisplayName = BackupStorageLabels.External,
                IsConfigured = true,
                IsAvailable = true,
                VerifiedBackupCount = 1,
                StatusMessage = "Tillgänglig"
            },
            Schedule = new BackupScheduleInfoDto
            {
                Enabled = true,
                ScheduleTime = "03:00",
                TimeZone = "Europe/Stockholm",
                NextRunUtc = new DateTimeOffset(2026, 12, 18, 2, 0, 0, TimeSpan.Zero)
            },
            RestorePoints =
            [
                new BackupRestorePointDto
                {
                    BackupId = "20261217-020000-test01",
                    CreatedAtUtc = new DateTimeOffset(2026, 12, 17, 2, 0, 0, TimeSpan.Zero),
                    SizeBytes = 42L * 1024 * 1024,
                    Generation = BackupGeneration.Daily,
                    Generations = [BackupGeneration.Daily],
                    IsVerified = true,
                    StorageLocation = BackupStorageLocation.Both,
                    StorageLabel = BackupStorageLabels.Both
                }
            ]
        });

        _httpHandler.MapGet("/api/v1/home/dashboard", () => new HomeDashboardDto
        {
            Today = new DateOnly(2026, 12, 6),
            TodayMeal = new TodaysMealDto
            {
                Date = new DateOnly(2026, 12, 6),
                HasSavedMenu = true,
                MenuStatus = WeeklyMenuStatus.Confirmed,
                Servings = 4,
                Recipe = new RecipeListItemDto { Id = 10, Title = "Korvstroganoff", Servings = 4, ServingsUnit = "port" }
            },
            WeekOccurrences = new()
        });

        _httpHandler.MapGet("/api/v1/recipes", () => new RecipeListResponseDto
        {
            Recipes = new List<RecipeListItemDto>
            {
                new()
                {
                    Id = 10,
                    Title = "Korvstroganoff",
                    Description = "Klassisk vardagsrätt",
                    Servings = 4,
                    ServingsUnit = "port",
                    IsFavorite = true,
                    Categories = new() { new CategoryDto { Id = 1, Name = "Vardagsmat", ColorHex = "#4caf50" } },
                    IngredientNames = new() { "Falukorv", "Grädde" }
                }
            },
            Categories = new List<CategoryDto>
            {
                new() { Id = 1, Name = "Vardagsmat", ColorHex = "#4caf50" },
                new() { Id = 2, Name = "Fest & Helg", ColorHex = "#e07a5f" }
            }
        });

        _httpHandler.MapGet("/api/v1/recipes/10", () => new RecipeDetailDto
        {
            Id = 10,
            Title = "Korvstroganoff",
            Description = "Klassisk vardagsrätt",
            Notes = "Servera med ris",
            Servings = 4,
            ServingsUnit = "port",
            IsFavorite = true,
            Categories = new() { new CategoryDto { Id = 1, Name = "Vardagsmat", ColorHex = "#4caf50" } },
            Ingredients = new()
            {
                new IngredientDto { Id = 1, Name = "Falukorv", Quantity = 500, Unit = "g", GroupHeader = "Gryta", RawText = "500 g Falukorv" }
            },
            Instructions = new()
            {
                new InstructionStepDto { Id = 1, StepNumber = 1, Text = "Stek korven." }
            }
        });

        _httpHandler.MapGet("/api/v1/weekly-menu/known-ingredients", () => new List<string> { "Kycklingfilé", "Lax" });

        _httpHandler.MapGet("/api/v1/weekly-menu/week", () =>
        {
            var week = CalendarWeek.FromDate(new DateOnly(2026, 12, 6));
            return new WeeklyMenuDto
            {
                Id = 1,
                WeekStartDate = week.WeekStartDate,
                Status = WeeklyMenuStatus.Confirmed,
                HasSavedMenu = true,
                PantryItems = new() { "Kycklingfilé" },
                Days = Enumerable.Range(0, 7).Select(i => new WeeklyMenuDayDto
                {
                    DayIndex = i,
                    Date = week.WeekStartDate.AddDays(i),
                    DayName = CalendarWeek.GetSwedishDayName(i),
                    RecipeId = i == 0 ? 10 : null,
                    RecipeTitle = i == 0 ? "Korvstroganoff" : null,
                    PlannedServings = 4,
                    ServingsUnit = "port",
                    SelectedCategoryIds = new() { 1 }
                }).ToList()
            };
        });

        _httpHandler.MapGet("/api/v1/calendar/week", () =>
        {
            var week = CalendarWeek.FromDate(new DateOnly(2026, 12, 6));
            return new CalendarWeekResponseDto
            {
                WeekStartDate = week.WeekStartDate,
                WeekEndDate = week.WeekEndDate,
                Occurrences = new(),
                FamilyMembers = new()
                {
                    new FamilyMemberSummaryDto { Id = 1, Name = "Anna", ColorKey = FamilyMemberColorPalette.DefaultKey, IsActive = true }
                }
            };
        });
    }

    [Theory]
    [InlineData("day", "Gå till idag", 2027, 3, 27)]
    [InlineData("day", "Gå till idag", 2027, 10, 30)]
    [InlineData("month", "Gå till aktuell månad", 2026, 12, 31)]
    [InlineData("agenda", "Gå till aktuell period", 2027, 1, 3)]
    public void CalendarPage_ReturnPreservesViewAndLocalPeriod(string view, string label, int year, int month, int day)
    {
        Services.GetRequiredService<LocalDateSyncService>()
            .UpdateClientDate(new DateOnly(year, month, day), "Europe/Stockholm");
        var cut = RenderComponent<CalendarPage>();
        var tab = $"[data-view='{view}']";
        cut.Find(tab).Click();
        var initial = cut.Find(".calendar-week-summary").TextContent;
        cut.FindAll(".calendar-today-week-btn").Should().BeEmpty();
        cut.Find(".calendar-next-week-btn").Click();
        cut.Find(".calendar-today-week-btn").TextContent.Should().Contain(label);
        cut.Find(".calendar-today-week-btn").Click();
        cut.Find(tab).GetAttribute("aria-selected").Should().Be("true");
        cut.Find(".calendar-week-summary").TextContent.Should().Be(initial);
        cut.FindAll(".calendar-today-week-btn").Should().BeEmpty();
    }

    [Fact]
    public void CalendarPage_ReturnToCurrentWeek_ShowsOnlyOnOtherWeeksAndNavigatesBack()
    {
        var cut = RenderComponent<CalendarPage>();
        cut.WaitForAssertion(() =>
        {
            cut.FindAll(".calendar-today-week-btn").Should().BeEmpty();
        });

        cut.Find(".calendar-next-week-btn").Click();
        cut.WaitForAssertion(() =>
        {
            var btn = cut.Find(".calendar-today-week-btn");
            btn.TextContent.Should().Contain("Gå till aktuell vecka");
        });

        cut.Find(".calendar-today-week-btn").Click();
        cut.WaitForAssertion(() =>
        {
            cut.FindAll(".calendar-today-week-btn").Should().BeEmpty();
        });
    }

    [Fact]
    public void WeeklyMenuPage_ReturnToCurrentWeek_ShowsOnlyOnOtherWeeksAndNavigatesBack()
    {
        var cut = RenderComponent<WeeklyMenuPage>();
        cut.WaitForAssertion(() =>
        {
            cut.FindAll(".calendar-today-week-btn").Should().BeEmpty();
        });

        cut.Find(".week-next-btn").Click();
        cut.WaitForAssertion(() =>
        {
            var btn = cut.Find(".calendar-today-week-btn");
            btn.TextContent.Should().Contain("Gå till aktuell vecka");
        });

        cut.Find(".calendar-today-week-btn").Click();
        cut.WaitForAssertion(() =>
        {
            cut.FindAll(".calendar-today-week-btn").Should().BeEmpty();
        });
    }

    [Fact]
    public void NavMenu_UsesEnglishKebabCaseRoutes_WithSwedishLabels()
    {
        var cut = RenderComponent<NavMenu>();
        cut.Find("a[href='family']").TextContent.Should().Contain("Familjen");
        cut.Find(".sidebar-nav a[href='']").TextContent.Should().Contain("Hem");
        var hrefs = cut.FindAll("a").Select(a => a.GetAttribute("href")).ToList();

        hrefs.Should().Contain("calendar");
        hrefs.Should().Contain("weekly-menu");
        hrefs.Should().Contain("recipes");
        hrefs.Should().NotContain("favorites");
        hrefs.Should().NotContain("categories");
        hrefs.Should().NotContain("import");
        hrefs.Should().Contain("shopping-list");
        hrefs.Should().Contain("todo");
        hrefs.Should().Contain("settings");
        hrefs.Should().Contain("backup");
        cut.Markup.Should().Contain("Inköpslista");
        cut.Markup.Should().Contain("Veckomeny");
    }

    [Theory]
    [InlineData("/recipes")]
    [InlineData("/recept/5")]
    [InlineData("/favorites")]
    [InlineData("/favoriter")]
    [InlineData("/categories")]
    [InlineData("/kategorier")]
    [InlineData("/import")]
    [InlineData("/importera")]
    public void NavMenu_HighlightsRecipesEntry_AcrossAllRecipeSubpages(string route)
    {
        var nav = Services.GetRequiredService<NavigationManager>();
        nav.NavigateTo(route);

        var cut = RenderComponent<NavMenu>();
        var recipesLink = cut.FindAll("a").Single(a => a.GetAttribute("href") == "recipes");
        recipesLink.ClassList.Should().Contain("active");
        recipesLink.GetAttribute("aria-current").Should().Be("page");
    }

    [Fact]
    public async Task MainLayout_DrawerConsumesOnlyBackWhileOpen()
    {
        var nav = Services.GetRequiredService<NavigationManager>();
        var target = nav.ToAbsoluteUri("/todo").AbsoluteUri;
        JSInterop.Setup<bool>("phew.isDrawerBack", target).SetResult(true);
        var cut = RenderComponent<MainLayout>();
        await cut.Find("#mobile-nav-toggle-btn").ClickAsync(new());
        var drawer = cut.Find("#app-navigation-drawer");
        drawer.GetAttribute("role").Should().Be("dialog");
        drawer.GetAttribute("aria-modal").Should().Be("true");
        cut.Find("#mobile-drawer-close-btn").GetAttribute("aria-label").Should().Be("Stäng meny");
        cut.Find(".app-main").HasAttribute("inert").Should().BeTrue();

        var original = nav.Uri;
        await cut.InvokeAsync(() => nav.NavigateTo(target));
        cut.WaitForAssertion(() => cut.Find("#mobile-nav-toggle-btn").GetAttribute("aria-expanded").Should().Be("false"));
        nav.Uri.Should().Be(original);
        cut.Find(".app-main").HasAttribute("inert").Should().BeFalse();
        await cut.InvokeAsync(() => nav.NavigateTo(target));
        nav.Uri.Should().Be(target);
    }

    [Theory]
    [InlineData("#mobile-drawer-close-btn")]
    [InlineData(".app-drawer-backdrop")]
    [InlineData(".sidebar-nav a[href='recipes']")]
    public async Task MainLayout_DrawerDismissalReleasesNavigation(string selector)
    {
        var nav = Services.GetRequiredService<NavigationManager>();
        var cut = RenderComponent<MainLayout>();
        await cut.Find("#mobile-nav-toggle-btn").ClickAsync(new());
        await cut.Find(selector).ClickAsync(new());
        cut.Find("#app-navigation-drawer").GetAttribute("aria-hidden").Should().Be("true");
        JSInterop.Invocations["phew.setNavDrawerState"].Last().Arguments.Should().Equal(false, true);
        await cut.InvokeAsync(() => nav.NavigateTo("/recipes"));
        nav.Uri.Should().EndWith("/recipes");
        JSInterop.Invocations.Should().NotContain(call => call.Identifier == "phew.isDrawerBack");
    }

    [Fact]
    public void HomePage_RendersApprovedSectionOrder_QuickNav_OptionBDinner_AndTodaysActivities()
    {
        var today = Services.GetRequiredService<LocalDateSyncService>().CurrentDate;
        _httpHandler.MapGet("/api/v1/home/dashboard", () => new HomeDashboardDto
        {
            Today = today,
            TodayMeal = new TodaysMealDto
            {
                Date = today,
                HasSavedMenu = true,
                MenuStatus = WeeklyMenuStatus.Confirmed,
                Servings = 4,
                Recipe = new RecipeListItemDto
                {
                    Id = 10,
                    Title = "Korvstroganoffgratäng med ris – krämig vardagsklassiker i en form",
                    ImagePath = "images/recipes/korv.webp",
                    TotalTimeMinutes = 45,
                    Servings = 4,
                    ServingsUnit = "portioner",
                    RatingSummary = new RecipeRatingSummary(1.0, 4)
                }
            },
            WeekOccurrences =
            [
                new CalendarOccurrenceDto
                {
                    CalendarEventId = 50,
                    Title = "Julfest Stanstad",
                    Date = today,
                    OriginalDate = today,
                    StartTime = new TimeOnly(18, 0),
                    ParticipantMemberIds = [1, 2],
                    FamilyMembers = ["Anna", "Erik"],
                    ReminderMinutesBefore = 30
                }
            ]
        });

        var cut = RenderComponent<HomePage>();
        cut.WaitForAssertion(() =>
        {
            cut.Markup.Should().Contain("Korvstroganoffgratäng med ris – krämig vardagsklassiker i en form");
            cut.Markup.Should().Contain("Dina snabbval");
            cut.Markup.Should().Contain("Dagens middag");
            cut.Markup.Should().Contain("Spikad meny");
            cut.Markup.Should().Contain("Dagens aktiviteter");
            cut.Markup.Should().Contain("Julfest Stanstad");
        });

        // 1. Exact Home section order: intro -> quick nav -> dinner -> activities
        var markup = cut.Markup;
        var introIdx = markup.IndexOf("home-page-intro", StringComparison.Ordinal);
        var quickNavIdx = markup.IndexOf("home-quick-nav-section", StringComparison.Ordinal);
        var dinnerIdx = markup.IndexOf("home-dinner-section", StringComparison.Ordinal);
        var calendarIdx = markup.IndexOf("home-calendar-section", StringComparison.Ordinal);
        introIdx.Should().BeGreaterThanOrEqualTo(0);
        quickNavIdx.Should().BeGreaterThan(introIdx);
        dinnerIdx.Should().BeGreaterThan(quickNavIdx);
        calendarIdx.Should().BeGreaterThan(dinnerIdx);

        // Date and week heading on compact intro row
        cut.Find(".home-date-intro").TextContent.Should().Be(CalendarDisplayHelper.FormatDayHeadingSentenceCase(today));
        cut.Find(".home-week-intro").TextContent.Should().Be($"Vecka {CalendarWeek.FromDate(today).IsoWeek}");

        // Quick nav shortcuts + accessible info disclosure
        cut.FindAll(".home-quick-nav-item").Should().HaveCount(4);
        var infoBtn = cut.Find("#home-quick-nav-info-btn");
        infoBtn.GetAttribute("aria-expanded").Should().Be("false");
        cut.FindAll("#home-quick-nav-info-panel").Should().BeEmpty();
        infoBtn.Click();
        cut.Find("#home-quick-nav-info-btn").GetAttribute("aria-expanded").Should().Be("true");
        cut.Find("#home-quick-nav-info-panel").TextContent.Should().Contain("sparas endast i din webbläsare");
        cut.Find(".home-quick-nav-info-close").Click();
        cut.FindAll("#home-quick-nav-info-panel").Should().BeEmpty();

        // Dinner status contextual link, metadata, rating interaction, and action links
        var confirmedStatusLink = cut.Find("a.home-dinner-status.is-confirmed");
        confirmedStatusLink.ClassList.Should().Contain("home-text-link");
        confirmedStatusLink.GetAttribute("href").Should().Be("/weekly-menu");
        confirmedStatusLink.GetAttribute("aria-label").Should().Contain("veckomenyn");
        confirmedStatusLink.TextContent.Should().Contain("Spikad meny");
        confirmedStatusLink.QuerySelectorAll("svg").Should().HaveCount(2);

        cut.Find(".todays-dinner-meta").TextContent.Should().Contain("45 min");
        cut.Find(".todays-dinner-meta").TextContent.Should().Contain("4 portioner");
        cut.Find(".todays-dinner-rating-badge").TextContent.Should().Contain("1,0");
        cut.Find(".todays-dinner-rating-badge").TextContent.Should().Contain("4 röster");
        cut.Find(".todays-dinner-cook-btn").GetAttribute("href").Should().Be("/recipes/10/cook?portioner=4");
        cut.Find(".todays-dinner-view-btn").GetAttribute("href").Should().Be("/recipes/10");

        var ratingBtn = cut.Find(".todays-dinner-rating-badge");
        ratingBtn.TagName.Should().Be("BUTTON");
        ratingBtn.GetAttribute("aria-label").Should().Contain("Klicka för att betygsätta");

        RecipeListItemDto? ratedRecipe = null;
        var cardCut = RenderComponent<Phew.Client.Components.WeeklyMenu.TodaysDinnerCard>(p => p
            .Add(x => x.Meal, new TodaysMealDto
            {
                Date = today,
                HasSavedMenu = true,
                MenuStatus = WeeklyMenuStatus.Confirmed,
                Servings = 4,
                Recipe = new RecipeListItemDto
                {
                    Id = 10,
                    Title = "Korvstroganoffgratäng med ris – krämig vardagsklassiker i en form",
                    TotalTimeMinutes = 45,
                    Servings = 4,
                    ServingsUnit = "portioner",
                    RatingSummary = new RecipeRatingSummary(1.0, 4)
                }
            })
            .Add(x => x.OnRateRecipe, r => ratedRecipe = r));
        cardCut.Find(".todays-dinner-rating-badge").Click();
        ratedRecipe.Should().NotBeNull();
        ratedRecipe!.Id.Should().Be(10);

        // Resten av veckan, duplicated week number, and Idag · N aktiviteter header removed
        markup.Should().NotContain("Resten av veckan");
        markup.Should().NotContain("home-calendar-week-label");
        markup.Should().NotContain("home-calendar-day-header");
        cut.Find(".home-calendar-open-link").GetAttribute("href").Should().Be("/calendar");
    }

    [Fact]
    public void HomePage_HandlesDraftDinnerWithoutImage_AndEmptyDinnerState()
    {
        var today = Services.GetRequiredService<LocalDateSyncService>().CurrentDate;
        _httpHandler.MapGet("/api/v1/home/dashboard", () => new HomeDashboardDto
        {
            Today = today,
            TodayMeal = new TodaysMealDto
            {
                Date = today,
                HasSavedMenu = true,
                MenuStatus = WeeklyMenuStatus.Draft,
                Servings = 2,
                Recipe = new RecipeListItemDto
                {
                    Id = 11,
                    Title = "Linsgryta utan bild",
                    ImagePath = null,
                    TotalTimeMinutes = 25,
                    Servings = 2,
                    ServingsUnit = "port"
                }
            },
            WeekOccurrences = []
        });

        var draftCut = RenderComponent<HomePage>();
        draftCut.WaitForAssertion(() =>
        {
            var draftStatusLink = draftCut.Find("a.home-dinner-status.is-draft");
            draftStatusLink.ClassList.Should().Contain("home-text-link");
            draftStatusLink.GetAttribute("href").Should().Be("/weekly-menu");
            draftStatusLink.GetAttribute("aria-label").Should().Contain("veckomenyn");
            draftStatusLink.TextContent.Should().Contain("Preliminär meny");
            draftStatusLink.QuerySelectorAll("svg").Should().HaveCount(2);
            draftCut.Find(".todays-dinner-card").ClassList.Should().Contain("no-image");
            draftCut.FindAll(".todays-dinner-image").Should().BeEmpty();
        });

        // Empty dinner state
        _httpHandler.MapGet("/api/v1/home/dashboard", () => new HomeDashboardDto
        {
            Today = today,
            TodayMeal = new TodaysMealDto
            {
                Date = today,
                HasSavedMenu = false,
                Recipe = null
            },
            WeekOccurrences = []
        });

        var emptyCut = RenderComponent<HomePage>();
        emptyCut.WaitForAssertion(() =>
        {
            emptyCut.Find(".home-empty-title").TextContent.Trim().Should().Be("Ingen middag planerad");
            emptyCut.Find(".home-empty-desc").TextContent.Trim().Should().Be("Vad är ni sugna på idag?");
            emptyCut.Find("#home-empty-choose-menu-btn").GetAttribute("href").Should().Be("/weekly-menu");
            emptyCut.Find("#home-empty-browse-recipes-btn").GetAttribute("href").Should().Be("/recipes");
            // Empty dinner does NOT use calm-day illustration
            emptyCut.FindAll(".home-empty-card .home-calendar-calm-illustration").Should().BeEmpty();
        });
    }

    [Fact]
    public void HomePage_Activities_RendersColorRails_ExpandedInlineLabels_FiltersFutureDays_AndIgnoresCalendarFilter()
    {
        var today = Services.GetRequiredService<LocalDateSyncService>().CurrentDate;
        var tomorrow = today.AddDays(1);

        // Even if Calendar's personal member filter is stored, Home shows all family activities
        JSInterop.Setup<string?>("localStorage.getItem", "phew.calendarMemberFilter")
            .SetResult("""{"isAllMode":false,"selectedMemberIds":[1],"showShared":false}""");

        _httpHandler.MapGet("/api/v1/family-members", () => new List<FamilyMemberSummaryDto>
        {
            new() { Id = 1, Name = "Pappa", ColorKey = "dusty-blue", IsActive = true, SortOrder = 1 },
            new() { Id = 2, Name = "Mamma", ColorKey = "rose", IsActive = true, SortOrder = 2 },
            new() { Id = 3, Name = "Ebba", ColorKey = "ochre", IsActive = true, SortOrder = 3 },
            new() { Id = 4, Name = "Saga", ColorKey = "lavender", IsActive = true, SortOrder = 4 }
        });

        _httpHandler.MapGet("/api/v1/home/dashboard", () => new HomeDashboardDto
        {
            Today = today,
            TodayMeal = new TodaysMealDto { Date = today, HasSavedMenu = false },
            WeekOccurrences =
            [
                new CalendarOccurrenceDto
                {
                    CalendarEventId = 201,
                    Title = "Ebba gitarr",
                    Date = today,
                    OriginalDate = today,
                    StartTime = new TimeOnly(16, 0),
                    ParticipantMemberIds = [3],
                    FamilyMembers = ["Ebba"]
                },
                new CalendarOccurrenceDto
                {
                    CalendarEventId = 202,
                    Title = "Julfest Stanstad",
                    Date = today,
                    OriginalDate = today,
                    StartTime = new TimeOnly(18, 0),
                    Location = "Stanstadskolan",
                    Notes = "Ta med fika",
                    ParticipantMemberIds = [2, 3, 4],
                    FamilyMembers = ["Mamma", "Ebba", "Saga"],
                    ReminderMinutesBefore = 30
                },
                new CalendarOccurrenceDto
                {
                    CalendarEventId = 203,
                    Title = "Storstädning",
                    Date = today,
                    OriginalDate = today,
                    IsAllDay = true
                },
                new CalendarOccurrenceDto
                {
                    CalendarEventId = 204,
                    Title = "Morgondagens utflykt",
                    Date = tomorrow,
                    OriginalDate = tomorrow,
                    IsAllDay = true
                }
            ]
        });

        var cut = RenderComponent<HomePage>();
        cut.WaitForAssertion(() =>
        {
            cut.Markup.Should().Contain("Ebba gitarr");
            cut.Markup.Should().Contain("Julfest Stanstad");
            cut.Markup.Should().Contain("Storstädning");
        });

        // Future-day events are NOT rendered on Home
        cut.Markup.Should().NotContain("Morgondagens utflykt");

        // Color rails match single, multi, and shared segments
        var singleSegments = cut.Find("[data-event-id='201']").QuerySelectorAll(".calendar-event-color-segment");
        singleSegments.Should().HaveCount(1);
        singleSegments[0].GetAttribute("data-color-key").Should().Be("ochre");

        var multiSegments = cut.Find("[data-event-id='202']").QuerySelectorAll(".calendar-event-color-segment");
        multiSegments.Select(s => s.GetAttribute("data-color-key")).Should().Equal("rose", "ochre", "lavender");

        cut.Find("[data-event-id='203']").QuerySelectorAll(".calendar-event-color-segment.is-shared").Should().HaveCount(1);

        // Expand Julfest Stanstad inline and verify details + lightweight Calendar link without edit/delete controls
        var multiCard = cut.Find("[data-event-id='202']");
        multiCard.QuerySelector(".calendar-event-summary-btn")!.Click();

        var expandedDetails = cut.Find("[data-event-id='202'] .calendar-event-details");
        expandedDetails.TextContent.Should().Contain("Stanstadskolan");
        expandedDetails.TextContent.Should().Contain("Ta med fika");
        expandedDetails.QuerySelectorAll(".family-member-label-text").Select(n => n.TextContent.Trim())
            .Should().Equal("Mamma", "Ebba", "Saga");
        expandedDetails.QuerySelectorAll(".family-member-color-dot").Select(d => d.GetAttribute("data-color-key"))
            .Should().Equal("rose", "ochre", "lavender");
        expandedDetails.QuerySelector(".home-calendar-detail-link")!.GetAttribute("href").Should().Be("/calendar");
        expandedDetails.QuerySelectorAll(".calendar-event-edit-btn").Should().BeEmpty();
        expandedDetails.QuerySelectorAll(".calendar-event-delete-btn").Should().BeEmpty();
    }

    [Theory]
    [InlineData(8, 0, false, false)]
    [InlineData(20, 0, false, false)]
    [InlineData(0, 0, true, false)]
    [InlineData(12, 0, false, true)]
    public void HomeCalendarSummarySection_PreventsCalmDay_WhenAnyEffectiveEventOccursToday(
        int hour,
        int minute,
        bool isAllDay,
        bool isRecurring)
    {
        var today = new DateOnly(2026, 12, 7);
        var occurrence = new CalendarOccurrenceDto
        {
            CalendarEventId = 300,
            Title = "Aktivitet idag",
            Date = today,
            OriginalDate = today,
            IsAllDay = isAllDay,
            StartTime = isAllDay ? null : new TimeOnly(hour, minute),
            IsRecurring = isRecurring,
            RecurrenceIntervalWeeks = isRecurring ? 1 : 0,
            RecurrenceDaysOfWeekMask = isRecurring ? IsoWeekdayMask.Monday : IsoWeekdayMask.None
        };

        var cut = RenderComponent<HomeCalendarSummarySection>(p => p
            .Add(x => x.Today, today)
            .Add(x => x.Occurrences, [occurrence])
            .Add(x => x.HasValidData, true));

        cut.FindAll(".home-calendar-calm-day").Should().BeEmpty();
        cut.Markup.Should().Contain("Aktivitet idag");
    }

    [Fact]
    public void HomeCalendarSummarySection_CalmDay_PermitsFutureEvents_BlocksLoadingAndInvalid_AndSwitchesThemeAsset()
    {
        var today = new DateOnly(2026, 12, 7);
        var themeService = Services.GetRequiredService<AppThemeService>();
        themeService.UpdateFromClient("light", "light");

        // Loading state never renders calm-day
        var loadingCut = RenderComponent<HomeCalendarSummarySection>(p => p
            .Add(x => x.Today, today)
            .Add(x => x.IsLoading, true)
            .Add(x => x.HasValidData, false));
        loadingCut.FindAll(".home-calendar-calm-day").Should().BeEmpty();

        // Invalid/unavailable data never renders calm-day
        var unavailableCut = RenderComponent<HomeCalendarSummarySection>(p => p
            .Add(x => x.Today, today)
            .Add(x => x.IsLoading, false)
            .Add(x => x.HasValidData, false));
        unavailableCut.FindAll(".home-calendar-calm-day").Should().BeEmpty();
        unavailableCut.Find(".home-calendar-unavailable-state").Should().NotBeNull();

        // Future-only events with valid data permit calm-day and resolve Light SVG
        var calmCut = RenderComponent<HomeCalendarSummarySection>(p => p
            .Add(x => x.Today, today)
            .Add(x => x.HasValidData, true)
            .Add(x => x.Occurrences,
            [
                new CalendarOccurrenceDto
                {
                    CalendarEventId = 400,
                    Title = "Imorgon",
                    Date = today.AddDays(1),
                    OriginalDate = today.AddDays(1),
                    IsAllDay = true
                }
            ]));

        calmCut.Find(".home-calendar-calm-title").TextContent.Trim().Should().Be("En lugn dag idag");
        calmCut.Find(".home-calendar-calm-desc").TextContent.Trim().Should().Be("Inga planerade aktiviteter.");
        var img = calmCut.Find(".home-calendar-calm-illustration");
        img.GetAttribute("src").Should().Be("/images/illustrations/calm-day-light.svg");
        img.GetAttribute("alt").Should().BeEmpty();
        img.GetAttribute("aria-hidden").Should().Be("true");

        // Live theme switch to Dark updates the illustration without reload
        themeService.UpdateFromClient("dark", "dark");
        calmCut.WaitForAssertion(() =>
        {
            calmCut.Find(".home-calendar-calm-illustration")
                .GetAttribute("src").Should().Be("/images/illustrations/calm-day-dark.svg");
        });
    }

    [Fact]
    public async Task HomePage_OfflineStates_DistinguishMissingDataFromValidEmpty_AndReactToPendingLocalEvents()
    {
        using var offlineCtx = new TestContext();
        offlineCtx.JSInterop.Mode = JSRuntimeMode.Loose;
        offlineCtx.Services.AddFluentUIComponents();

        var tier2Store = new Dictionary<string, string>(StringComparer.Ordinal);
        var jsStub = new InMemoryTier2JsRuntime(tier2Store);

        var failingHttp = new HttpClient(new DelegateHttpMessageHandler(_ =>
            throw new HttpRequestException("Offline")))
        {
            BaseAddress = new Uri("http://localhost/")
        };

        var connectivity = new ConnectivityService();
        var localDateProvider = new SwedishLocalDateProvider();
        var localDateSync = new LocalDateSyncService(localDateProvider);
        var today = localDateSync.CurrentDate;
        var recipeClient = new RecipeAndHomeClient(failingHttp, jsStub, connectivity);
        var calendarClient = new CalendarAndMenuClient(failingHttp, jsStub, connectivity);
        var adminClient = new AdminClient(failingHttp, jsStub, connectivity);

        offlineCtx.Services.AddSingleton(failingHttp);
        offlineCtx.Services.AddSingleton<IJSRuntime>(jsStub);
        offlineCtx.Services.AddSingleton(TimeProvider.System);
        offlineCtx.Services.AddSingleton<Phew.Core.Interfaces.ILocalDateProvider>(localDateProvider);
        offlineCtx.Services.AddSingleton(localDateSync);
        offlineCtx.Services.AddSingleton(new AppThemeService());
        offlineCtx.Services.AddSingleton(new AppNotificationService());
        offlineCtx.Services.AddSingleton(connectivity);
        offlineCtx.Services.AddSingleton(new RealtimeEventService(jsStub, connectivity));
        offlineCtx.Services.AddSingleton(recipeClient);
        offlineCtx.Services.AddSingleton(calendarClient);
        offlineCtx.Services.AddSingleton(adminClient);

        // 1. Completely missing offline cache -> must NOT show calm-day or empty-dinner
        var missingCut = offlineCtx.RenderComponent<HomePage>();
        missingCut.WaitForAssertion(() =>
        {
            missingCut.Find(".home-empty-title").TextContent.Should().Contain("Kunde inte hämta dagens middag");
            missingCut.Find(".home-calendar-unavailable-state").Should().NotBeNull();
        });
        missingCut.FindAll(".home-calendar-calm-day").Should().BeEmpty();

        // 2. Stale home_dashboard from a previous week without current calendar_week cache -> still unavailable
        await recipeClient.SaveCachedAsync("home_dashboard", new HomeDashboardDto
        {
            Today = today.AddDays(-7),
            TodayMeal = new TodaysMealDto { Date = today.AddDays(-7), HasSavedMenu = false },
            WeekOccurrences = []
        });
        var staleCut = offlineCtx.RenderComponent<HomePage>();
        staleCut.WaitForAssertion(() =>
        {
            staleCut.Find(".home-calendar-unavailable-state").Should().NotBeNull();
        });
        staleCut.FindAll(".home-calendar-calm-day").Should().BeEmpty();

        // 3. Valid empty offline snapshot for today's week -> calm-day renders offline
        await recipeClient.SaveCachedAsync("home_dashboard", new HomeDashboardDto
        {
            Today = today,
            TodayMeal = new TodaysMealDto { Date = today, HasSavedMenu = false },
            WeekOccurrences = []
        });
        var validEmptyCut = offlineCtx.RenderComponent<HomePage>();
        validEmptyCut.WaitForAssertion(() =>
        {
            validEmptyCut.Find(".home-calendar-calm-day").Should().NotBeNull();
        });

        // 4. Adding a pending local offline event for today suppresses calm-day
        await calendarClient.QueueOfflineSingleEventAsync(new CalendarEventInput
        {
            Title = "Lokal tandläkare",
            StartDate = today,
            IsAllDay = false,
            StartTime = new TimeOnly(14, 0)
        }, existingOpId: "op_today_1", everSubmitted: false);

        var withPendingCut = offlineCtx.RenderComponent<HomePage>();
        withPendingCut.WaitForAssertion(() =>
        {
            withPendingCut.Markup.Should().Contain("Lokal tandläkare");
            withPendingCut.Markup.Should().Contain("Lokal");
        });
        withPendingCut.FindAll(".home-calendar-calm-day").Should().BeEmpty();

        // 5. Removing that final pending local event restores calm-day
        (await calendarClient.DeletePendingSingleEventAsync("op_today_1")).Should().BeTrue();
        var restoredCalmCut = offlineCtx.RenderComponent<HomePage>();
        restoredCalmCut.WaitForAssertion(() =>
        {
            restoredCalmCut.Find(".home-calendar-calm-day").Should().NotBeNull();
        });
    }

    [Fact]
    public void RecipeEditPage_RendersAuthoritativeSections_Categories_Ingredients_Instructions_AndNotes()
    {
        var cut = RenderComponent<RecipeEditPage>(p => p.Add(x => x.Id, 10));
        cut.WaitForAssertion(() =>
        {
            cut.Markup.Should().Contain("Redigera recept");
            cut.Markup.Should().Contain("Grunduppgifter");
            cut.Markup.Should().Contain("Receptbild");
            cut.Markup.Should().Contain("Vardagsmat");
            cut.Markup.Should().Contain("Gryta");
            cut.Markup.Should().Contain("Stek korven.");
            cut.Markup.Should().Contain("Servera med ris");
        });
    }

    [Fact]
    public void ImportPage_RendersUrl_RecipeText_AndJsonLdFallbackSections()
    {
        var cut = RenderComponent<ImportPage>();
        cut.Find("h1").TextContent.Should().Be("Importera recept");
        cut.Find(".todo-back-btn").GetAttribute("href").Should().Be("/recipes");
        cut.Find("#fetch-recipe-btn").HasAttribute("disabled").Should().BeTrue();
        cut.FindAll("#jsonld-input, #recipe-text-input, .recipe-edit-bottom-actions").Should().BeEmpty();
        cut.Find("#recipe-text-toggle").Should().NotBeNull();
        cut.Find("#jsonld-toggle").Should().NotBeNull();

        cut.Find("#jsonld-toggle").Click();
        cut.Find("#jsonld-input").Should().NotBeNull();
        cut.Find(".jsonld-help summary").TextContent.Trim().Should().Be("Hur hittar jag receptdata på en dator?");
        cut.Find("#copy-jsonld-snippet-btn").Should().NotBeNull();
    }

    [Fact]
    public async Task ImportPage_FetchShowsProgressInButtonAndRecoversAfterFailure()
    {
        var response = new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
        _httpHandler.MapPost("/api/v1/import/url", _ => response.Task);
        var cut = RenderComponent<ImportPage>();
        cut.Find("#import-url-input").Input("https://koket.se/soppa");
        var fetch = cut.Find("#fetch-recipe-btn").ClickAsync(new());
        cut.WaitForAssertion(() =>
        {
            var button = cut.Find("#fetch-recipe-btn");
            button.HasAttribute("disabled").Should().BeTrue();
            button.GetAttribute("aria-busy").Should().Be("true");
            button.TextContent.Should().Contain("Hämtar och tolkar receptet…");
            cut.FindAll(".import-status").Should().BeEmpty();
        });
        response.SetResult(await ImportResponse(new() { FailureReason = RecipeImportFailureReason.AccessBlocked }));
        await fetch;
        cut.Find("#fetch-recipe-btn").HasAttribute("disabled").Should().BeFalse();
        cut.Find("#fetch-recipe-btn").TextContent.Trim().Should().Be("Hämta recept");
    }

    private static Task<HttpResponseMessage> ImportResponse(ImportedRecipeDraftDto dto) =>
        Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = JsonContent.Create(dto) });

    private IRenderedComponent<ImportPage> FetchImport(ImportedRecipeDraftDto result)
    {
        _httpHandler.MapPost("/api/v1/import/url", _ => ImportResponse(result));
        var cut = RenderComponent<ImportPage>();
        cut.Find("#import-url-input").Input("https://koket.se/soppa");
        cut.Find("#fetch-recipe-btn").Click();
        return cut;
    }

    [Fact]
    public void ImportPage_BlockedUrlOffersPasteJsonAndManualWithOriginalSource()
    {
        var cut = FetchImport(new() { FailureReason = RecipeImportFailureReason.AccessBlocked });
        cut.WaitForAssertion(() => cut.Find(".import-notice h2").TextContent.Should().Contain("Automatisk hämtning blockerad"));
        cut.FindAll("#jsonld-input, #retry-fetch-btn").Should().BeEmpty();
        cut.Find("#btn-open-textimport").Click();
        cut.Find("#recipe-text-input").Should().NotBeNull();
        cut.Find("#jsonld-toggle").Click();
        cut.FindAll("#recipe-text-input").Should().BeEmpty();
        cut.Find("#copy-jsonld-snippet-btn").Should().NotBeNull();
        cut.Find("#btn-manual-input").Click();
        cut.FindComponent<RecipeBasicInfoFields>().Instance.Recipe!.SourceUrl.Should().Be("https://koket.se/soppa");
        cut.Find(".import-status").TextContent.Should().Contain("Manuellt utkast");
    }

    [Theory]
    [InlineData("text", "recipe-text", "Soppa")]
    [InlineData("jsonld", "jsonld", "{\"name\":\"Soppa\"}")]
    public void ImportPage_AlternateMethodsKeepModeSourceAndReview(string mode, string prefix, string input)
    {
        ImportTextRequest? request = null;
        _httpHandler.MapPost("/api/v1/import/text", async req =>
        {
            request = await req.Content!.ReadFromJsonAsync<ImportTextRequest>();
            return await ImportResponse(new() { Success = true, Title = "Soppa", HasImageProperty = true, WarningMessage = "Granska stegen" });
        });
        var cut = RenderComponent<ImportPage>();
        cut.Find("#import-url-input").Input("https://koket.se/soppa");
        cut.Find($"#{prefix}-toggle").Click();
        cut.Find($"#{prefix}-input").Input(input);
        cut.Find($"#parse-{prefix}-btn").Click();
        cut.WaitForAssertion(() => cut.Find("h1").TextContent.Should().Be("Granska recept"));
        request!.Mode.Should().Be(mode);
        request.Text.Should().Be(input);
        request.FallbackSourceUrl.Should().Be("https://koket.se/soppa");
        cut.Markup.Should().Contain(mode == "text" ? "Granska stegen" : "ogiltig eller osäker");
    }

    [Fact]
    public void ImportPage_FailedReplacementKeepsEditedDraftImageAndConfirmedDiscardDeletesIt()
    {
        int deletes = 0;
        _httpHandler.MapPost("/api/v1/recipes/image/delete", _ =>
        {
            deletes++;
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK));
        });
        var cut = FetchImport(new() { Success = true, Title = "Soppa", ImagePath = "images/soup.webp" });
        cut.WaitForAssertion(() => cut.Find(".recipe-image-preview-img").GetAttribute("src").Should().Be("/images/soup.webp"));
        cut.Find("#import-title").Input("Min soppa");
        cut.Find(".todo-back-btn").Click();
        cut.Find("#resume-draft").TextContent.Should().Contain("Min soppa");
        _httpHandler.MapPost("/api/v1/import/url", _ => ImportResponse(new() { FailureReason = RecipeImportFailureReason.Timeout }));
        cut.Find("#fetch-recipe-btn").Click();
        cut.Find("[role=dialog] .btn-danger-custom").Click();
        cut.WaitForAssertion(() => cut.Find("#retry-fetch-btn").Should().NotBeNull());
        cut.Find("#resume-draft").Click();
        cut.FindComponent<RecipeBasicInfoFields>().Instance.Recipe!.Title.Should().Be("Min soppa");
        cut.Find(".recipe-edit-cancel-btn").Click();
        cut.Find("[role=dialog] .btn-secondary-custom").Click();
        deletes.Should().Be(0);
        cut.Find(".recipe-edit-cancel-btn").Click();
        cut.Find("[role=dialog] .btn-danger-custom").Click();
        cut.WaitForAssertion(() => cut.Find("#fetch-recipe-btn").Should().NotBeNull());
        cut.FindAll("#resume-draft, .recipe-edit-sections").Should().BeEmpty();
        deletes.Should().Be(1);
    }

    [Fact]
    public void ImportPage_ImageReplacementKeepsPreviewOnFailureAndShowsInlineSuccess()
    {
        var cut = FetchImport(new() { Success = true, Title = "Soppa", ImagePath = "images/old.webp" });
        cut.WaitForAssertion(() => cut.Find(".recipe-image-preview-img").Should().NotBeNull());
        var file = InputFileContent.CreateFromBinary([1, 2, 3], "soup.png");
        _httpHandler.MapPost("/api/v1/recipes/image", _ => Task.FromResult(new HttpResponseMessage(HttpStatusCode.BadRequest)));
        cut.FindComponent<Microsoft.AspNetCore.Components.Forms.InputFile>().UploadFiles(file);
        cut.WaitForAssertion(() => cut.Find(".image-upload-feedback").TextContent.Should().Contain("kunde inte laddas upp"));
        cut.Find(".recipe-image-preview-img").GetAttribute("src").Should().Be("/images/old.webp");

        _httpHandler.MapPost("/api/v1/recipes/image", _ => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = JsonContent.Create(new { imagePath = "images/new.webp" })
        }));
        cut.FindComponent<Microsoft.AspNetCore.Components.Forms.InputFile>().UploadFiles(file);
        cut.WaitForAssertion(() => cut.Find(".recipe-image-preview-img").GetAttribute("src").Should().Be("/images/new.webp"));
        cut.Find(".image-upload-feedback").ClassList.Should().NotContain("rb-feedback-floating");
    }

    [Fact]
    public async Task ImportPage_ReviewValidatesAndSavesEditedFieldsOnce()
    {
        var completion = new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
        SaveRecipeRequest? saved = null;
        int saves = 0;
        _httpHandler.MapPost("/api/v1/recipes", async req =>
        {
            saves++;
            saved = await req.Content!.ReadFromJsonAsync<SaveRecipeRequest>();
            return await completion.Task;
        });
        var cut = FetchImport(new()
        {
            Success = true, Title = "Soppa", SourceHost = "koket.se", ImagePath = "images/soup.webp",
            Ingredients = [new() { Name = "vatten", Quantity = 2, Unit = "dl" }],
            Instructions = [new() { Text = "Koka.", GroupHeader = "Soppa" }, new() { Text = "Servera." }]
        });
        cut.WaitForAssertion(() => cut.Find("h1").TextContent.Should().Be("Granska recept"));
        cut.FindAll("#import-url-input, #jsonld-toggle").Should().BeEmpty();
        cut.Find(".import-status").TextContent.Should().Contain("Importerat från koket.se");
        cut.Find(".import-reminder").TextContent.Should().Contain("inte sparat");
        cut.Find("#import-title").Input("");
        cut.Find(".recipe-edit-save-btn").Click();
        cut.Find(".field-validation-error").TextContent.Should().Contain("Ange en titel");
        saves.Should().Be(0);
        cut.Find("#import-title").Input("Min soppa");
        cut.Find(".recipe-image-remove-btn").Click();
        cut.Find("#import-image-upload").GetAttribute("accept").Should().Contain(".webp");
        cut.Find(".recipe-category-selector button").Click();
        cut.Find(".ingredient-summary-trigger").Click();
        cut.Find(".ingredient-editor-inputs fluent-text-field:nth-of-type(3)").Input("mjölk");
        cut.Find(".instruction-summary-trigger").Click();
        cut.Find(".instruction-editor-inputs fluent-text-area").Input("Sjud.");
        cut.WaitForAssertion(() =>
        {
            var recipe = cut.FindComponent<RecipeBasicInfoFields>().Instance.Recipe!;
            recipe.Ingredients.Single().Name.Should().Be("mjölk");
            recipe.Instructions.First().InstructionText.Should().Be("Sjud.");
        });
        var saving = cut.Find(".recipe-edit-save-btn").ClickAsync(new());
        cut.WaitForAssertion(() => cut.Find(".recipe-edit-save-btn").HasAttribute("disabled").Should().BeTrue());
        cut.Find(".recipe-edit-save-btn").Click();
        completion.SetResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = JsonContent.Create(new { id = 42 }) });
        await saving;
        saves.Should().Be(1);
        saved!.Title.Should().Be("Min soppa");
        saved.ImagePath.Should().BeNull();
        saved.CategoryIds.Should().Equal(1);
        saved.Ingredients.Single().Name.Should().Be("mjölk");
        saved.Ingredients.Single().Quantity.Should().Be(2);
        saved.Instructions.Select(s => s.Text).Should().Equal("Sjud.", "Servera.");
        saved.Instructions.First().GroupHeader.Should().Be("Soppa");
        Services.GetRequiredService<NavigationManager>().Uri.Should().EndWith("/recipes/42");
    }

    [Fact]
    public void WeeklyMenuPage_RendersPantrySection_SevenDayCards_AndToolbarActions()
    {
        var cut = RenderComponent<WeeklyMenuPage>();
        cut.WaitForAssertion(() =>
        {
            cut.Find("h1.weekly-page-title").TextContent.Trim().Should().Be("Veckomeny");
            cut.Find(".weekly-status-indicator.is-confirmed").TextContent.Should().Contain("Spikad");
            cut.Find(".calendar-week-nav").Should().NotBeNull();
            cut.Find(".week-prev-btn").GetAttribute("aria-label").Should().Be("Föregående vecka");
            cut.Find(".week-next-btn").GetAttribute("aria-label").Should().Be("Nästa vecka");

            cut.Markup.Should().Contain("Ingredienser hemma");
            cut.Find(".weekly-pantry-summary").TextContent.Should().Contain("Kycklingfilé");
            cut.FindAll(".weekly-day-card").Should().HaveCount(7);
            cut.Markup.Should().Contain("Korvstroganoff");

            // D2: no standalone Recept/Visa recept button; image & title link directly with chevron affordance
            cut.FindAll(".weekly-day-view-link").Should().BeEmpty();
            cut.Find(".weekly-day-recipe-link").GetAttribute("href").Should().Be("/recept/10");
            cut.Find(".weekly-day-recipe-link .weekly-day-recipe-chevron").Should().NotBeNull();
            cut.Find(".weekly-day-category-toggle .weekly-day-category-chevron").Should().NotBeNull();
            cut.Find(".weekly-day-action-btn.weekly-day-reroll-btn").TextContent.Should().Contain("Slumpa");
            cut.Find(".weekly-day-action-btn.weekly-day-change-recipe-toggle").TextContent.Should().Contain("Byt");

            // Clean confirmed menu: no unsaved-row
            cut.FindAll(".weekly-unsaved-row").Should().BeEmpty();

            // Confirmed clean menu: Inköpslista is primary, Föreslå meny is secondary, More is compact ellipsis
            cut.Find(".create-shopping-list-btn").ClassList.Should().Contain("btn-primary-custom");
            cut.Find(".generate-week-btn").ClassList.Should().Contain("btn-secondary-custom");
            cut.Find(".generate-week-btn").TextContent.Trim().Should().Be("Föreslå meny");
            cut.Find(".weekly-more-actions-toggle").GetAttribute("aria-label").Should().Be("Fler åtgärder");
        });
    }

    [Fact]
    public void WeeklyMenuPage_UnplannedEmptyWeek_PrioritizesGenerate_AndRendersCompactEmptyDays()
    {
        var week = CalendarWeek.FromDate(new DateOnly(2026, 12, 6));
        _httpHandler.MapGet("/api/v1/weekly-menu/week", () => new WeeklyMenuDto
        {
            Id = 0,
            WeekStartDate = week.WeekStartDate,
            Status = WeeklyMenuStatus.Draft,
            HasSavedMenu = false,
            PantryItems = new(),
            Days = Enumerable.Range(0, 7).Select(i => new WeeklyMenuDayDto
            {
                DayIndex = i,
                Date = week.WeekStartDate.AddDays(i),
                DayName = CalendarWeek.GetSwedishDayName(i),
                RecipeId = null,
                PlannedServings = 4,
                SelectedCategoryIds = new() { 1 }
            }).ToList()
        });

        var cut = RenderComponent<WeeklyMenuPage>();
        cut.WaitForAssertion(() =>
        {
            cut.Find(".weekly-status-indicator.is-draft").TextContent.Should().Contain("Utkast");
            cut.FindAll(".weekly-status-indicator.is-unsaved").Should().BeEmpty();
            cut.Find(".weekly-pantry-summary").TextContent.Should().Contain("Inga angivna");
            cut.Find(".generate-week-btn").ClassList.Should().Contain("btn-primary-custom");
            cut.Find(".create-shopping-list-btn").HasAttribute("disabled").Should().BeTrue();
            cut.FindAll(".weekly-day-empty-text").Should().HaveCount(7);
            cut.Find(".weekly-day-empty-text").TextContent.Should().Be("Ingen middag vald");
            cut.FindAll(".weekly-day-generation-note").Should().BeEmpty();
        });
    }

    [Fact]
    public void WeeklyMenuPage_DraftWithMeals_PrioritizesConfirm_ShowsSaveDraft_AndDistinguishesUnsavedChanges()
    {
        var week = CalendarWeek.FromDate(new DateOnly(2026, 12, 6));
        _httpHandler.MapGet("/api/v1/weekly-menu/week", () => new WeeklyMenuDto
        {
            Id = 2,
            WeekStartDate = week.WeekStartDate,
            Status = WeeklyMenuStatus.Draft,
            HasSavedMenu = true,
            PantryItems = new() { "Kycklingfilé" },
            Days = Enumerable.Range(0, 7).Select(i => new WeeklyMenuDayDto
            {
                DayIndex = i,
                Date = week.WeekStartDate.AddDays(i),
                DayName = CalendarWeek.GetSwedishDayName(i),
                RecipeId = i == 0 ? 10 : null,
                RecipeTitle = i == 0 ? "Korvstroganoff" : null,
                PlannedServings = 4,
                ServingsUnit = "port",
                SelectedCategoryIds = new() { 1 }
            }).ToList()
        });

        var cut = RenderComponent<WeeklyMenuPage>();
        cut.WaitForAssertion(() =>
        {
            cut.Find(".confirm-week-btn").ClassList.Should().Contain("btn-primary-custom");
            cut.Find(".save-draft-btn").ClassList.Should().Contain("btn-secondary-custom");
            cut.FindAll(".weekly-status-indicator.is-unsaved").Should().BeEmpty();
        });

        // Change servings -> marks unsaved changes
        cut.Find(".servings-btn[aria-label='Öka portioner']").Click();
        cut.WaitForAssertion(() =>
        {
            cut.Find(".weekly-status-indicator.is-unsaved").TextContent.Should().Contain("Osparade ändringar");
        });

        // Expand pantry, add & remove ingredient
        cut.Find(".weekly-pantry-toggle").Click();
        cut.Find("#weekly-pantry-input").Input("Lax");
        cut.Find(".pantry-add-btn").Click();
        cut.WaitForAssertion(() =>
        {
            cut.FindAll(".pantry-tag-chip").Should().HaveCount(2);
            cut.Find(".weekly-pantry-summary").TextContent.Should().Contain("Kycklingfilé · Lax");
        });
        cut.Find(".pantry-tag-remove-btn[aria-label='Ta bort Lax']").Click();
        cut.WaitForAssertion(() =>
        {
            cut.FindAll(".pantry-tag-chip").Should().HaveCount(1);
        });
    }

    [Fact]
    public void WeeklyMenuPage_GenerationFeedback_OptionC_HandlesSuccessPartialNoMatchAndError()
    {
        var week = CalendarWeek.FromDate(new DateOnly(2026, 12, 6));
        _httpHandler.MapGet("/api/v1/weekly-menu/week", () => new WeeklyMenuDto
        {
            Id = 0,
            WeekStartDate = week.WeekStartDate,
            Status = WeeklyMenuStatus.Draft,
            HasSavedMenu = false,
            Days = Enumerable.Range(0, 7).Select(i => new WeeklyMenuDayDto
            {
                DayIndex = i,
                Date = week.WeekStartDate.AddDays(i),
                DayName = CalendarWeek.GetSwedishDayName(i),
                SelectedCategoryIds = new() { 1 }
            }).ToList()
        });

        WeeklyMenuDto? latestGenerated = null;
        _httpHandler.MapPost("/api/v1/weekly-menu/save", _ => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = JsonContent.Create(latestGenerated!)
        }));

        // 1. Partial generation (5 of 7, 2 days with StatusMessage)
        latestGenerated = new WeeklyMenuDto
        {
            Id = 3,
            WeekStartDate = week.WeekStartDate,
            Status = WeeklyMenuStatus.Draft,
            HasSavedMenu = true,
            Days = Enumerable.Range(0, 7).Select(i => new WeeklyMenuDayDto
            {
                DayIndex = i,
                Date = week.WeekStartDate.AddDays(i),
                DayName = CalendarWeek.GetSwedishDayName(i),
                RecipeId = i < 5 ? 10 : null,
                RecipeTitle = i < 5 ? "Korvstroganoff" : null,
                PlannedServings = 4,
                StatusMessage = i >= 5 ? "Inga recept matchar dagens valda kategorier." : null,
                SelectedCategoryIds = new() { 1 }
            }).ToList()
        };
        _httpHandler.MapPost("/api/v1/weekly-menu/generate", _ => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = JsonContent.Create(latestGenerated)
        }));

        var cut = RenderComponent<WeeklyMenuPage>();
        cut.WaitForAssertion(() => cut.Find(".generate-week-btn").Should().NotBeNull());

        cut.Find(".generate-week-btn").Click();
        cut.WaitForAssertion(() =>
        {
            var fb = cut.Find(".weekly-feedback-banner");
            fb.ClassList.Should().Contain("rb-feedback-info");
            fb.TextContent.Should().Contain("5 av 7 middagar planerade");
            fb.TextContent.Should().Contain("Två dagar saknar matchande recept.");
            cut.FindAll(".weekly-day-generation-note").Should().HaveCount(2);
            cut.Find(".weekly-day-generation-note").TextContent.Should().Contain("Inga matchande recept");
        });

        // Dismiss generation feedback
        cut.Find(".weekly-feedback-close").Click();
        cut.WaitForAssertion(() => cut.FindAll(".weekly-feedback-banner").Should().BeEmpty());

        // StatusMessage lifecycle: toggling category on affected day clears its local "Inga matchande recept" note
        var affectedCard = cut.FindAll(".weekly-day-card").ElementAt(5);
        affectedCard.QuerySelector(".weekly-day-category-toggle")!.Click();
        cut.WaitForAssertion(() =>
        {
            var pickerBtn = cut.FindAll(".weekly-day-card").ElementAt(5).QuerySelector(".day-category-option");
            pickerBtn.Should().NotBeNull();
            pickerBtn!.Click();
        });
        cut.WaitForAssertion(() =>
        {
            cut.FindAll(".weekly-day-generation-note").Should().HaveCount(1);
        });

        // 2. Full success (7 of 7)
        latestGenerated = new WeeklyMenuDto
        {
            Id = 3,
            WeekStartDate = week.WeekStartDate,
            Status = WeeklyMenuStatus.Draft,
            HasSavedMenu = true,
            Days = Enumerable.Range(0, 7).Select(i => new WeeklyMenuDayDto
            {
                DayIndex = i,
                Date = week.WeekStartDate.AddDays(i),
                DayName = CalendarWeek.GetSwedishDayName(i),
                RecipeId = 10,
                RecipeTitle = "Korvstroganoff",
                PlannedServings = 4,
                SelectedCategoryIds = new() { 1 }
            }).ToList()
        };
        _httpHandler.MapPost("/api/v1/weekly-menu/generate", _ => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = JsonContent.Create(latestGenerated)
        }));

        cut.Find(".generate-week-btn").Click();
        cut.WaitForAssertion(() => cut.Find(".modal-backdrop-custom .btn-danger-custom").Click());
        cut.WaitForAssertion(() =>
        {
            var fb = cut.Find(".weekly-feedback-banner");
            fb.ClassList.Should().Contain("rb-feedback-success");
            fb.TextContent.Should().Contain("Alla 7 middagar är planerade.");
        });

        // 3. No matching recipes (0 of 7)
        latestGenerated = new WeeklyMenuDto
        {
            Id = 3,
            WeekStartDate = week.WeekStartDate,
            Status = WeeklyMenuStatus.Draft,
            HasSavedMenu = true,
            Days = Enumerable.Range(0, 7).Select(i => new WeeklyMenuDayDto
            {
                DayIndex = i,
                Date = week.WeekStartDate.AddDays(i),
                DayName = CalendarWeek.GetSwedishDayName(i),
                StatusMessage = "Inga recept matchar dagens valda kategorier.",
                SelectedCategoryIds = new() { 1 }
            }).ToList()
        };
        _httpHandler.MapPost("/api/v1/weekly-menu/generate", _ => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = JsonContent.Create(latestGenerated)
        }));

        cut.Find(".generate-week-btn").Click();
        cut.WaitForAssertion(() => cut.Find(".modal-backdrop-custom .btn-danger-custom").Click());
        cut.WaitForAssertion(() =>
        {
            var fb = cut.Find(".weekly-feedback-banner");
            fb.ClassList.Should().Contain("rb-feedback-warning");
            fb.TextContent.Should().Contain("Inga matchande recept hittades.");
        });

        // 4. Technical error
        _httpHandler.MapPost("/api/v1/weekly-menu/generate", _ => Task.FromResult(new HttpResponseMessage(HttpStatusCode.InternalServerError)));
        cut.Find(".generate-week-btn").Click();
        cut.WaitForAssertion(() => cut.Find(".modal-backdrop-custom .btn-danger-custom").Click());
        cut.WaitForAssertion(() =>
        {
            var fb = cut.Find(".weekly-feedback-banner");
            fb.ClassList.Should().Contain("rb-feedback-error");
            fb.TextContent.Should().Contain("Veckomenyn kunde inte genereras. Försök igen.");
        });
    }

    [Fact]
    public void WeeklyMenuPage_AdditionalActions_AndOfflineState_PreserveSafeguards()
    {
        var cut = RenderComponent<WeeklyMenuPage>();
        cut.WaitForAssertion(() => cut.Find(".weekly-more-actions-toggle").Should().NotBeNull());

        cut.Find(".weekly-more-actions-toggle").Click();
        cut.WaitForAssertion(() =>
        {
            var menu = cut.Find("#weekly-more-actions-menu");
            menu.ClassList.Should().Contain("is-open");
            menu.TextContent.Should().Contain("Återställ standardkategorier");
            menu.TextContent.Should().Contain("Rensa veckomeny");
        });

        // Offline disables mutation buttons
        var connectivity = Services.GetRequiredService<ConnectivityService>();
        connectivity.UpdateBrowserOnline(false);
        cut.WaitForAssertion(() =>
        {
            cut.Find(".generate-week-btn").HasAttribute("disabled").Should().BeTrue();
            cut.Find(".create-shopping-list-btn").HasAttribute("disabled").Should().BeTrue();
        });
    }

    [Fact]
    public void WeeklyMenuShoppingPreview_RendersCompactHeader_WeekContext_AndExpandableMealsWithActualPortions()
    {
        var weekStart = new DateOnly(2026, 12, 7);
        var previewDto = new Phew.Core.Models.WeeklyMenuShoppingPreview
        {
            CalendarWeek = CalendarWeek.FromDate(weekStart),
            WeeklyMenuId = 10,
            HasSavedMenu = true,
            Status = WeeklyMenuStatus.Confirmed,
            PreviewStamp = "stamp-1",
            PlannedMeals =
            [
                new WeeklyMenuPlannedMealDto(0, "Måndag", weekStart, 1, "Kycklingnudlar", 4, 4, "portioner", false, false),
                new WeeklyMenuPlannedMealDto(2, "Onsdag", weekStart.AddDays(2), 2, "Långkokt högrevsgryta med rödvin och timjan", 4, 6, "portioner", true, false)
            ],
            Items =
            [
                new WeeklyMenuPreviewItemDto
                {
                    PreviewItemKey = "k1",
                    Item = new ShoppingListItem { Name = "broccoli", Quantity = 250, Unit = "g" },
                    IsAlreadyAdded = false,
                    IsSelectedByDefault = true,
                    SourceDaysSummary = "Måndag",
                    SourceContributions = []
                }
            ]
        };

        _httpHandler.MapGet("/api/v1/shopping-list/weekly-menu-preview", () => previewDto);

        var cut = RenderComponent<Phew.Client.Components.WeeklyMenu.WeeklyMenuShoppingProposal>(p => p
            .Add(x => x.IsVisible, true)
            .Add(x => x.InitialWeekDate, weekStart)
            .Add(x => x.ReferenceToday, weekStart));

        cut.WaitForAssertion(() =>
        {
            cut.HasComponent<Phew.Client.Components.Common.ShoppingProposalDialog>().Should().BeTrue();
            var title = cut.Find("#shopping-proposal-title").TextContent.Trim();
            title.Should().Be("Inköpsförslag");
            cut.Find(".weekly-shopping-preview-subtitle").TextContent.Should().Contain("Vecka 50, 2026");
            cut.Find(".weekly-shopping-preview-subtitle").TextContent.Should().Contain("7–13 december");
            cut.Find(".weekly-status-indicator.is-confirmed").TextContent.Should().Contain("Spikad");

            var mealsToggle = cut.Find(".weekly-preview-meals-toggle");
            mealsToggle.GetAttribute("aria-expanded").Should().Be("false");
            mealsToggle.TextContent.Should().Contain("2 planerade middagar");
            cut.FindAll("#weekly-preview-meals-panel").Should().BeEmpty();
        });

        cut.Find(".weekly-preview-meals-toggle").Click();
        cut.WaitForAssertion(() =>
        {
            cut.Find(".weekly-preview-meals-toggle").GetAttribute("aria-expanded").Should().Be("true");
            var panel = cut.Find("#weekly-preview-meals-panel");
            var rows = panel.QuerySelectorAll(".weekly-preview-meal-row");
            rows.Length.Should().Be(2);
            rows[0].QuerySelector(".weekly-preview-meal-day")!.TextContent.Trim().Should().Be("Mån");
            rows[0].QuerySelector(".weekly-preview-meal-title")!.TextContent.Trim().Should().Be("Kycklingnudlar");
            rows[0].QuerySelector(".weekly-preview-meal-servings")!.TextContent.Trim().Should().Be("4");
            rows[1].QuerySelector(".weekly-preview-meal-day")!.TextContent.Trim().Should().Be("Ons");
            rows[1].QuerySelector(".weekly-preview-meal-title")!.TextContent.Trim().Should().Be("Långkokt högrevsgryta med rödvin och timjan");
            rows[1].QuerySelector(".weekly-preview-meal-servings")!.TextContent.Trim().Should().Be("6");
        });
    }

    [Fact]
    public void WeeklyMenuShoppingPreview_SupportsQuantityModeSwitching_RowOverrides_NoQuantityItems_AndNonNestedButtons()
    {
        var weekStart = new DateOnly(2026, 12, 7);
        var previewDto = new Phew.Core.Models.WeeklyMenuShoppingPreview
        {
            CalendarWeek = CalendarWeek.FromDate(weekStart),
            WeeklyMenuId = 11,
            HasSavedMenu = true,
            Status = WeeklyMenuStatus.Confirmed,
            PreviewStamp = "stamp-2",
            PlannedMeals =
            [
                new WeeklyMenuPlannedMealDto(0, "Måndag", weekStart, 1, "Pasta", 4, 4, "portioner", false, false)
            ],
            Items =
            [
                new WeeklyMenuPreviewItemDto
                {
                    PreviewItemKey = "onion-1",
                    Item = new ShoppingListItem { Name = "gul lök", Quantity = 1, Unit = "st" },
                    IsAlreadyAdded = false,
                    IsSelectedByDefault = true,
                    SourceDaysSummary = "Måndag",
                    SourceContributions = []
                },
                new WeeklyMenuPreviewItemDto
                {
                    PreviewItemKey = "onion-2",
                    Item = new ShoppingListItem { Name = "gul lök", Quantity = 2, Unit = "st" },
                    IsAlreadyAdded = false,
                    IsSelectedByDefault = true,
                    SourceDaysSummary = "Tisdag",
                    SourceContributions = []
                },
                new WeeklyMenuPreviewItemDto
                {
                    PreviewItemKey = "salt-1",
                    Item = new ShoppingListItem { Name = "Salt och svartpeppar", Quantity = null, Unit = null },
                    IsAlreadyAdded = false,
                    IsSelectedByDefault = true,
                    SourceDaysSummary = "Måndag",
                    SourceContributions = []
                }
            ]
        };

        _httpHandler.MapGet("/api/v1/shopping-list/weekly-menu-preview", () => previewDto);

        var cut = RenderComponent<Phew.Client.Components.WeeklyMenu.WeeklyMenuShoppingProposal>(p => p
            .Add(x => x.IsVisible, true)
            .Add(x => x.InitialWeekDate, weekStart)
            .Add(x => x.ReferenceToday, weekStart));

        cut.WaitForAssertion(() =>
        {
            // QuantityFree groups the two gul lök items into 1 row + 1 salt row = 2 rows
            cut.FindAll(".weekly-preview-item-row").Count.Should().Be(2);
            cut.Find(".weekly-preview-confirm-btn").TextContent.Should().Contain("Lägg till i inköpslistan (2)");
            cut.Find(".weekly-preview-selection-hint").TextContent.Should().Contain("Avmarkera det ni redan har hemma. Tryck på vågen för att inkludera eller ta bort mängden.");

            // Group badge button must NOT be nested inside <label>
            cut.FindAll("label button").Should().BeEmpty();
            cut.Find(".weekly-preview-group-badge").TextContent.Should().Contain("2 förekomster");

            // Salt without quantity has disabled quantity toggle
            var saltRow = cut.Find("[data-ingredient-name='Salt och svartpeppar']");
            saltRow.QuerySelector(".weekly-preview-qty-icon-btn")!.HasAttribute("disabled").Should().BeTrue();
        });

        // Switch to Med mängder -> 3 separate rows
        cut.Find(".weekly-preview-qty-mode-with").Click();
        cut.WaitForAssertion(() =>
        {
            cut.FindAll(".weekly-preview-item-row").Count.Should().Be(3);
            cut.Find(".weekly-preview-confirm-btn").TextContent.Should().Contain("Lägg till i inköpslistan (3)");
            cut.Find("[data-preview-key='onion-1'] .weekly-preview-qty-icon-btn")
                .GetAttribute("aria-pressed").Should().Be("true");
        });

        // Per-item quantity override on onion-1
        cut.Find("[data-preview-key='onion-1'] .weekly-preview-qty-icon-btn").Click();
        cut.WaitForAssertion(() =>
        {
            var onion1 = cut.Find("[data-preview-key='onion-1']");
            onion1.GetAttribute("data-include-quantity").Should().Be("false");
            onion1.QuerySelector(".weekly-preview-qty-icon-btn")!.GetAttribute("aria-pressed").Should().Be("false");
        });
    }

    [Fact]
    public void WeeklyMenuShoppingPreview_HandlesAlreadyAdded_BulkSelection_Import_AndCancel()
    {
        var weekStart = new DateOnly(2026, 12, 7);
        var previewDto = new Phew.Core.Models.WeeklyMenuShoppingPreview
        {
            CalendarWeek = CalendarWeek.FromDate(weekStart),
            WeeklyMenuId = 12,
            HasSavedMenu = true,
            Status = WeeklyMenuStatus.Confirmed,
            PreviewStamp = "stamp-3",
            PlannedMeals =
            [
                new WeeklyMenuPlannedMealDto(0, "Måndag", weekStart, 1, "Pasta", 4, 4, "portioner", false, false)
            ],
            Items =
            [
                new WeeklyMenuPreviewItemDto
                {
                    PreviewItemKey = "new-1",
                    Item = new ShoppingListItem { Name = "broccoli", Quantity = 250, Unit = "g" },
                    IsAlreadyAdded = false,
                    IsSelectedByDefault = true,
                    SourceDaysSummary = "Måndag",
                    SourceContributions = []
                },
                new WeeklyMenuPreviewItemDto
                {
                    PreviewItemKey = "old-1",
                    Item = new ShoppingListItem { Name = "mjölk", Quantity = 1, Unit = "l" },
                    IsAlreadyAdded = true,
                    IsSelectedByDefault = false,
                    SourceDaysSummary = "Måndag",
                    SourceContributions = []
                }
            ]
        };

        _httpHandler.MapGet("/api/v1/shopping-list/weekly-menu-preview", () => previewDto);
        ConfirmWeeklyMenuShoppingRequest? postedRequest = null;
        _httpHandler.MapPost("/api/v1/shopping-list/weekly-menu-import", async req =>
        {
            postedRequest = await req.Content!.ReadFromJsonAsync<ConfirmWeeklyMenuShoppingRequest>();
            var result = new WeeklyMenuShoppingConfirmResult(
                WeeklyMenuConfirmStatus.Success,
                1,
                1,
                0,
                previewDto,
                null);
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = JsonContent.Create(result)
            };
        });

        WeeklyMenuShoppingConfirmResult? confirmedResult = null;
        bool cancelled = false;
        var cut = RenderComponent<Phew.Client.Components.WeeklyMenu.WeeklyMenuShoppingProposal>(p => p
            .Add(x => x.IsVisible, true)
            .Add(x => x.InitialWeekDate, weekStart)
            .Add(x => x.ReferenceToday, weekStart)
            .Add(x => x.OnConfirmed, r => confirmedResult = r)
            .Add(x => x.OnCancel, () => cancelled = true));

        cut.WaitForAssertion(() =>
        {
            cut.Find(".weekly-preview-summary-counts").TextContent.Should().Contain("1 vara att lägga till");
            cut.Find(".weekly-preview-summary-counts").TextContent.Should().Contain("1 redan tillagda");
            cut.FindAll(".weekly-preview-select-new-btn").Should().BeEmpty();
            cut.FindAll(".weekly-preview-select-all-btn").Should().BeEmpty();
            cut.Find(".weekly-preview-deselect-all-btn").TextContent.Trim().Should().Be("Avmarkera alla");
            cut.Find(".weekly-preview-deselect-all-btn").HasAttribute("disabled").Should().BeFalse();
            cut.Find(".weekly-preview-already-added-toggle").TextContent.Should().Contain("Visa redan tillagda varor (1)");
        });

        // Expand already-added items and check "Redan tillagd" label + selection
        cut.Find(".weekly-preview-already-added-toggle").Click();
        cut.WaitForAssertion(() =>
        {
            var alreadyList = cut.Find("#weekly-preview-already-added-panel");
            alreadyList.TextContent.Should().Contain("Mjölk");
            alreadyList.TextContent.Should().Contain("Redan tillagd");
        });

        // Deselect all -> confirm button disabled, contextual button switches to "Markera alla" and "Markera endast nya" appears
        cut.Find(".weekly-preview-deselect-all-btn").Click();
        cut.WaitForAssertion(() =>
        {
            cut.Find(".weekly-preview-confirm-btn").TextContent.Should().Contain("Lägg till i inköpslistan (0)");
            cut.Find(".weekly-preview-confirm-btn").HasAttribute("disabled").Should().BeTrue();
            cut.FindAll(".weekly-preview-deselect-all-btn").Should().BeEmpty();
            cut.Find(".weekly-preview-select-all-btn").TextContent.Trim().Should().Be("Markera alla");
            cut.Find(".weekly-preview-select-new-btn").TextContent.Trim().Should().Be("Markera endast nya");
        });

        // Select only new -> count is 1, contextual button switches back to "Avmarkera alla"
        cut.Find(".weekly-preview-select-new-btn").Click();
        cut.WaitForAssertion(() =>
        {
            cut.Find(".weekly-preview-confirm-btn").TextContent.Should().Contain("Lägg till i inköpslistan (1)");
            cut.Find(".weekly-preview-confirm-btn").HasAttribute("disabled").Should().BeFalse();
            cut.Find(".weekly-preview-deselect-all-btn").TextContent.Trim().Should().Be("Avmarkera alla");
        });

        // Confirm import
        cut.Find(".weekly-preview-confirm-btn").Click();
        cut.WaitForAssertion(() =>
        {
            postedRequest.Should().NotBeNull();
            postedRequest!.SelectedPreviewItemKeys.Should().BeEquivalentTo(["new-1"]);
            postedRequest.QuantityFreePreviewItemKeys.Should().BeEquivalentTo(["new-1"]);
            confirmedResult.Should().NotBeNull();
        });

        // Cancel
        cut.Find(".weekly-preview-cancel-btn").Click();
        cancelled.Should().BeTrue();
    }

    [Fact]
    public void WeeklyMenuShoppingPreview_HandlesEmptyAndErrorStatesProportionately()
    {
        var weekStart = new DateOnly(2026, 12, 7);
        _httpHandler.MapGet("/api/v1/shopping-list/weekly-menu-preview", () => new Phew.Core.Models.WeeklyMenuShoppingPreview
        {
            CalendarWeek = CalendarWeek.FromDate(weekStart),
            WeeklyMenuId = null,
            HasSavedMenu = false,
            Status = WeeklyMenuStatus.Draft,
            PreviewStamp = "",
            PlannedMeals = [],
            Items = []
        });

        var cut = RenderComponent<Phew.Client.Components.WeeklyMenu.WeeklyMenuShoppingProposal>(p => p
            .Add(x => x.IsVisible, true)
            .Add(x => x.InitialWeekDate, weekStart)
            .Add(x => x.ReferenceToday, weekStart));

        cut.WaitForAssertion(() =>
        {
            cut.Find(".weekly-preview-empty-title").TextContent.Should().Contain("Ingen sparad veckomeny");
            cut.Find(".weekly-preview-confirm-btn").HasAttribute("disabled").Should().BeTrue();
        });
    }

    [Fact]
    public void RecipeShoppingPreviewModal_SharedComponentsWorkWithoutRegressions()
    {
        var recipePreview = new RecipeShoppingPreview
        {
            RecipeId = 1,
            RecipeTitle = "Pannkakor",
            BaseServings = 4,
            TargetServings = 4,
            ServingsUnit = "port",
            PreviewStamp = "r-stamp-1",
            Items =
            [
                new RecipePreviewItemDto
                {
                    PreviewItemKey = "milk-1",
                    Item = new ShoppingListItem { Name = "mjölk", Quantity = 6, Unit = "dl" },
                    IsSelectedByDefault = true
                },
                new RecipePreviewItemDto
                {
                    PreviewItemKey = "salt-1",
                    Item = new ShoppingListItem { Name = "salt", Quantity = 1, Unit = "tsk" },
                    IsSelectedByDefault = true
                }
            ]
        };

        _httpHandler.MapGet("/api/v1/shopping-list/recipe-preview/1", () => recipePreview);
        ConfirmRecipeShoppingRequest? postedRequest = null;
        _httpHandler.MapPost("/api/v1/shopping-list/recipe-import", async req =>
        {
            postedRequest = await req.Content!.ReadFromJsonAsync<ConfirmRecipeShoppingRequest>();
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = JsonContent.Create(new RecipeShoppingConfirmResult(RecipeShoppingConfirmStatus.Success, 2, recipePreview))
            };
        });

        RecipeShoppingConfirmResult? confirmed = null;
        bool cancelled = false;
        var cut = RenderComponent<Phew.Client.Components.Recipes.RecipeShoppingProposal>(p => p
            .Add(x => x.IsVisible, true)
            .Add(x => x.RecipeId, 1)
            .Add(x => x.Servings, 4)
            .Add(x => x.OnConfirmed, r => confirmed = r)
            .Add(x => x.OnCancel, () => cancelled = true));

        cut.WaitForAssertion(() =>
        {
            cut.HasComponent<Phew.Client.Components.Common.ShoppingProposalDialog>().Should().BeTrue();
            cut.Find("#shopping-proposal-title").TextContent.Trim().Should().Be("Inköpsförslag");
            cut.Find(".shopping-proposal-context-title").TextContent.Trim().Should().Be("Pannkakor");
            cut.Markup.Should().Contain("Skalat för 4 port (grundrecept: 4 port)");
            cut.FindAll(".weekly-preview-item-row").Count.Should().Be(2);
            cut.Find(".weekly-preview-qty-mode-free").TextContent.Trim().Should().Be("Utan mängder");
            cut.Find(".weekly-preview-qty-mode-with").TextContent.Trim().Should().Be("Med mängder");
            cut.Find(".weekly-preview-confirm-btn").TextContent.Should().Contain("Lägg till i inköpslistan (2)");
        });

        // Switch to WithQuantity and toggle salt back to quantity-free
        cut.Find(".weekly-preview-qty-mode-with").Click();
        cut.WaitForAssertion(() =>
        {
            cut.Find("[data-preview-key='milk-1']").GetAttribute("data-include-quantity").Should().Be("true");
            cut.Find("[data-preview-key='salt-1']").GetAttribute("data-include-quantity").Should().Be("true");
        });
        cut.Find("[data-preview-key='salt-1'] .weekly-preview-qty-icon-btn").Click();
        cut.WaitForAssertion(() =>
        {
            cut.Find("[data-preview-key='salt-1']").GetAttribute("data-include-quantity").Should().Be("false");
        });

        cut.Find(".weekly-preview-confirm-btn").Click();
        cut.WaitForAssertion(() =>
        {
            postedRequest.Should().NotBeNull();
            postedRequest!.SelectedPreviewItemKeys.Should().BeEquivalentTo(["milk-1", "salt-1"]);
            postedRequest.QuantityFreePreviewItemKeys.Should().BeEquivalentTo(["salt-1"]);
            confirmed.Should().NotBeNull();
        });

        cut.Find(".weekly-preview-cancel-btn").Click();
        cancelled.Should().BeTrue();
    }

    [Fact]
    public void RecipeShoppingProposal_DisplaysScaledServingsHeader_SupportsSelectionDeselection_AndCancelDoesNotPost()
    {
        var recipePreview = new RecipeShoppingPreview
        {
            RecipeId = 7,
            RecipeTitle = "Smash Burger Taco",
            BaseServings = 4,
            TargetServings = 6,
            ServingsUnit = "portioner",
            PreviewStamp = "r-stamp-scaled",
            Items =
            [
                new RecipePreviewItemDto
                {
                    PreviewItemKey = "beef-1",
                    Item = new ShoppingListItem { Name = "nötfärs", Quantity = 600, Unit = "g" },
                    IsSelectedByDefault = true
                },
                new RecipePreviewItemDto
                {
                    PreviewItemKey = "tortilla-1",
                    Item = new ShoppingListItem { Name = "tortillabröd", Quantity = 12, Unit = "st" },
                    IsSelectedByDefault = true
                }
            ]
        };

        _httpHandler.MapGet("/api/v1/shopping-list/recipe-preview/7", () => recipePreview);

        int postCount = 0;
        _httpHandler.MapPost("/api/v1/shopping-list/recipe-import", _ =>
        {
            postCount++;
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK));
        });

        bool cancelled = false;
        var cut = RenderComponent<Phew.Client.Components.Recipes.RecipeShoppingProposal>(p => p
            .Add(x => x.IsVisible, true)
            .Add(x => x.RecipeId, 7)
            .Add(x => x.Servings, 6)
            .Add(x => x.OnCancel, () => cancelled = true));

        cut.WaitForAssertion(() =>
        {
            cut.HasComponent<Phew.Client.Components.Common.ShoppingProposalDialog>().Should().BeTrue();
            cut.Find("#shopping-proposal-title").TextContent.Trim().Should().Be("Inköpsförslag");
            cut.Find(".shopping-proposal-context-title").TextContent.Trim().Should().Be("Smash Burger Taco");
            cut.Markup.Should().Contain("Skalat för 6 portioner (grundrecept: 4 portioner)");
            cut.Find(".weekly-preview-summary-counts").TextContent.Should().Contain("2 varor att lägga till");
            cut.Find(".weekly-preview-confirm-btn").TextContent.Should().Contain("Lägg till i inköpslistan (2)");
            cut.Find(".weekly-preview-deselect-all-btn").TextContent.Trim().Should().Be("Avmarkera alla");
            cut.FindAll(".weekly-preview-select-all-btn").Should().BeEmpty();

            var hintIdx = cut.Markup.IndexOf("weekly-preview-selection-hint", StringComparison.Ordinal);
            var barIdx = cut.Markup.IndexOf("weekly-preview-summary-bar", StringComparison.Ordinal);
            var listIdx = cut.Markup.IndexOf("weekly-preview-pending-list", StringComparison.Ordinal);
            hintIdx.Should().BeLessThan(barIdx);
            barIdx.Should().BeLessThan(listIdx);
        });

        // Deselect all -> count 0, confirm disabled, contextual button switches to "Markera alla"
        cut.Find(".weekly-preview-deselect-all-btn").Click();
        cut.WaitForAssertion(() =>
        {
            cut.Find(".weekly-preview-confirm-btn").TextContent.Should().Contain("Lägg till i inköpslistan (0)");
            cut.Find(".weekly-preview-confirm-btn").HasAttribute("disabled").Should().BeTrue();
            cut.FindAll(".weekly-preview-deselect-all-btn").Should().BeEmpty();
            cut.Find(".weekly-preview-select-all-btn").TextContent.Trim().Should().Be("Markera alla");
        });

        // Select all -> count 2, contextual button switches back to "Avmarkera alla"
        cut.Find(".weekly-preview-select-all-btn").Click();
        cut.WaitForAssertion(() =>
        {
            cut.Find(".weekly-preview-confirm-btn").TextContent.Should().Contain("Lägg till i inköpslistan (2)");
            cut.Find(".weekly-preview-confirm-btn").HasAttribute("disabled").Should().BeFalse();
            cut.Find(".weekly-preview-deselect-all-btn").TextContent.Trim().Should().Be("Avmarkera alla");
        });

        // Toggle single item checkbox off -> count 1
        cut.Find("[data-preview-key='tortilla-1'] .weekly-preview-checkbox").Change(false);
        cut.WaitForAssertion(() =>
        {
            cut.Find(".weekly-preview-confirm-btn").TextContent.Should().Contain("Lägg till i inköpslistan (1)");
        });

        // Cancel does not post
        cut.Find(".weekly-preview-cancel-btn").Click();
        cancelled.Should().BeTrue();
        postCount.Should().Be(0);
    }

    [Fact]
    public void WeeklyMenuShoppingProposal_PreservesUnitConflictWarningAndAggregation()
    {
        var weekStart = new DateOnly(2026, 12, 14);
        var previewDto = new Phew.Core.Models.WeeklyMenuShoppingPreview
        {
            CalendarWeek = CalendarWeek.FromDate(weekStart),
            WeeklyMenuId = 20,
            HasSavedMenu = true,
            Status = WeeklyMenuStatus.Confirmed,
            PreviewStamp = "stamp-warn",
            PlannedMeals =
            [
                new WeeklyMenuPlannedMealDto(0, "Måndag", weekStart, 1, "Soppa", 4, 4, "portioner", false, false)
            ],
            Items =
            [
                new WeeklyMenuPreviewItemDto
                {
                    PreviewItemKey = "cream-1",
                    Item = new ShoppingListItem { Name = "grädde", Quantity = 3, Unit = "dl" },
                    IsAlreadyAdded = false,
                    IsSelectedByDefault = true,
                    SourceDaysSummary = "Måndag",
                    ConflictWarning = "Olika enheter i veckomenyn och inköpslistan (dl vs st).",
                    SourceContributions = []
                }
            ]
        };

        _httpHandler.MapGet("/api/v1/shopping-list/weekly-menu-preview", () => previewDto);

        var cut = RenderComponent<Phew.Client.Components.WeeklyMenu.WeeklyMenuShoppingProposal>(p => p
            .Add(x => x.IsVisible, true)
            .Add(x => x.InitialWeekDate, weekStart)
            .Add(x => x.ReferenceToday, weekStart));

        cut.WaitForAssertion(() =>
        {
            cut.Find(".weekly-shopping-preview-subtitle").TextContent.Should().Contain("Vecka 51, 2026");
            cut.Find(".weekly-shopping-preview-subtitle").TextContent.Should().Contain("14–20 december");
        });

        cut.Find(".weekly-preview-qty-mode-with").Click();
        cut.WaitForAssertion(() =>
        {
            cut.Find(".weekly-preview-warning-btn").Click();
            cut.Find(".detail-warning").TextContent.Should().Contain("Olika enheter");
        });
    }

    [Fact]
    public void WeeklyMenuPage_ToolbarAction_UsesInkopforslagLabel_AndOpensSharedDialog()
    {
        var weekStart = CalendarWeek.FromDate(DateOnly.FromDateTime(DateTime.Today)).WeekStartDate;
        _httpHandler.MapGet("/api/v1/shopping-list/weekly-menu-preview", () => new Phew.Core.Models.WeeklyMenuShoppingPreview
        {
            CalendarWeek = CalendarWeek.FromDate(weekStart),
            WeeklyMenuId = 5,
            HasSavedMenu = true,
            Status = WeeklyMenuStatus.Confirmed,
            PreviewStamp = "stamp-page",
            PlannedMeals = [],
            Items = []
        });

        var cut = RenderComponent<Phew.Client.Pages.WeeklyMenuPage>();
        cut.WaitForAssertion(() =>
        {
            var btn = cut.Find(".create-shopping-list-btn");
            btn.TextContent.Trim().Should().Be("Inköpsförslag");
            btn.HasAttribute("disabled").Should().BeFalse();
        });

        cut.Find(".create-shopping-list-btn").Click();
        cut.WaitForAssertion(() =>
        {
            cut.HasComponent<Phew.Client.Components.Common.ShoppingProposalDialog>().Should().BeTrue();
            cut.Find("#shopping-proposal-title").TextContent.Trim().Should().Be("Inköpsförslag");
        });
    }

    [Fact]
    public void ContextualFeedback_SupportsAllSeverities_WithoutRegressions()
    {
        var state = new Phew.Client.Components.Common.FeedbackState();
        var cut = RenderComponent<Phew.Client.Components.Common.ContextualFeedback>(p => p.Add(x => x.State, state));

        state.ShowSuccess("Sparat");
        cut.Render();
        cut.Find(".rb-feedback-success").GetAttribute("role").Should().Be("status");

        state.ShowInfo("5 av 7 planerade", "Delvis planerad");
        cut.Render();
        cut.Find(".rb-feedback-info").GetAttribute("role").Should().Be("status");

        state.ShowWarning("Varning");
        cut.Render();
        cut.Find(".rb-feedback-warning").GetAttribute("role").Should().Be("status");

        state.ShowError("Fel");
        cut.Render();
        cut.Find(".rb-feedback-error").GetAttribute("role").Should().Be("alert");
    }

    [Fact]
    public void SettingsPage_RendersThemePreviews_FamilyMembers_AndPushCard()
    {
        JSInterop.Setup<CalendarPushSettingsCard.PushEnvironmentState>("phewPush.getEnvironmentState")
            .SetResult(new CalendarPushSettingsCard.PushEnvironmentState
            {
                IsSupported = true,
                Permission = "default"
            });

        var cut = RenderComponent<SettingsPage>();
        cut.WaitForAssertion(() =>
        {
            cut.Find("#settings-theme-light-btn").Should().NotBeNull();
            cut.Find("#settings-theme-dark-btn").Should().NotBeNull();
            cut.Find("#settings-theme-system-btn").Should().NotBeNull();
            cut.Markup.Should().Contain("Anna");
            cut.Markup.Should().Contain("Erik");
            cut.Find(".settings-notifications-card h2").TextContent.Should().Be("Notiser");
            cut.Find(".calendar-push-info-title").TextContent.Trim().Should().Be("Kalenderpåminnelser");
            cut.Find(".calendar-push-status-badge").TextContent.Should().Be("Avstängd");
            cut.Find(".calendar-push-enable-btn").TextContent.Trim().Should().Be("Aktivera påminnelser");
            cut.Markup.Should().Contain("Om PHEW!");
        });
    }

    [Fact]
    public void SettingsPage_OnlyExpandsOneMember_AndPreviewsDraftColor()
    {
        var cut = RenderComponent<SettingsPage>();
        cut.WaitForElement("#settings-member-edit-btn-2").Click();
        cut.Find("#settings-member-edit-btn-1").Click();
        cut.FindAll(".settings-member-editor").Should().ContainSingle();
        cut.Find("#settings-member-edit-btn-1").GetAttribute("aria-expanded").Should().Be("true");
        cut.Find(".settings-editor-save-btn").HasAttribute("disabled").Should().BeTrue();

        cut.Find(".settings-member-editor .category-color-palette > :last-child input[type=color]")
            .GetAttribute("value").Should().BeEquivalentTo(FamilyMemberColorPalette.Options[0].Hex);
        cut.FindAll(".settings-member-edit-form .category-inline-actions button")
            .Select(button => button.TextContent.Trim()).Should().Equal("Spara", "Avbryt");
        cut.FindAll(".settings-member-editor .category-color-swatch-circle")
            .Select(swatch => swatch.GetAttribute("style"))
            .Should().Equal(FamilyMemberColorPalette.Options.Select(color => $"background-color: {color.Hex};"));
        cut.FindAll("[data-color-option]").Select(b => b.GetAttribute("aria-label"))
            .Should().Equal(FamilyMemberColorPalette.Options.Select(o => o.SwedishName));
        cut.Find("[data-color-option='indigo']").Click();
        cut.Find(".settings-selected-color").TextContent.Should().Be("Vald färg: Indigo");
        cut.FindAll("[data-color-option][aria-pressed='true']").Should().ContainSingle()
            .Which.GetAttribute("data-color-option").Should().Be("indigo");
        cut.Find(".is-editing .family-member-color-dot").GetAttribute("data-color-key")
            .Should().Be(FamilyMemberColorPalette.DefaultKey);
        cut.Find(".settings-editor-save-btn").HasAttribute("disabled").Should().BeFalse();
        cut.Find(".settings-member-edit-input").Input(" ");
        cut.Find(".settings-editor-save-btn").HasAttribute("disabled").Should().BeTrue();
    }

    [Fact]
    public void SettingsPage_CustomMemberColor_CanBeEditedSavedReopenedAndCancelled()
    {
        var member = new FamilyMemberSummaryDto { Id = 1, Name = "Anna", ColorKey = "#000000", IsActive = true };
        _httpHandler.MapGet("/api/v1/family-members", () => new[] { member });
        UpdateFamilyMemberRequest? saved = null;
        _httpHandler.MapPut("/api/v1/family-members/1", async request =>
        {
            saved = await request.Content!.ReadFromJsonAsync<UpdateFamilyMemberRequest>();
            member.ColorKey = saved!.ColorKey;
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = JsonContent.Create(member) };
        });

        var cut = RenderComponent<SettingsPage>();
        cut.WaitForElement("#settings-member-edit-btn-1").Click();
        cut.Find(".category-color-custom-input").GetAttribute("value").Should().Be("#000000");
        cut.Find(".category-color-custom-wrap.selected .category-color-custom-swatch").InnerHtml.Should().Contain("#ffffff");
        cut.Find(".settings-editor-save-btn").HasAttribute("disabled").Should().BeTrue();
        cut.Find(".category-color-custom-input").Change("#ffffff");
        cut.Find(".category-color-custom-swatch").InnerHtml.Should().Contain("#000000");
        cut.Find(".settings-selected-color").TextContent.Should().Contain("#ffffff");
        cut.Find(".settings-member-edit-form").Submit();
        cut.WaitForAssertion(() => cut.Find(".family-member-color-dot").GetAttribute("style").Should().Contain("#ffffff"));
        saved!.ExpectedOriginalColorKey.Should().Be("#000000");
        saved.ColorKey.Should().Be("#ffffff");

        cut.Find("#settings-member-edit-btn-1").Click();
        cut.Find(".category-color-custom-input").GetAttribute("value").Should().Be("#ffffff");
        cut.Find("[data-color-option='indigo']").Click();
        cut.Find(".category-color-custom-wrap").ClassList.Should().NotContain("selected");
        cut.Find(".settings-editor-cancel-btn").Click();
        cut.Find(".family-member-color-dot").GetAttribute("style").Should().Contain("#ffffff");
    }

    [Theory]
    [InlineData(false, "default", "Stöds ej")]
    [InlineData(true, "denied", "Blockerad")]
    [InlineData(true, "granted", "Aktiverad")]
    public void SettingsPage_ShowsDeviceReminderStatus(bool supported, string permission, string status)
    {
        JSInterop.Setup<CalendarPushSettingsCard.PushEnvironmentState>("phewPush.getEnvironmentState")
            .SetResult(new CalendarPushSettingsCard.PushEnvironmentState
            {
                IsSupported = supported, Permission = permission
            });
        _httpHandler.MapGet("/api/v1/push/status", () => new PushStatusResponseDto { IsSubscribed = true });

        var cut = RenderComponent<SettingsPage>();
        cut.WaitForElement(".calendar-push-status-badge").TextContent.Should().Be(status);
        cut.FindAll(".calendar-push-disable-btn").Count.Should().Be(permission == "granted" ? 1 : 0);
    }

    [Fact]
    public void CalendarPushSettingsCard_WhenServerStatusCheckFails_ShowsUnknownStatusAndRetry_NotDisabled()
    {
        JSInterop.Setup<CalendarPushSettingsCard.PushEnvironmentState>("phewPush.getEnvironmentState")
            .SetResult(new CalendarPushSettingsCard.PushEnvironmentState
            {
                IsSupported = true,
                Permission = "granted",
                Endpoint = "https://fcm.googleapis.com/fcm/send/err-1",
                Preference = "false"
            });

        var shouldFail = true;
        _httpHandler.MapGet("/api/v1/push/status", () =>
        {
            if (shouldFail)
                throw new HttpRequestException("Server unavailable");

            return new PushStatusResponseDto { IsSubscribed = true, VapidPublicKey = "vapid-pub" };
        });

        var cut = RenderComponent<CalendarPushSettingsCard>();
        cut.WaitForElement(".calendar-push-retry-btn");
        cut.Find(".calendar-push-status-badge").TextContent.Should().Be("Okänd status");
        cut.Find(".calendar-push-status-badge").TextContent.Should().NotBe("Avstängd");

        shouldFail = false;
        cut.Find(".calendar-push-retry-btn").Click();
        cut.WaitForAssertion(() =>
        {
            cut.Find(".calendar-push-status-badge").TextContent.Should().Be("Aktiverad");
        });
    }

    [Fact]
    public void CalendarPushSettingsCard_WhenConnectivityRestored_RefreshesStatusAndShowsActive()
    {
        var connectivity = Services.GetRequiredService<ConnectivityService>();
        connectivity.UpdateBrowserOnline(false);

        JSInterop.Setup<CalendarPushSettingsCard.PushEnvironmentState>("phewPush.getEnvironmentState")
            .SetResult(new CalendarPushSettingsCard.PushEnvironmentState
            {
                IsSupported = true,
                Permission = "granted",
                Endpoint = "https://fcm.googleapis.com/fcm/send/offline-1",
                Preference = "true"
            });
        JSInterop.Setup<CalendarPushSettingsCard.PushReconcileResult>("phewPush.reconcileSubscription")
            .SetResult(new CalendarPushSettingsCard.PushReconcileResult
            {
                Status = "reconciled",
                Endpoint = "https://fcm.googleapis.com/fcm/send/offline-1"
            });
        _httpHandler.MapGet("/api/v1/push/status", () => new PushStatusResponseDto
        {
            IsSubscribed = true,
            VapidPublicKey = "vapid-pub"
        });

        var cut = RenderComponent<CalendarPushSettingsCard>();
        cut.WaitForElement(".calendar-push-retry-btn");
        cut.Find(".calendar-push-status-badge").TextContent.Should().Be("Okänd status");

        connectivity.UpdateBrowserOnline(true);
        connectivity.UpdateServerReachable(true);
        cut.WaitForAssertion(() =>
        {
            cut.Find(".calendar-push-status-badge").TextContent.Should().Be("Aktiverad");
            cut.FindAll(".calendar-push-disable-btn").Should().ContainSingle();
        });
    }

    [Fact]
    public void CalendarPushSettingsCard_DistinguishesMissingSubscriptionAndUnsyncedServerState()
    {
        JSInterop.Setup<CalendarPushSettingsCard.PushEnvironmentState>("phewPush.getEnvironmentState")
            .SetResult(new CalendarPushSettingsCard.PushEnvironmentState
            {
                IsSupported = true,
                Permission = "granted",
                Endpoint = null,
                Preference = "true"
            });
        JSInterop.Setup<CalendarPushSettingsCard.PushReconcileResult>("phewPush.reconcileSubscription")
            .SetResult(new CalendarPushSettingsCard.PushReconcileResult
            {
                Status = "missing_subscription"
            });
        _httpHandler.MapGet("/api/v1/push/status", () => new PushStatusResponseDto
        {
            IsSubscribed = false,
            VapidPublicKey = "vapid-pub"
        });

        var cut = RenderComponent<CalendarPushSettingsCard>();
        cut.WaitForAssertion(() =>
        {
            cut.Find(".calendar-push-status-badge").TextContent.Should().Be("Avstängd");
            cut.Find(".calendar-push-info-desc").TextContent.Should().Contain("saknar en aktiv push-prenumeration");
        });

        JSInterop.Setup<CalendarPushSettingsCard.PushEnvironmentState>("phewPush.getEnvironmentState")
            .SetResult(new CalendarPushSettingsCard.PushEnvironmentState
            {
                IsSupported = true,
                Permission = "granted",
                Endpoint = "https://fcm.googleapis.com/fcm/send/unsynced-1",
                Preference = null
            });

        var cutUnsynced = RenderComponent<CalendarPushSettingsCard>();
        cutUnsynced.WaitForAssertion(() =>
        {
            cutUnsynced.Find(".calendar-push-status-badge").TextContent.Should().Be("Ej synkad");
            cutUnsynced.Find(".calendar-push-info-desc").TextContent.Should().Contain("inte är registrerad på servern");
        });
    }

    [Fact]
    public void FinancePage_OverflowMenuHasRecurringLink_AndShowsPendingRecurringBanner()
    {
        Services.AddScoped(sp => new FinanceClient(
            new HttpClient(_httpHandler) { BaseAddress = new Uri("http://localhost") },
            sp.GetRequiredService<IJSRuntime>(),
            sp.GetRequiredService<ConnectivityService>()));

        _httpHandler.MapGet("/api/v1/finance/overview", () => new FinanceOverviewDto
        {
            Year = 2026,
            Month = 12,
            MonthTotalAmount = 9500m,
            MonthExpenseCount = 1,
            PendingRecurringCount = 2,
            Categories = new List<ExpenseCategoryDto>(),
            Expenses = new List<ExpenseDto>()
        });

        var cut = RenderComponent<FinancePage>();
        cut.WaitForElement("#finance-pending-recurring-banner")
            .TextContent.Should().Contain("2 återkommande utgifter väntar på bekräftelse");

        cut.Find("#finance-more-menu-btn").Click();
        cut.Find("#finance-more-recurring-link").GetAttribute("href").Should().Be("/finances/recurring");
    }

    [Fact]
    public void FinanceRecurringPage_RendersSummaryPendingAndRules_AndOpensModals()
    {
        Services.AddScoped(sp => new FinanceClient(
            new HttpClient(_httpHandler) { BaseAddress = new Uri("http://localhost") },
            sp.GetRequiredService<IJSRuntime>(),
            sp.GetRequiredService<ConnectivityService>()));

        _httpHandler.MapGet("/api/v1/finance/recurring", () => new RecurringOverviewDto
        {
            EstimatedMonthlyTotal = 10700m,
            ActiveRuleCount = 2,
            PendingCount = 1,
            Categories = new List<ExpenseCategoryDto>
            {
                new() { Id = 1, Key = "housing", Name = "Boende", IconKey = "home", ColorHex = "#3b82f6" }
            },
            PendingOccurrences = new List<RecurringExpenseOccurrenceDto>
            {
                new()
                {
                    Id = 10,
                    RecurringRuleId = 2,
                    RuleName = "Elräkning",
                    ScheduledDate = new DateOnly(2026, 12, 19),
                    ExpectedAmount = 1200m,
                    CategoryId = 1,
                    CategoryName = "Boende",
                    MerchantName = "Vattenfall"
                }
            },
            Rules = new List<RecurringExpenseRuleDto>
            {
                new()
                {
                    Id = 1,
                    Name = "Bolån",
                    ExpectedAmount = 9500m,
                    CategoryId = 1,
                    CategoryName = "Boende",
                    Frequency = RecurrenceFrequency.Monthly,
                    Interval = 1,
                    Status = RecurringExpenseStatus.Active,
                    GenerationMode = RecurringGenerationMode.Automatic,
                    NextOccurrenceDate = new DateOnly(2027, 1, 1)
                }
            }
        });

        var cut = RenderComponent<FinanceRecurringPage>();
        cut.WaitForElement("#recurring-monthly-total");
        cut.Find("#recurring-active-count").TextContent.Should().Be("2");
        cut.Find("[data-pending-occurrence-id='10']").TextContent.Should().Contain("Elräkning");
        cut.Find("[data-recurring-rule-id='1']").TextContent.Should().Contain("Bolån");

        cut.Find("[data-pending-occurrence-id='10'] button").Click();
        cut.WaitForElement("#recurring-confirm-dialog").TextContent.Should().Contain("Bekräfta utgift");
    }

    [Fact]
    public void FinancePage_OverflowMenuHasAnalyticsLink_AndFinanceAnalyticsPageRendersChartsAndLinks()
    {
        Services.AddScoped(sp => new FinanceClient(
            new HttpClient(_httpHandler) { BaseAddress = new Uri("http://localhost") },
            sp.GetRequiredService<IJSRuntime>(),
            sp.GetRequiredService<ConnectivityService>()));

        _httpHandler.MapGet("/api/v1/finance/overview", () => new FinanceOverviewDto
        {
            Year = 2026,
            Month = 12,
            Categories = new List<ExpenseCategoryDto>(),
            Expenses = new List<ExpenseDto>()
        });

        var financeCut = RenderComponent<FinancePage>();
        financeCut.WaitForElement("#finance-more-menu-btn").Click();
        financeCut.Find("#finance-more-analytics-link").GetAttribute("href").Should().Be("/finances/analytics");

        _httpHandler.MapGet("/api/v1/finance/analytics", () => new FinanceAnalyticsDto
        {
            PeriodPreset = AnalyticsPeriodPreset.Last6Months,
            PeriodStart = new DateOnly(2026, 7, 1),
            PeriodEnd = new DateOnly(2026, 12, 31),
            PeriodLabel = "2026-07-01 – 2026-12-31",
            MonthCount = 6,
            TotalAmount = 10000m,
            ExpenseCount = 2,
            AverageMonthlyAmount = 1666.67m,
            RecurringAmount = 9500m,
            RecurringCount = 1,
            RecurringSharePercent = 95m,
            VariableAmount = 500m,
            VariableCount = 1,
            VariableSharePercent = 5m,
            MonthlyRecurringBaseline = 9500m,
            MonthlyTrend = new List<MonthlySpendingPointDto>
            {
                new() { Year = 2026, Month = 12, Label = "Dec 2026", TotalAmount = 10000m, RecurringAmount = 9500m, VariableAmount = 500m, ExpenseCount = 2 }
            },
            CategoriesBreakdown = new List<CategoryAnalyticsDto>
            {
                new() { CategoryId = 1, CategoryName = "Boende", TotalAmount = 9500m, ExpenseCount = 1, SharePercent = 95m }
            },
            MerchantsBreakdown = new List<MerchantAnalyticsDto>
            {
                new() { MerchantName = "Swedbank", TotalAmount = 9500m, ExpenseCount = 1, SharePercent = 95m }
            },
            Insights = new List<AnalyticsInsightDto>
            {
                new() { Key = "rec", Title = "Återkommande", Description = "Återkommande utgifter står för 95%.", Direction = "neutral" }
            }
        });

        var analyticsCut = RenderComponent<FinanceAnalyticsPage>();
        analyticsCut.WaitForElement("#analytics-total-amount");
        analyticsCut.Find("#analytics-recurring-total").TextContent.Should().Contain("9\u00A0500");
        analyticsCut.Find("[data-analytics-category-id='1'] a").GetAttribute("href")
            .Should().Be("/finances?from=2026-07-01&to=2026-12-31&categoryId=1");
        analyticsCut.Find("[data-analytics-merchant='Swedbank'] a").GetAttribute("href")
            .Should().Be("/finances?from=2026-07-01&to=2026-12-31&merchant=Swedbank");
    }

    [Fact]
    public void FinancePage_ShowsBudgetProgressBar_AndFinanceBudgetsPageRendersBudgetsAndModal()
    {
        Services.AddScoped(sp => new FinanceClient(
            new HttpClient(_httpHandler) { BaseAddress = new Uri("http://localhost") },
            sp.GetRequiredService<IJSRuntime>(),
            sp.GetRequiredService<ConnectivityService>()));

        _httpHandler.MapGet("/api/v1/finance/overview", () => new FinanceOverviewDto
        {
            Year = 2026,
            Month = 12,
            MonthTotalAmount = 6000m,
            MonthExpenseCount = 2,
            OverallBudget = new BudgetProgressDto
            {
                BudgetId = 1,
                BudgetAmount = 15000m,
                ActualAmount = 6000m,
                RemainingAmount = 9000m,
                UsedPercent = 40m,
                HealthState = BudgetHealthState.WithinBudget
            },
            Categories = new List<ExpenseCategoryDto>(),
            Expenses = new List<ExpenseDto>()
        });

        var financeCut = RenderComponent<FinancePage>();
        financeCut.WaitForElement("#finance-dashboard-budget-bar").TextContent.Should().Contain("40%");
        financeCut.Find("#finance-more-menu-btn").Click();
        financeCut.Find("#finance-more-budgets-link").GetAttribute("href").Should().Be("/finances/budgets");

        _httpHandler.MapGet("/api/v1/finance/budgets", () => new BudgetOverviewDto
        {
            Year = 2026,
            Month = 12,
            PeriodLabel = "December 2026",
            TotalRegisteredSpending = 6000m,
            OverallBudget = new BudgetProgressDto
            {
                BudgetId = 1,
                BudgetAmount = 15000m,
                ActualAmount = 6000m,
                RemainingAmount = 9000m,
                UsedPercent = 40m,
                HealthState = BudgetHealthState.WithinBudget,
                IsActive = true
            },
            CategoryBudgets = new List<BudgetProgressDto>
            {
                new()
                {
                    BudgetId = 2,
                    CategoryId = 1,
                    CategoryName = "Mat & livsmedel",
                    BudgetAmount = 7000m,
                    ActualAmount = 6000m,
                    RemainingAmount = 1000m,
                    UsedPercent = 85.7m,
                    HealthState = BudgetHealthState.ApproachingLimit,
                    IsActive = true
                }
            },
            AvailableCategories = new List<ExpenseCategoryDto>
            {
                new() { Id = 2, Key = "transport", Name = "Transport" }
            }
        });

        var budgetCut = RenderComponent<FinanceBudgetsPage>();
        budgetCut.WaitForElement("#budget-overall-state").TextContent.Should().Contain("Inom budget");
        budgetCut.Find("[data-budget-category-id='1']").TextContent.Should().Contain("Nära gränsen");

        budgetCut.Find("#finance-budget-new-btn").Click();
        budgetCut.WaitForElement("#finance-budget-dialog").TextContent.Should().Contain("Ny kategoribudget");
    }

    [Fact]
    public void BackupPage_RequiresConfirmDialog_BeforeDestructiveRestore()
    {
        var cut = RenderComponent<BackupPage>();
        cut.WaitForAssertion(() => cut.Find("[data-backup-id='20261217-020000-test01']").Should().NotBeNull());

        cut.Markup.Should().Contain("Dagliga säkerhetskopior");
        cut.Markup.Should().Contain("Veckovisa säkerhetskopior");
        cut.Markup.Should().Contain("Månatliga säkerhetskopior");
        cut.Markup.Should().Contain("Lokal lagring");
        cut.Markup.Should().Contain("Extern lagring");
        cut.Markup.Should().Contain("Lokal + extern");
        cut.Markup.Should().NotContain("Båda");

        // Selecting a restore point and clicking restore opens the confirmation dialog
        cut.Find("[data-backup-id='20261217-020000-test01']").Click();
        cut.Find("[data-testid='open-restore-confirm-btn']").Click();
        cut.Find("[data-testid='restore-confirm-dialog']").TextContent
            .Should().Contain("Återställ säkerhetskopia?");
    }

    [Fact]
    public void HouseholdFinancesPocPage_RendersCameraGallery_PsmOptions_AndEditableFields()
    {
        var cut = RenderComponent<HouseholdFinancesPocPage>();
        cut.Markup.Should().Contain("EXPERIMENTELL POC");
        cut.Find("#poc-camera-input").Should().NotBeNull();
        cut.Find("#poc-gallery-input").Should().NotBeNull();
        cut.Find("#poc-psm-select").Should().NotBeNull();
        cut.Find("#poc-preprocess-select").Should().NotBeNull();
        cut.Find("#poc-store-input").Should().NotBeNull();
        cut.Find("#poc-total-input").Should().NotBeNull();
    }

    [Fact]
    public void TodoPage_DisplaysConflictBanner_AndPreservedRejectedOperations()
    {
        JSInterop.Setup<TodoWasmStateDto>("phewTodoWasm.init", _ => true)
            .SetResult(new TodoWasmStateDto
            {
                HasSnapshot = true,
                HasConflict = true,
                ConflictMessage = "Listorna återställdes från säkerhetskopia.",
                Conflicts = new()
                {
                    new TodoConflictReviewDto
                    {
                        ReviewId = "rev_1",
                        OpType = "add_item",
                        TodoListId = 1,
                        Title = "Handla mjölk",
                        StatusCode = 409,
                        Message = "Säkerhetskopia återställd."
                    }
                },
                Lists = new() { new TodoListDto { Id = 1, Name = "Hemma" } }
            });

        var cut = RenderComponent<TodoPage>();
        cut.WaitForAssertion(() =>
        {
            var banner = cut.Find("#todo-conflict-banner");
            banner.TextContent.Should().Contain("Ändringar att granska i Att göra");
            banner.TextContent.Should().Contain("Handla mjölk");
            banner.TextContent.Should().Contain("Säkerhetskopia återställd.");
            banner.TextContent.Should().Contain("Försök igen");
            banner.TextContent.Should().Contain("OK, stäng");
        });
    }

    [Fact]
    public async Task CalendarAndMenuClient_PreservesRejectedOfflineEvent_AndFlushesSubsequentValidEvents()
    {
        var persistentStore = new Dictionary<string, string>(StringComparer.Ordinal);
        var jsStub = new InMemoryTier2JsRuntime(persistentStore);
        var rejectInvalid = true;
        var createdTitles = new List<string>();

        var handler = new DelegateHttpMessageHandler(async req =>
        {
            if (req.Method == HttpMethod.Post && req.RequestUri?.AbsolutePath == "/api/v1/calendar/events")
            {
                var input = await req.Content!.ReadFromJsonAsync<CalendarEventInput>();
                if (rejectInvalid && input!.Title == "Ogiltig händelse")
                {
                    return new HttpResponseMessage(HttpStatusCode.BadRequest)
                    {
                        Content = JsonContent.Create(new { error = "Sluttid måste vara efter starttid." })
                    };
                }

                createdTitles.Add(input!.Title);
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = JsonContent.Create(new { id = createdTitles.Count })
                };
            }

            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("{}", System.Text.Encoding.UTF8, "application/json")
            };
        });

        var client1 = new CalendarAndMenuClient(new HttpClient(handler) { BaseAddress = new Uri("http://localhost/") }, jsStub);
        await client1.QueueOfflineSingleEventAsync(new CalendarEventInput
        {
            Title = "Ogiltig händelse",
            StartDate = new DateOnly(2026, 12, 15),
            IsAllDay = false
        });
        await client1.QueueOfflineSingleEventAsync(new CalendarEventInput
        {
            Title = "Giltig händelse",
            StartDate = new DateOnly(2026, 12, 16),
            IsAllDay = true
        });

        var flushed = await client1.FlushPendingSingleEventsAsync();
        flushed.Should().Be(1, "Subsequent valid event must flush even when an earlier event returns 400");
        createdTitles.Should().ContainSingle().Which.Should().Be("Giltig händelse");
        (await client1.GetPendingSingleEventsAsync()).Should().BeEmpty();

        // Verify persistence across a fresh client instance (simulating reload)
        var client2 = new CalendarAndMenuClient(new HttpClient(handler) { BaseAddress = new Uri("http://localhost/") }, jsStub);
        var rejected = await client2.GetRejectedSingleEventsAsync();
        rejected.Should().ContainSingle();
        rejected[0].Input.Title.Should().Be("Ogiltig händelse");
        rejected[0].StatusCode.Should().Be(400);
        rejected[0].Reason.Should().Be("Sluttid måste vara efter starttid.");

        // Retry once server accepts it
        rejectInvalid = false;
        var retried = await client2.RetryRejectedSingleEventAsync(rejected[0].OpId);
        retried.Should().Be(1);
        (await client2.GetRejectedSingleEventsAsync()).Should().BeEmpty();
        createdTitles.Should().Contain("Ogiltig händelse");
    }

    [Fact]
    public void RecipePickerModal_RendersClearText_AndAccessibleListGrid()
    {
        var recipes = new List<RecipePickerItemDto>
        {
            new() { Id = 10, Title = "Korvstroganoff", Servings = 4, ServingsUnit = "port" }
        };
        var cut = RenderComponent<RecipePickerModal>(p => p
            .Add(x => x.IsVisible, true)
            .Add(x => x.Recipes, recipes)
            .Add(x => x.SelectedRecipeId, 10)
            .Add(x => x.AllowClear, true)
            .Add(x => x.ClearText, "Ingen middag"));

        cut.Find("ul.recipe-picker-grid").Should().NotBeNull();
        cut.Find(".recipe-picker-clear").TextContent.Should().Contain("Ingen middag");
        cut.Find(".recipe-picker-card-selected").TextContent.Should().Contain("Planerad");
        cut.Markup.Should().NotContain("Valt");
    }

    [Fact]
    public void RecipePickerModal_DisplaysTargetDateSubtitle_WithYearWhenDifferent()
    {
        var recipes = new List<RecipePickerItemDto>
        {
            new() { Id = 1, Title = "Lasagne", Servings = 4, ServingsUnit = "portioner" }
        };

        var sameYearCut = RenderComponent<RecipePickerModal>(p => p
            .Add(x => x.IsVisible, true)
            .Add(x => x.Title, "Välj middag")
            .Add(x => x.TargetDate, new DateOnly(2026, 12, 7))
            .Add(x => x.ReferenceDate, new DateOnly(2026, 12, 7))
            .Add(x => x.Recipes, recipes));

        sameYearCut.Find(".recipe-picker-title").TextContent.Should().Be("Välj middag");
        sameYearCut.Find(".recipe-picker-subtitle").TextContent.Should().Be("Måndag 7 december");

        var nextYearCut = RenderComponent<RecipePickerModal>(p => p
            .Add(x => x.IsVisible, true)
            .Add(x => x.Title, "Välj middag")
            .Add(x => x.TargetDate, new DateOnly(2027, 1, 4))
            .Add(x => x.ReferenceDate, new DateOnly(2026, 12, 30))
            .Add(x => x.Recipes, recipes));

        nextYearCut.Find(".recipe-picker-subtitle").TextContent.Should().Be("Måndag 4 januari 2027");
    }

    [Fact]
    public void RecipePickerModal_SupportsSearchByTitleIngredientAndCategory_AndFavoritesAndCategoryDisclosure()
    {
        var catEveryday = new CategoryDto { Id = 1, Name = "Vardagsmat", ColorHex = "#397b4d" };
        var catPasta = new CategoryDto { Id = 2, Name = "Pasta", ColorHex = "#e07a5f" };
        var recipes = new List<RecipePickerItemDto>
        {
            new()
            {
                Id = 1,
                Title = "Kycklinggryta",
                TotalMinutes = 45,
                Servings = 4,
                ServingsUnit = "portioner",
                IsFavorite = true,
                RatingSummary = new RecipeRatingSummary(3.8, 4),
                Categories = [catEveryday],
                IngredientNames = ["Kycklingfilé", "Curry"]
            },
            new()
            {
                Id = 2,
                Title = "Snabb carbonara",
                TotalMinutes = null,
                Servings = 2,
                ServingsUnit = "portioner",
                IsFavorite = false,
                RatingSummary = RecipeRatingSummary.Empty,
                Categories = [catPasta],
                IngredientNames = ["Spaghetti", "Bacon"]
            }
        };

        var cut = RenderComponent<RecipePickerModal>(p => p
            .Add(x => x.IsVisible, true)
            .Add(x => x.Recipes, recipes)
            .Add(x => x.Categories, [catEveryday, catPasta]));

        // Collapsed by default, simplified summary "Alla kategorier" (no prefix/dot), 2 recept, reserved Favorites check slot
        cut.FindAll(".recipe-picker-categories").Should().BeEmpty();
        var catToggle = cut.Find(".recipe-picker-category-toggle");
        catToggle.GetAttribute("aria-expanded").Should().Be("false");
        catToggle.GetAttribute("aria-label").Should().Be("Kategorier: Alla kategorier");
        cut.FindAll(".recipe-picker-category-label").Should().BeEmpty();
        cut.FindAll(".recipe-picker-category-sep").Should().BeEmpty();
        cut.FindAll(".recipe-picker-category-toggle .category-dot").Should().BeEmpty();
        cut.Find(".recipe-picker-category-summary").TextContent.Should().Be("Alla kategorier");
        cut.Find(".recipe-picker-count").TextContent.Should().Be("2 recept");

        var favBtn = cut.Find(".recipe-picker-favorites");
        favBtn.GetAttribute("aria-pressed").Should().Be("false");
        var favCheck = cut.Find(".recipe-picker-favorites-check");
        favCheck.GetAttribute("aria-hidden").Should().Be("true");
        favCheck.ClassList.Should().NotContain("is-visible");

        // Card hierarchy: duration & rating (is-rated vs is-unrated), no category rows
        var cards = cut.FindAll(".recipe-picker-card").ToList();
        cards.Count.Should().Be(2);
        cards[0].TextContent.Should().Contain("45 min");
        cards[0].TextContent.Should().Contain("3,8");
        cards[0].TextContent.Should().Contain("(4)");
        cards[0].TextContent.Should().Contain("4 portioner");
        cards[0].QuerySelector(".recipe-picker-card-rating.is-rated").Should().NotBeNull();
        cards[1].TextContent.Should().Contain("Inga betyg");
        cards[1].TextContent.Should().Contain("2 portioner");
        cards[1].QuerySelector(".recipe-picker-card-rating.is-unrated").Should().NotBeNull();
        cut.FindAll(".recipe-picker-card-cats").Should().BeEmpty();

        // Expand categories, select Pasta, verify summary + category dot and count, panel stays open
        cut.Find(".recipe-picker-category-toggle").Click();
        cut.Find(".recipe-picker-category-toggle").GetAttribute("aria-expanded").Should().Be("true");
        cut.FindAll(".recipe-picker-categories .day-category-option").First(b => b.TextContent.Contains("Pasta")).Click();
        cut.Find(".recipe-picker-category-summary").TextContent.Should().Be("Pasta");
        cut.Find(".recipe-picker-category-toggle").GetAttribute("aria-label").Should().Be("Kategorier: Pasta");
        cut.FindAll(".recipe-picker-category-toggle .category-dot").Count.Should().Be(1);
        cut.Find(".recipe-picker-count").TextContent.Should().Be("1 recept");
        cut.FindAll(".recipe-picker-categories").Should().NotBeEmpty();

        // Collapse categories while active filter & dot stay visible in summary
        cut.Find(".recipe-picker-category-toggle").Click();
        cut.FindAll(".recipe-picker-categories").Should().BeEmpty();
        cut.Find(".recipe-picker-category-summary").TextContent.Should().Be("Pasta");
        cut.FindAll(".recipe-picker-category-toggle .category-dot").Count.Should().Be(1);

        // Combined filter (Pasta + Favoriter -> 0 results: no redundant "0 recept" counter, combined empty state shown)
        cut.Find(".recipe-picker-favorites").Click();
        cut.Find(".recipe-picker-favorites").GetAttribute("aria-pressed").Should().Be("true");
        cut.Find(".recipe-picker-favorites-check").ClassList.Should().Contain("is-visible");
        cut.FindAll(".recipe-picker-count").Should().BeEmpty();
        cut.Find(".recipe-picker-empty-title").TextContent.Should().Be("Inga recept matchar ditt urval");
        cut.Find(".recipe-picker-reset").TextContent.Should().Be("Rensa sökning och filter");
        cut.Find(".recipe-picker-reset").Click();
        cut.Find(".recipe-picker-count").TextContent.Should().Be("2 recept");

        // Search by ingredient ("Curry")
        var search = cut.Find("input.recipe-picker-search");
        search.GetAttribute("placeholder").Should().Be("Sök recept…");
        search.Input("Curry");
        cut.Find(".recipe-picker-count").TextContent.Should().Be("1 recept");
        cut.Find(".recipe-picker-card-title").TextContent.Should().Be("Kycklinggryta");

        // Clear search button
        cut.Find(".recipe-picker-search-clear").Click();
        cut.Find(".recipe-picker-count").TextContent.Should().Be("2 recept");

        // Search by category name ("Pasta")
        cut.Find("input.recipe-picker-search").Input("Pasta");
        cut.Find(".recipe-picker-count").TextContent.Should().Be("1 recept");
        cut.Find(".recipe-picker-card-title").TextContent.Should().Be("Snabb carbonara");
    }

    [Fact]
    public void RecipePickerModal_ShowsContextAwareEmptyStates_AndFooterActions()
    {
        var cat = new CategoryDto { Id = 1, Name = "Fisk", ColorHex = "#2b6cb0" };
        var recipes = new List<RecipePickerItemDto>
        {
            new() { Id = 1, Title = "Korvstroganoff", Servings = 4, ServingsUnit = "portioner", IsFavorite = false }
        };

        var cut = RenderComponent<RecipePickerModal>(p => p
            .Add(x => x.IsVisible, true)
            .Add(x => x.Recipes, recipes)
            .Add(x => x.Categories, [cat])
            .Add(x => x.SelectedRecipeId, (int?)null)
            .Add(x => x.AllowClear, true));

        // Empty target day hides Ingen middag and Planerad badge
        cut.FindAll(".recipe-picker-clear").Should().BeEmpty();
        cut.FindAll(".recipe-picker-card-selected").Should().BeEmpty();
        cut.Find(".recipe-picker-cancel").TextContent.Trim().Should().Be("Avbryt");

        // Search-only empty state
        cut.Find("input.recipe-picker-search").Input("Tacos");
        cut.Find(".recipe-picker-empty-title").TextContent.Should().Be("Inga recept hittades");
        cut.Find(".recipe-picker-reset").TextContent.Should().Be("Rensa sökning");
        cut.Find(".recipe-picker-reset").Click();
        cut.Find(".recipe-picker-count").TextContent.Should().Be("1 recept");

        // Favorites-only empty state
        cut.Find(".recipe-picker-favorites").Click();
        cut.Find(".recipe-picker-empty-title").TextContent.Should().Be("Inga matchande favoriter");
        cut.Find(".recipe-picker-reset").TextContent.Should().Be("Visa alla recept");
        cut.Find(".recipe-picker-reset").Click();
        cut.Find(".recipe-picker-count").TextContent.Should().Be("1 recept");

        // Category-only empty state
        cut.Find(".recipe-picker-category-toggle").Click();
        cut.FindAll(".recipe-picker-categories .day-category-option").First(b => b.TextContent.Contains("Fisk")).Click();
        cut.Find(".recipe-picker-empty-title").TextContent.Should().Be("Inga recept i det här urvalet");
        cut.Find(".recipe-picker-reset").TextContent.Should().Be("Rensa filter");
        cut.Find(".recipe-picker-reset").Click();
        cut.Find(".recipe-picker-count").TextContent.Should().Be("1 recept");

        // Empty recipe collection
        var emptyCut = RenderComponent<RecipePickerModal>(p => p
            .Add(x => x.IsVisible, true)
            .Add(x => x.Recipes, new List<RecipePickerItemDto>()));
        emptyCut.Find(".recipe-picker-empty-title").TextContent.Should().Be("Det finns inga sparade recept ännu.");
        emptyCut.FindAll(".recipe-picker-reset").Should().BeEmpty();
    }

    [Fact]
    public void RecipePickerModal_SelectionClearAndCancelCallbacks_WorkWithoutUnintendedMutation()
    {
        var recipes = new List<RecipePickerItemDto>
        {
            new() { Id = 10, Title = "Lasagne", Servings = 4, ServingsUnit = "portioner" },
            new() { Id = 11, Title = "Pasta", Servings = 4, ServingsUnit = "portioner" }
        };
        RecipePickerItemDto? picked = null;
        bool cleared = false;
        int cancelled = 0;

        var cut = RenderComponent<RecipePickerModal>(p => p
            .Add(x => x.IsVisible, true)
            .Add(x => x.Recipes, recipes)
            .Add(x => x.SelectedRecipeId, 10)
            .Add(x => x.AllowClear, true)
            .Add(x => x.ClearText, "Ingen middag")
            .Add(x => x.OnSelected, r => { picked = r; })
            .Add(x => x.OnCleared, () => { cleared = true; })
            .Add(x => x.OnCancel, () => { cancelled++; }));

        cut.FindAll(".recipe-picker-card").ElementAt(1).Click();
        picked?.Id.Should().Be(11);

        cut.Find(".recipe-picker-clear").Click();
        cleared.Should().BeTrue();

        cut.Find(".recipe-picker-cancel").Click();
        cut.Find(".recipe-picker-close").Click();
        cancelled.Should().Be(2);
    }

    [Fact]
    public void WeeklyMenuDayCard_OpensRedesignedRecipePicker_WithDateRatingsAndIngredients()
    {
        var dayDate = new DateOnly(2026, 12, 7);
        var recipe1 = new Recipe
        {
            Id = 1,
            Title = "Korvstroganoffgratäng med ris – krämig vardagsklassiker i en form",
            CookTimeMinutes = 60,
            Servings = 4,
            ServingsUnit = "portioner",
            Ingredients = [new Ingredient { Name = "Falukorv" }]
        };
        var recipe2 = new Recipe
        {
            Id = 2,
            Title = "Lax i ugn",
            CookTimeMinutes = 30,
            Servings = 4,
            ServingsUnit = "portioner",
            Ingredients = [new Ingredient { Name = "Laxfilé" }]
        };
        var day = new WeeklyMenuDay
        {
            DayIndex = 0,
            Date = dayDate,
            RecipeId = 1,
            Recipe = recipe1,
            Servings = 4
        };
        var summaries = new Dictionary<int, RecipeRatingSummary>
        {
            [1] = new RecipeRatingSummary(1.0, 1),
            [2] = new RecipeRatingSummary(4.5, 2)
        };
        (int DayIndex, int? RecipeId)? changed = null;

        var cut = RenderComponent<Phew.Client.Components.WeeklyMenu.WeeklyMenuDayCard>(p => p
            .Add(x => x.Day, day)
            .Add(x => x.AllDays, [day])
            .Add(x => x.AllRecipes, [recipe1, recipe2])
            .Add(x => x.RatingSummaries, summaries)
            .Add(x => x.ReferenceDate, dayDate)
            .Add(x => x.OnManualRecipeChanged, args => { changed = args; }));

        cut.Find(".weekly-day-change-recipe-toggle").Click();

        cut.Find(".recipe-picker-title").TextContent.Should().Be("Välj middag");
        cut.Find(".recipe-picker-subtitle").TextContent.Should().Be("Måndag 7 december");
        cut.Find(".recipe-picker-card.is-selected .recipe-picker-card-selected").TextContent.Should().Contain("Planerad");
        cut.Find(".recipe-picker-clear").TextContent.Trim().Should().Be("Ingen middag");

        // Search by ingredient passed from AllRecipes
        cut.Find("input.recipe-picker-search").Input("Laxfilé");
        cut.Find(".recipe-picker-count").TextContent.Should().Be("1 recept");
        cut.Find(".recipe-picker-card-title").TextContent.Should().Be("Lax i ugn");
        cut.Find(".recipe-picker-card").TextContent.Should().Contain("30 min");
        cut.Find(".recipe-picker-card").TextContent.Should().Contain("4,5");

        // Select recipe updates target day
        cut.Find(".recipe-picker-card").Click();
        changed.Should().NotBeNull();
        changed!.Value.DayIndex.Should().Be(0);
        changed!.Value.RecipeId.Should().Be(2);
    }

    [Fact]
    public void ShoppingListPage_DistinguishesInitFailure_FromEmptyState_AndRestoresOriginalMarkup()
    {
        JSInterop.Setup<ShoppingWasmStateDto>("phewShoppingWasm.init", _ => true)
            .SetException(new InvalidOperationException("Simulated IndexedDB failure"));

        var cut = RenderComponent<ShoppingListPage>();
        cut.WaitForAssertion(() =>
        {
            var err = cut.Find("#shopping-init-error");
            err.TextContent.Should().Contain("Kunde inte läsa in inköpslistan");
            err.TextContent.Should().Contain("Försök igen");
            cut.Markup.Should().NotContain("Inköpslistan är tom");
            cut.Markup.Should().NotContain("&amp;quot;");
            cut.Markup.Should().NotContain("&quot;");
            var input = cut.Find("#shopping-manual-input");
            input.GetAttribute("placeholder").Should().NotContain("&quot;");
            cut.Find(".shopping-quick-add-row").Should().NotBeNull();
            cut.Find(".shopping-source-toggles-row").Should().NotBeNull();
        });
    }

    [Fact]
    public void TodoPage_DistinguishesInitFailure_FromEmptyState()
    {
        JSInterop.Setup<TodoWasmStateDto>("phewTodoWasm.init", _ => true)
            .SetException(new InvalidOperationException("Simulated Todo storage failure"));

        var cut = RenderComponent<TodoPage>();
        cut.WaitForAssertion(() =>
        {
            var err = cut.Find("#todo-init-error");
            err.TextContent.Should().Contain("Kunde inte läsa in Att göra");
            err.TextContent.Should().Contain("Försök igen");
            cut.Markup.Should().NotContain("Inga att göra-listor ännu");
        });
    }

    [Fact]
    public void RecipeListPage_FavoritesRoute_LoadsExistingFavorites_AndRecipeCardUsesHighContrastStars()
    {
        var nav = Services.GetRequiredService<NavigationManager>();
        nav.NavigateTo("/favorites");

        var cut = RenderComponent<RecipeListPage>();
        cut.WaitForAssertion(() =>
        {
            cut.Markup.Should().Contain("Korvstroganoff");
            cut.Find("#recipe-favorites-filter-btn").GetAttribute("aria-pressed").Should().Be("true");
            cut.Find(".recipe-card-fav-btn.is-fav").Should().NotBeNull();
        });

        var nonFavCard = RenderComponent<RecipeCard>(p => p.Add(x => x.Recipe, new RecipeListItemDto
        {
            Id = 99,
            Title = "Pannkakor",
            Servings = 4,
            ServingsUnit = "port",
            IsFavorite = false
        }));
        nonFavCard.Find(".recipe-card-fav-btn").OuterHtml.Should().Contain("#FFFFFF");
    }

    [Fact]
    public void MainLayout_ShowsVisibleGlobalConnectivityBanner_ForOfflineSyncingAndReconnected()
    {
        var connectivity = Services.GetRequiredService<ConnectivityService>();
        var cut = RenderComponent<MainLayout>();

        cut.FindAll("#wasm-connectivity-banner").Should().BeEmpty();

        // Record an actual successful sync timestamp
        var syncTime = new DateTimeOffset(2026, 12, 6, 19, 45, 0, TimeSpan.Zero);
        connectivity.RecordSuccessfulSync(syncTime);
        var expectedLocal = connectivity.FormatLastSyncedLocal()!;

        // Desktop-style offline (navigator.onLine = false)
        connectivity.UpdateBrowserOnline(false);
        string desktopBannerText = string.Empty;
        cut.WaitForAssertion(() =>
        {
            var banner = cut.Find("#wasm-connectivity-banner");
            banner.ClassList.Should().Contain("offline-status-banner");
            banner.ClassList.Should().Contain("is-offline");
            banner.ClassList.Should().NotContain("rb-reconnect-modal");
            desktopBannerText = banner.TextContent.Trim();
            desktopBannerText.Should().Be($"Offline-läge · Senast synkad {expectedLocal}");
        });

        // Android-style offline (navigator.onLine = true, server unreachable, even with a stale module error)
        connectivity.UpdateBrowserOnline(true);
        connectivity.UpdateServerReachable(false);
        connectivity.UpdateModuleSyncState("todo", isSyncing: false, pendingCount: 0, lastSyncError: "Stale network error");
        cut.WaitForAssertion(() =>
        {
            var banner = cut.Find("#wasm-connectivity-banner");
            banner.ClassList.Should().Contain("is-offline");
            banner.ClassList.Should().NotContain("is-error");
            banner.TextContent.Trim().Should().Be(desktopBannerText);
        });

        connectivity.UpdateModuleSyncState("todo", isSyncing: false, pendingCount: 0, lastSyncError: null);
        connectivity.UpdateModuleSyncState("shopping", isSyncing: false, pendingCount: 2);
        cut.WaitForAssertion(() =>
        {
            cut.Find("#wasm-connectivity-banner").TextContent.Trim()
                .Should().Be($"Offline-läge · Senast synkad {expectedLocal} · 2 väntande");
        });

        connectivity.UpdateBrowserOnline(true);
        connectivity.UpdateServerReachable(true);
        connectivity.UpdateModuleSyncState("shopping", isSyncing: true, pendingCount: 2);
        cut.WaitForAssertion(() =>
        {
            var banner = cut.Find("#wasm-connectivity-banner");
            banner.ClassList.Should().Contain("is-syncing");
            banner.TextContent.Should().Contain("Synkroniserar 2 ändringar");
        });

        connectivity.UpdateModuleSyncState("shopping", isSyncing: false, pendingCount: 0);
        cut.WaitForAssertion(() =>
        {
            var banner = cut.Find("#wasm-connectivity-banner");
            banner.ClassList.Should().Contain("is-synced");
            banner.TextContent.Should().Contain("Ändringar synkroniserade");
        });
    }

    [Fact]
    public void ConnectivityService_LastSyncedAt_OnlyUpdatesOnActualSync_NotStartupOrReachability()
    {
        var connectivity = new ConnectivityService();
        connectivity.LastSyncedAt.Should().BeNull();
        connectivity.FormatLastSyncedLocal().Should().BeNull();

        connectivity.UpdateBrowserOnline(true);
        connectivity.UpdateServerReachable(false);
        connectivity.UpdateServerReachable(true);
        connectivity.LastSyncedAt.Should().BeNull("reachability alone must not fabricate a sync timestamp");

        var t1 = new DateTimeOffset(2026, 12, 6, 18, 0, 0, TimeSpan.Zero);
        connectivity.RecordSuccessfulSync(t1);
        connectivity.LastSyncedAt.Should().Be(t1);

        // Older timestamp must not move LastSyncedAt backward
        var older = t1.AddMinutes(-10);
        connectivity.RecordSuccessfulSync(older);
        connectivity.LastSyncedAt.Should().Be(t1);
    }

    [Fact]
    public async Task CalendarOfflineEvent_AppearsImmediatelyInWeekAndSyncsWithoutDuplicate()
    {
        var tier2Store = new Dictionary<string, string>();
        var js = new InMemoryTier2JsRuntime(tier2Store);
        var connectivity = new ConnectivityService();
        var serverEvents = new List<CalendarOccurrenceDto>();
        var isServerOnline = false;
        var postCount = 0;

        var handler = new DelegateHttpMessageHandler(async req =>
        {
            if (!isServerOnline)
            {
                throw new HttpRequestException("Offline");
            }

            if (req.Method == HttpMethod.Post && req.RequestUri!.AbsolutePath == "/api/v1/calendar/events")
            {
                postCount++;
                var input = await req.Content!.ReadFromJsonAsync<CalendarEventInput>();
                serverEvents.Add(new CalendarOccurrenceDto
                {
                    CalendarEventId = 500 + postCount,
                    Title = input!.Title,
                    Date = input.StartDate,
                    OriginalDate = input.StartDate,
                    IsAllDay = input.IsAllDay,
                    StartTime = input.StartTime,
                    EndTime = input.EndTime
                });
                return new HttpResponseMessage(HttpStatusCode.Created)
                {
                    Content = new StringContent("{\"id\":501}", System.Text.Encoding.UTF8, "application/json")
                };
            }

            if (req.Method == HttpMethod.Get && req.RequestUri!.AbsolutePath == "/api/v1/calendar/week")
            {
                var week = CalendarWeek.FromDate(new DateOnly(2026, 12, 8));
                var resp = new CalendarWeekResponseDto
                {
                    WeekStartDate = week.WeekStartDate,
                    WeekEndDate = week.WeekEndDate,
                    Occurrences = serverEvents.ToList(),
                    FamilyMembers = new()
                };
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = JsonContent.Create(resp) };
            }

            return new HttpResponseMessage(HttpStatusCode.OK);
        });

        var client = new CalendarAndMenuClient(new HttpClient(handler) { BaseAddress = new Uri("http://localhost/") }, js, connectivity);
        var eventDate = new DateOnly(2026, 12, 8);

        await client.QueueOfflineSingleEventAsync(new CalendarEventInput
        {
            Title = "Tandläkare offline",
            StartDate = eventDate,
            IsAllDay = false,
            StartTime = new TimeOnly(14, 30),
            EndTime = new TimeOnly(15, 15)
        });

        // Immediately visible offline even when the week had no prior cached snapshot
        var (offlineWeek, fromCache) = await client.GetCalendarWeekAsync(eventDate);
        fromCache.Should().BeTrue();
        offlineWeek.Should().NotBeNull();
        offlineWeek!.Occurrences.Should().ContainSingle(o =>
            o.Title == "Tandläkare offline" &&
            o.Date == eventDate &&
            o.StartTime == new TimeOnly(14, 30) &&
            o.CalendarEventId < 0);

        // Reconnect and flush: event syncs once and appears once with positive server ID
        isServerOnline = true;
        var flushed = await client.FlushPendingSingleEventsAsync();
        flushed.Should().Be(1);
        postCount.Should().Be(1);

        var (onlineWeek, onlineFromCache) = await client.GetCalendarWeekAsync(eventDate);
        onlineFromCache.Should().BeFalse();
        onlineWeek!.Occurrences.Should().ContainSingle(o =>
            o.Title == "Tandläkare offline" &&
            o.CalendarEventId > 0);
    }

    [Fact]
    public void RecipeDetailPage_RefinedLayout_HeaderMenu_IngredientsOrder_AndSourceFooter()
    {
        _httpHandler.MapGet("/api/v1/recipes/10", () => new RecipeDetailDto
        {
            Id = 10,
            Title = "Korvstroganoffgratäng med ris – krämig vardagsklassiker",
            Description = "En riktigt krämig vardagsfavorit som hela familjen gillar.",
            ImagePath = "images/recipes/korv.webp",
            SourceUrl = "https://recept.se/korv",
            SourceHost = "recept.se",
            Notes = "Servera gärna med en fräsch sallad.",
            TotalTimeMinutes = 40,
            Servings = 4,
            ServingsUnit = "portioner",
            IsFavorite = true,
            Categories = [new CategoryDto { Id = 1, Name = "Vardagsmat", ColorHex = "#e07a5f" }],
            Ingredients =
            [
                new IngredientDto { Id = 1, Name = "falukorv", Quantity = 400, Unit = "g", GroupHeader = "Bas", SortOrder = 1 },
                new IngredientDto { Id = 2, Name = "grädde", Quantity = 3, Unit = "dl", GroupHeader = "Bas", SortOrder = 2 }
            ],
            Instructions =
            [
                new InstructionStepDto { Id = 1, StepNumber = 1, Text = "Skiva falukorven." },
                new InstructionStepDto { Id = 2, StepNumber = 2, Text = "Grädda i 20 minuter." }
            ],
            RatingSummary = new RecipeRatingSummary(4.5, 4)
        });

        var cut = RenderComponent<RecipeDetailPage>(p => p.Add(x => x.Id, 10));
        cut.WaitForAssertion(() =>
        {
            cut.Find("#recipe-detail-back-link").GetAttribute("href").Should().Be("/recipes");
            cut.Find("#recipe-detail-back-link").TextContent.Trim().Should().Be("Alla recept");
            cut.Find("#recipe-detail-back-link").ClassList.Should().Contain("todo-back-btn");
            cut.Find(".recipe-detail-rating-btn .recipe-rating-badge-chevron").Should().NotBeNull();
            cut.Find("h1.recipe-detail-title").TextContent.Trim().Should().Be("Korvstroganoffgratäng med ris – krämig vardagsklassiker");
            cut.Find(".recipe-detail-description").TextContent.Should().Contain("hela familjen gillar");
            cut.Find("#recipe-start-cooking-btn").GetAttribute("href").Should().Be("/recipes/10/cook?portioner=4");
            cut.Find("#recipe-start-cooking-btn").TextContent.Should().Contain("Börja laga");
            cut.Find(".recipe-detail-source-link").TextContent.Should().Contain("Källa: recept.se");
            cut.FindAll(".recipe-detail-step-card").Should().HaveCount(2);
        });

        // Header overflow menu exposes Redigera, Duplicera, Ta bort
        cut.Find("#recipe-detail-more-btn").Click();
        cut.Find("#recipe-detail-edit-link").GetAttribute("href").Should().Be("/recipes/10/edit");
        cut.Find("#recipe-detail-duplicate-btn").Should().NotBeNull();
        cut.Find("#recipe-detail-delete-btn").ClassList.Should().Contain("is-danger");

        // Serving scaling updates cooking link and shopping button
        cut.Find("button[aria-label='Öka portioner']").Click();
        cut.Find("#recipe-start-cooking-btn").GetAttribute("href").Should().Be("/recipes/10/cook?portioner=5");
        cut.Find("#recipe-add-to-shopping-btn").TextContent.Should().Contain("Lägg till i inköpslistan (5 portioner)");

        // Checking first ingredient keeps it in original position (does not move or collapse)
        cut.Find("#recipe-ing-0").Change(true);
        var rows = cut.FindAll(".recipe-ingredient-row").ToList();
        rows.Should().HaveCount(2);
        rows[0].ClassList.Should().Contain("checked");
        rows[0].TextContent.Should().Contain("falukorv");
        rows[1].ClassList.Should().NotContain("checked");
        rows[1].TextContent.Should().Contain("grädde");
    }

    [Fact]
    public async Task CookingModePage_ModernizedFocusedFlow_PreservesStepIngredientsAndScaling()
    {
        _httpHandler.MapGet("/api/v1/recipes/10", () => new RecipeDetailDto
        {
            Id = 10,
            Title = "Kycklingkebabgryta med curry",
            Servings = 4,
            ServingsUnit = "portioner",
            Ingredients =
            [
                new IngredientDto { Name = "kyckling", Quantity = 400, Unit = "g", RawText = "400 g kyckling" },
                new IngredientDto { Name = "grädde", Quantity = 2, Unit = "dl", RawText = "2 dl grädde" }
            ],
            Instructions =
            [
                new InstructionStepDto { StepNumber = 1, Text = "Stek kycklingen i smör." },
                new InstructionStepDto { StepNumber = 2, Text = "Häll i grädde och låt sjuda." }
            ]
        });

        var cut = RenderComponent<CookingModePage>(p => p.Add(x => x.Id, 10));
        cut.WaitForAssertion(() =>
        {
            cut.Find("#cooking-exit-btn").GetAttribute("href").Should().Be("/recipes/10");
            cut.Find("#cooking-exit-btn").TextContent.Should().Contain("Avsluta");
            cut.Find("h1.cooking-recipe-title").TextContent.Trim().Should().Be("Kycklingkebabgryta med curry");
            cut.Find("#cooking-wake-lock-badge").TextContent.Should().Contain("Skärmlås ej aktivt");
            cut.Find("#cooking-ingredients-btn").TextContent.Should().Contain("Ingredienser (2)");
            cut.Find("#cooking-step-counter").TextContent.Trim().Should().Be("Steg 1 av 2");
            cut.Find("#cooking-progress-percent").TextContent.Trim().Should().Be("50 %");
            cut.Find("#cooking-prev-btn").HasAttribute("disabled").Should().BeTrue();
            cut.Find("#cooking-next-btn").TextContent.Should().Contain("Nästa steg");
        });

        // Advance to final step
        await cut.Find("#cooking-next-btn").ClickAsync(new());
        cut.Find("#cooking-step-counter").TextContent.Trim().Should().Be("Steg 2 av 2");
        cut.Find("#cooking-progress-percent").TextContent.Trim().Should().Be("100 %");
        cut.Find("#cooking-prev-btn").HasAttribute("disabled").Should().BeFalse();
        cut.Find("#cooking-done-btn").GetAttribute("href").Should().Be("/recipes/10");
        cut.Find("#cooking-done-btn").TextContent.Should().Contain("Klart!");

        // Open full-screen ingredients overlay, scale servings, check first ingredient, then return to step 2
        await cut.Find("#cooking-ingredients-btn").ClickAsync(new());
        cut.Find("#cooking-ingredients-overlay").Should().NotBeNull();
        cut.Find("#cooking-ingredients-heading").TextContent.Trim().Should().Be("Ingredienser");
        await cut.Find(".cooking-ingredients-overlay button[aria-label='Öka portioner']").ClickAsync(new());
        cut.WaitForAssertion(() => cut.Find(".cooking-ingredients-servings").TextContent.Should().Contain("5 portioner"));
        await cut.Find("#cooking-ing-0").ChangeAsync(new ChangeEventArgs { Value = true });
        cut.WaitForAssertion(() =>
            cut.Find("#cooking-ing-0").ParentElement!.ClassList.Should().Contain("checked"));
        await cut.Find("#cooking-ingredients-back-btn").ClickAsync(new());

        // Current step preserved
        cut.FindAll("#cooking-ingredients-overlay").Should().BeEmpty();
        cut.Find("#cooking-step-counter").TextContent.Trim().Should().Be("Steg 2 av 2");

        // Reopening preserves checked state and scaled servings (5 portioner)
        await cut.Find("#cooking-ingredients-btn").ClickAsync(new());
        cut.WaitForAssertion(() =>
            cut.Find("#cooking-ing-0").ParentElement!.ClassList.Should().Contain("checked"));
        cut.Find(".cooking-ingredients-servings").TextContent.Should().Contain("5 portioner");
    }

    [Fact]
    public async Task RecipeRatingModal_OfflineWithCachedRatings_DisplaysCachedMembersWithoutContradictoryStates()
    {
        var tier2Store = new Dictionary<string, string>();
        var js = new InMemoryTier2JsRuntime(tier2Store);
        var connectivity = new ConnectivityService();
        var isServerOnline = true;

        var handler = new DelegateHttpMessageHandler(req =>
        {
            if (!isServerOnline)
            {
                throw new HttpRequestException("Offline");
            }

            var dto = new RecipeRatingModalDataDto(
                10,
                new RecipeRatingSummary(3.8, 4),
                new List<FamilyMemberRatingRowDto>
                {
                    new(1, "Ebba", 3, FamilyMemberColorPalette.DefaultKey),
                    new(2, "Mamma", 4, FamilyMemberColorPalette.DefaultKey),
                    new(3, "Pappa", 3, FamilyMemberColorPalette.DefaultKey),
                    new(4, "Saga", 5, FamilyMemberColorPalette.DefaultKey)
                });
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = JsonContent.Create(dto) });
        });

        var recipeClient = new RecipeAndHomeClient(new HttpClient(handler) { BaseAddress = new Uri("http://localhost/") }, js, connectivity);
        // Prime cache online
        var (onlineData, _) = await recipeClient.GetRatingsModalWithCacheAsync(10);
        onlineData.Should().NotBeNull();

        // Go offline and render modal with cached data
        isServerOnline = false;
        connectivity.UpdateBrowserOnline(false);
        Services.AddSingleton(recipeClient);
        Services.AddSingleton(connectivity);

        var cut = RenderComponent<RecipeRatingModal>(p => p
            .Add(x => x.IsVisible, true)
            .Add(x => x.RecipeId, 10)
            .Add(x => x.RecipeTitle, "Korvstroganoff"));

        cut.WaitForAssertion(() =>
        {
            cut.Markup.Should().Contain("Ebba");
            cut.Markup.Should().Contain("Mamma");
            cut.Markup.Should().Contain("Pappa");
            cut.Markup.Should().Contain("Saga");
            cut.Markup.Should().Contain("3,8");
            cut.Markup.Should().NotContain("Inga aktiva familjemedlemmar är registrerade ännu");
            cut.Markup.Should().NotContain("Inga betyg ännu");
            cut.FindAll(".rating-star-btn").All(b => b.HasAttribute("disabled")).Should().BeTrue();
            cut.FindAll(".rating-clear-btn").Should().HaveCount(4).And.OnlyContain(b => b.HasAttribute("disabled"));
            cut.Find(".rating-save").HasAttribute("disabled").Should().BeTrue();
        });
    }

    [Fact]
    public void RecipeRatingModal_OfflineWithoutCache_ShowsErrorWithoutFalseEmptyMemberMessage()
    {
        var tier2Store = new Dictionary<string, string>();
        var js = new InMemoryTier2JsRuntime(tier2Store);
        var connectivity = new ConnectivityService();
        connectivity.UpdateBrowserOnline(false);

        var failingHandler = new DelegateHttpMessageHandler(_ => throw new HttpRequestException("Offline"));
        var recipeClient = new RecipeAndHomeClient(new HttpClient(failingHandler) { BaseAddress = new Uri("http://localhost/") }, js, connectivity);
        Services.AddSingleton(recipeClient);
        Services.AddSingleton(connectivity);

        var cut = RenderComponent<RecipeRatingModal>(p => p
            .Add(x => x.IsVisible, true)
            .Add(x => x.RecipeId, 999)
            .Add(x => x.RecipeTitle, "Okänt recept"));

        cut.WaitForAssertion(() =>
        {
            cut.Find(".rating-modal-error").Should().NotBeNull();
            cut.Markup.Should().NotContain("Inga aktiva familjemedlemmar är registrerade ännu");
            cut.Markup.Should().NotContain("Inga betyg ännu");
        });
    }

    [Fact]
    public async Task RecipeListPage_FavoritesRoute_PreservesCachedFavoritesOffline_AndNeverShowsFalseEmptyOnFailure()
    {
        var tier2Store = new Dictionary<string, string>();
        var js = new InMemoryTier2JsRuntime(tier2Store);
        var connectivity = new ConnectivityService();

        var handler = new DelegateHttpMessageHandler(_ => throw new HttpRequestException("Offline"));
        var recipeClient = new RecipeAndHomeClient(new HttpClient(handler) { BaseAddress = new Uri("http://localhost/") }, js, connectivity);
        Services.AddSingleton(recipeClient);
        Services.AddSingleton(connectivity);

        var nav = Services.GetRequiredService<NavigationManager>();
        nav.NavigateTo("/favorites");

        // Case 1: Offline with no cache -> error state, NOT false empty state
        var cutNoCache = RenderComponent<RecipeListPage>();
        cutNoCache.WaitForAssertion(() =>
        {
            cutNoCache.Find("#recipes-load-error").Should().NotBeNull();
            cutNoCache.Markup.Should().NotContain("Inga favoriter ännu");
        });

        // Case 2: Cached favorite exists -> visible offline
        await recipeClient.SaveCachedAsync("recipes_list", new RecipeListResponseDto
        {
            Recipes = new List<RecipeListItemDto>
            {
                new() { Id = 42, Title = "Klassiska Svenska Pannkakor", Servings = 4, ServingsUnit = "port", IsFavorite = true }
            }
        });

        var cutCached = RenderComponent<RecipeListPage>();
        cutCached.WaitForAssertion(() =>
        {
            cutCached.Markup.Should().Contain("Klassiska Svenska Pannkakor");
            cutCached.Markup.Should().NotContain("Inga favoriter ännu");
        });
    }

    [Fact]
    public async Task CategoriesPage_OfflineShowsCachedCategories_AndNeverThrowsOrSpinsForeverWithoutCache()
    {
        var tier2Store = new Dictionary<string, string>();
        var js = new InMemoryTier2JsRuntime(tier2Store);
        var connectivity = new ConnectivityService();
        var failingHandler = new DelegateHttpMessageHandler(_ => throw new HttpRequestException("Offline"));
        var adminClient = new AdminClient(new HttpClient(failingHandler) { BaseAddress = new Uri("http://localhost/") }, js, connectivity);
        Services.AddSingleton(adminClient);
        Services.AddSingleton(connectivity);

        // Case 1: Network failure with no cache -> resolves loading cleanly, shows error + retry, NOT empty
        var cutNoCache = RenderComponent<CategoriesPage>();
        cutNoCache.WaitForAssertion(() =>
        {
            cutNoCache.Find("#categories-load-error").Should().NotBeNull();
            cutNoCache.Markup.Should().NotContain("Inga kategorier ännu");
        });

        // Case 2: Cached categories exist -> displays them read-only offline
        tier2Store["categories_list"] = System.Text.Json.JsonSerializer.Serialize(new List<CategorySummaryDto>
        {
            new() { Id = 1, Name = "Husmanskost", ColorHex = "#397b4d", RecipeCount = 5 }
        });

        var cutCached = RenderComponent<CategoriesPage>();
        cutCached.WaitForAssertion(() =>
        {
            cutCached.Markup.Should().Contain("1 kategori");
            cutCached.Markup.Should().Contain("Husmanskost");
            cutCached.Markup.Should().Contain("5 recept");
            cutCached.Find("#categories-offline-notice").Should().NotBeNull();
        });
    }

    [Fact]
    public void RecipeListPage_HeaderOverflow_SearchFavorites_FilterDisclosure_AndSorting()
    {
        var catEveryday = new CategoryDto { Id = 1, Name = "Vardagsmat", ColorHex = "#e07a5f" };
        var catPasta = new CategoryDto { Id = 2, Name = "Pasta", ColorHex = "#2a9d8f" };
        _httpHandler.MapGet("/api/v1/recipes", () => new RecipeListResponseDto
        {
            Categories = [catEveryday, catPasta],
            Recipes =
            [
                new RecipeListItemDto
                {
                    Id = 1,
                    Title = "Ärtsoppa",
                    TotalTimeMinutes = 50,
                    Servings = 4,
                    ServingsUnit = "portioner",
                    IsFavorite = false,
                    CreatedAt = DateTimeOffset.UtcNow.AddDays(-1),
                    Categories = [catEveryday],
                    IngredientNames = ["ärtor", "fläsk"],
                    RatingSummary = new RecipeRatingSummary(4.5, 4)
                },
                new RecipeListItemDto
                {
                    Id = 2,
                    Title = "Ångkokt lax",
                    TotalTimeMinutes = 20,
                    Servings = 2,
                    ServingsUnit = "portioner",
                    IsFavorite = true,
                    CreatedAt = DateTimeOffset.UtcNow.AddDays(-2),
                    Categories = [catEveryday],
                    IngredientNames = ["lax", "dill"],
                    RatingSummary = new RecipeRatingSummary(5.0, 2)
                },
                new RecipeListItemDto
                {
                    Id = 3,
                    Title = "Örtpasta",
                    TotalTimeMinutes = null,
                    Servings = 4,
                    ServingsUnit = "portioner",
                    IsFavorite = false,
                    CreatedAt = DateTimeOffset.UtcNow,
                    Categories = [catPasta],
                    IngredientNames = ["spaghetti", "basilika"],
                    RatingSummary = RecipeRatingSummary.Empty
                }
            ]
        });

        var cut = RenderComponent<RecipeListPage>();
        cut.WaitForAssertion(() =>
        {
            cut.Find("h1").TextContent.Trim().Should().Be("Recept");
            cut.Find(".recipe-header-summary").TextContent.Should().Contain("3 sparade recept");
            cut.Find("#recipe-import-btn").GetAttribute("href").Should().Be("/import");
            cut.FindAll("#recipe-filter-panel").Should().BeEmpty();
            // RECIPE-UX-1.1.4: Result counter suppressed when no search or filter is active
            cut.FindAll(".recipe-results-count").Should().BeEmpty();
            cut.Find("#recipe-sort-btn").TextContent.Should().Contain("Senast skapade");
        });

        // Sorting alone must not trigger the result counter
        cut.Find("#recipe-sort-btn").Click();
        cut.Find("#recipe-sort-popover").GetAttribute("role").Should().Be("listbox");
        cut.Find("#recipe-sort-option-newest").GetAttribute("aria-selected").Should().Be("true");
        cut.Find("#recipe-sort-option-time").Click();
        cut.WaitForAssertion(() =>
        {
            cut.FindAll("#recipe-sort-popover").Should().BeEmpty();
            cut.FindAll(".recipe-results-count").Should().BeEmpty();
            cut.Find("#recipe-sort-btn").TextContent.Should().Contain("Snabbast tillagning");
        });

        // Overflow menu exposes Nytt recept and Hantera kategorier
        cut.Find("#recipe-header-more-btn").Click();
        cut.Find("#recipe-new-menu-link").GetAttribute("href").Should().Be("/recipes/new");
        cut.Find("#recipe-categories-menu-link").GetAttribute("href").Should().Be("/categories");
        cut.Find("#recipe-header-more-btn").Click();

        // Expand filters: no redundant Kategorier heading, Alla kategorier has no dot, chips have counts
        cut.Find("#recipe-filter-toggle-btn").Click();
        var filterPanel = cut.Find("#recipe-filter-panel");
        filterPanel.TextContent.Should().NotContain("Kategorier");
        var allCatChip = cut.FindAll("#recipe-filter-panel .recipe-filter-chip").First();
        allCatChip.QuerySelectorAll(".category-dot").Should().BeEmpty();

        // Select Vardagsmat + Minst 4 stjärnor via PHEW! rating popover, verify collapsed summary
        cut.FindAll("#recipe-filter-panel .day-category-option").Single(b => b.TextContent.Contains("Vardagsmat")).Click();
        cut.Find("#recipe-rating-filter-btn").Click();
        cut.Find("#recipe-rating-popover").GetAttribute("role").Should().Be("listbox");
        cut.Find("#recipe-rating-option-min4").Click();
        cut.WaitForAssertion(() => cut.FindAll("#recipe-rating-popover").Should().BeEmpty());
        cut.Find("#recipe-filter-toggle-btn").Click();

        var toggleText = cut.Find("#recipe-filter-toggle-btn").TextContent;
        toggleText.Should().Contain("Vardagsmat");
        toggleText.Should().Contain("Minst 4 stjärnor");
        cut.Find(".recipe-results-count").TextContent.Trim().Should().Be("2 recept");

        // Sort alphabetically via PHEW! sort popover (Swedish Å, Ä, Ö order: Ångkokt lax before Ärtsoppa)
        cut.Find("#recipe-sort-btn").Click();
        cut.Find("#recipe-sort-option-title").Click();
        var titles = cut.FindAll(".recipe-card-title").Select(e => e.TextContent.Trim()).ToList();
        titles.Should().Equal("Ångkokt lax", "Ärtsoppa");

        // Active filter matching all recipes (search for "t" matching all 3) still displays count
        cut.Find("#recipe-filter-toggle-btn").Click();
        cut.WaitForAssertion(() => cut.Find("#recipe-clear-filters-btn").Should().NotBeNull());
        cut.Find("#recipe-clear-filters-btn").Click();
        cut.Find("#recipe-search-input").Input("t");
        cut.Find(".recipe-results-count").TextContent.Trim().Should().Be("3 recept");
        cut.Find("#recipe-search-clear-btn").Click();
        cut.FindAll(".recipe-results-count").Should().BeEmpty();

        // Clear only category/rating filters preserves sort and favorites
        cut.Find("#recipe-favorites-filter-btn").Click();
        cut.FindAll("#recipe-filter-panel .day-category-option").Single(b => b.TextContent.Contains("Vardagsmat")).Click();
        cut.Find("#recipe-clear-filters-btn").Click();
        cut.Find("#recipe-favorites-filter-btn").GetAttribute("aria-pressed").Should().Be("true");
        cut.Find(".recipe-results-count").TextContent.Trim().Should().Be("1 recept");
    }

    [Fact]
    public void RecipeListPage_ContextualEmptyStates_SuppressZeroCounter_AndRunTargetedRecovery()
    {
        // State A: empty collection
        _httpHandler.MapGet("/api/v1/recipes", () => new RecipeListResponseDto
        {
            Categories = [],
            Recipes = []
        });

        var emptyCut = RenderComponent<RecipeListPage>();
        emptyCut.WaitForAssertion(() =>
        {
            emptyCut.Find("#recipes-empty-collection").Should().NotBeNull();
            emptyCut.Find("img.recipe-empty-illustration").GetAttribute("src").Should().Be("/images/illustrations/recipe-empty.svg");
            emptyCut.Markup.Should().Contain("Vad ska vi laga?");
            emptyCut.Markup.Should().NotContain("0 recept");
            emptyCut.FindAll("#recipe-import-btn").Should().BeEmpty();
            emptyCut.Find("#recipe-empty-import-btn").GetAttribute("href").Should().Be("/import");
        });

        // Seed 1 non-favorite recipe for States B, D, E, and then 1 favorite for State C
        var cat = new CategoryDto { Id = 1, Name = "Vardagsmat", ColorHex = "#e07a5f" };
        var recipes = new List<RecipeListItemDto>
        {
            new()
            {
                Id = 1,
                Title = "Korvstroganoffgratäng med ris – krämig vardagsklassiker i en form",
                Servings = 4,
                ServingsUnit = "portioner",
                IsFavorite = false,
                Categories = [cat],
                RatingSummary = RecipeRatingSummary.Empty
            }
        };
        _httpHandler.MapGet("/api/v1/recipes", () => new RecipeListResponseDto
        {
            Categories = [cat],
            Recipes = recipes
        });

        var cut = RenderComponent<RecipeListPage>();
        cut.WaitForAssertion(() => cut.FindAll(".recipe-card").Should().HaveCount(1));

        // State B: Favorites active, no favorites exist
        cut.Find("#recipe-favorites-filter-btn").Click();
        cut.Find("#recipes-empty-filtered").TextContent.Should().Contain("Inga favoriter ännu");
        cut.FindAll(".recipe-results-count").Should().BeEmpty();
        cut.Find("#recipe-empty-recovery-btn").TextContent.Trim().Should().Be("Visa alla recept");
        cut.Find("#recipe-empty-recovery-btn").Click();
        cut.Find("#recipe-favorites-filter-btn").GetAttribute("aria-pressed").Should().Be("false");
        cut.FindAll(".recipe-card").Should().HaveCount(1);

        // State D: Search with no matches
        cut.Find("#recipe-search-input").Input("kardemummabulle");
        cut.Find("#recipes-empty-filtered").TextContent.Should().Contain("Inga matchande recept");
        cut.FindAll(".recipe-results-count").Should().BeEmpty();
        cut.Find("#recipe-empty-recovery-btn").TextContent.Trim().Should().Be("Rensa sökning");
        cut.Find("#recipe-empty-recovery-btn").Click();
        cut.FindAll(".recipe-card").Should().HaveCount(1);

        // State E: Rating filter with no matches (single Rensa filter action, generalized wording)
        cut.Find("#recipe-filter-toggle-btn").Click();
        cut.Find("#recipe-rating-filter-btn").Click();
        cut.Find("#recipe-rating-option-min5").Click();
        cut.WaitForAssertion(() =>
        {
            var emptyText = cut.Find("#recipes-empty-filtered").TextContent;
            emptyText.Should().Contain("Inga recept i det här urvalet");
            emptyText.Should().Contain("Prova att ändra dina filter.");
            cut.FindAll("#recipe-clear-filters-btn").Should().BeEmpty();
        });
        cut.FindAll(".recipe-results-count").Should().BeEmpty();
        cut.Find("#recipe-empty-recovery-btn").TextContent.Trim().Should().Be("Rensa filter");
        cut.Find("#recipe-empty-recovery-btn").Click();
        cut.FindAll(".recipe-card").Should().HaveCount(1);

        // State C: Favorites exist, but search excludes them
        _httpHandler.MapPost("/api/v1/recipes/1/favorite", _ =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = JsonContent.Create(new { isFavorite = true })
            }));
        cut.Find(".recipe-card-fav-btn").Click();
        cut.WaitForAssertion(() => cut.Find(".recipe-card-fav-btn.is-fav").Should().NotBeNull());
        cut.Find("#recipe-favorites-filter-btn").Click();
        cut.Find("#recipe-search-input").Input("omöjlig");
        cut.Find("#recipes-empty-filtered").TextContent.Should().Contain("Inga matchande favoriter");
        cut.Find("#recipe-empty-recovery-btn").TextContent.Trim().Should().Be("Rensa sökning och filter");
        cut.Find("#recipe-empty-recovery-btn").Click();
        cut.Find("#recipe-favorites-filter-btn").GetAttribute("aria-pressed").Should().Be("true");
        cut.FindAll(".recipe-card").Should().HaveCount(1);
    }

    [Fact]
    public void CategoriesPage_CreateEditDelete_InlineForms_AndEmptyState()
    {
        var categories = new List<CategorySummaryDto>
        {
            new() { Id = 1, Name = "Vardagsmat", ColorHex = "#e07a5f", RecipeCount = 6 }
        };
        _httpHandler.MapGet("/api/v1/categories", () => categories.ToList());
        _httpHandler.MapPost("/api/v1/categories", async req =>
        {
            var body = await req.Content!.ReadFromJsonAsync<SaveCategoryRequest>();
            var created = new CategorySummaryDto { Id = 2, Name = body!.Name, ColorHex = body.ColorHex, RecipeCount = 0 };
            categories.Add(created);
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = JsonContent.Create(created) };
        });
        _httpHandler.MapPut("/api/v1/categories/1", async req =>
        {
            var body = await req.Content!.ReadFromJsonAsync<SaveCategoryRequest>();
            categories[0].Name = body!.Name;
            categories[0].ColorHex = body.ColorHex;
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = JsonContent.Create(categories[0]) };
        });
        _httpHandler.MapDelete("/api/v1/categories/2", _ =>
        {
            categories.RemoveAll(c => c.Id == 2);
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("{}", System.Text.Encoding.UTF8, "application/json") });
        });

        var cut = RenderComponent<CategoriesPage>();
        cut.WaitForAssertion(() =>
        {
            cut.Find("#categories-back-link").GetAttribute("href").Should().Be("/recipes");
            cut.Find("#categories-back-link").TextContent.Trim().Should().Be("Alla recept");
            cut.Find("#categories-back-link").ClassList.Should().Contain("todo-back-btn");
            cut.Find("h1").TextContent.Trim().Should().Be("Kategorier");
            cut.Find(".category-header-summary").TextContent.Trim().Should().Be("1 kategori");
            cut.FindAll("#category-create-panel").Should().BeEmpty();
        });

        // Open inline create form, verify all 11 preset swatches + rounded-square rainbow custom color swatch, and create
        cut.Find("#category-new-btn").Click();
        cut.Find("#category-create-panel").Should().NotBeNull();
        cut.FindAll("#category-create-panel .category-color-swatch-btn").Should().HaveCount(11);
        var customColorWrap = cut.Find("#category-create-panel .category-color-custom-wrap");
        customColorWrap.ClassList.Should().NotContain("selected");
        var customColorInput = cut.Find("#category-create-panel input[aria-label='Välj egen färg']");
        customColorInput.Change("#123456");
        cut.Find("#category-create-panel .category-color-custom-wrap").ClassList.Should().Contain("selected");
        cut.Find("#category-create-panel .category-color-custom-swatch").GetAttribute("style").Should().Contain("#123456");
        // Switching back to a preset restores rainbow gradient (clears inline background style)
        cut.Find("#category-create-panel .category-color-swatch-btn").Click();
        cut.Find("#category-create-panel .category-color-custom-wrap").ClassList.Should().NotContain("selected");
        cut.Find("#category-create-panel .category-color-custom-swatch").GetAttribute("style").Should().BeNullOrEmpty();
        // Re-select custom color before creating
        cut.Find("#category-create-panel input[aria-label='Välj egen färg']").Change("#123456");
        cut.Find("#category-create-name").Input("Snabblunch");
        cut.Find("#category-create-submit-btn").Click();

        cut.WaitForAssertion(() =>
        {
            cut.Find(".category-header-summary").TextContent.Trim().Should().Be("2 kategorier");
            cut.Markup.Should().Contain("Snabblunch");
        });

        // Edit via overflow menu
        cut.Find("#category-menu-btn-1").Click();
        cut.Find("#category-edit-menu-btn-1").Click();
        cut.Find(".category-color-swatch-btn[aria-pressed='true']").GetAttribute("data-color-option").Should().Be("#e07a5f");
        cut.Find(".category-color-custom-input").Change("#123456");
        cut.Find(".category-color-custom-wrap").ClassList.Should().Contain("selected");
        cut.Find("[data-color-option='#264653']").Click();
        cut.Find("#category-edit-name-1").Input("Husmanskost");
        cut.Find("#category-edit-save-1").Click();

        cut.WaitForAssertion(() =>
        {
            cut.Markup.Should().Contain("Husmanskost");
            categories[0].ColorHex.Should().Be("#264653");
            cut.Markup.Should().Contain("6 recept");
        });

        // Delete via overflow menu + ConfirmDialog
        cut.Find("#category-menu-btn-2").Click();
        cut.Find("#category-delete-menu-btn-2").Click();
        cut.Find(".confirm-dialog-confirm, button.btn-danger-custom").Click();

        cut.WaitForAssertion(() =>
        {
            cut.Find(".category-header-summary").TextContent.Trim().Should().Be("1 kategori");
            cut.Find(".category-list-surface").TextContent.Should().NotContain("Snabblunch");
        });
    }

    [Fact]
    public void TodoPage_OverviewAndDetail_RenderRedesignedMarkupAndNoCheckboxes()
    {
        JSInterop.Setup<TodoWasmStateDto>("phewTodoWasm.init", _ => true)
            .SetResult(new TodoWasmStateDto
            {
                HasSnapshot = true,
                BrowserOnline = true,
                ServerReachable = true,
                Lists = new List<TodoListDto>
                {
                    new()
                    {
                        Id = 1,
                        Name = "Hemma",
                        Items = new List<TodoItemDto>
                        {
                            new() { Id = 10, TodoListId = 1, Title = "Dammsuga", IsCompleted = false, SortOrder = 1 },
                            new() { Id = -1, TodoListId = 1, Title = "Lokal uppgift", IsCompleted = false, SortOrder = 2, IsLocalOnly = true, IsOfflinePending = true, LocalItemId = "loc_1" }
                        }
                    }
                }
            });

        // Overview (/todo)
        var overviewCut = RenderComponent<TodoPage>();
        overviewCut.WaitForAssertion(() =>
        {
            overviewCut.Find(".todo-overview-list").Should().NotBeNull();
            overviewCut.Find(".todo-overview-list-row").Should().NotBeNull();
            overviewCut.Find(".todo-list-drag-handle").Should().NotBeNull();
            overviewCut.Find(".todo-overview-progress-track").Should().NotBeNull();
            overviewCut.Find("#todo-archive-entry-btn").Should().NotBeNull();
        });

        // Detail (/todo/1)
        var detailCut = RenderComponent<TodoPage>(p => p.Add(x => x.ListId, 1));
        detailCut.WaitForAssertion(() =>
        {
            detailCut.Find("#todo-back-to-overview-btn").Should().NotBeNull();
            detailCut.Find(".todo-quick-add-area").Should().NotBeNull();
            detailCut.FindAll(".todo-task-row").Should().HaveCount(2);
            detailCut.FindAll(".todo-check-btn").Should().BeEmpty("visible checkboxes must not be rendered");
            detailCut.FindAll(".todo-row-check-target[role='checkbox']").Should().HaveCount(2);
            detailCut.Find(".todo-task-drag-handle").Should().NotBeNull();
            detailCut.Find(".todo-task-menu-btn").Should().NotBeNull();
            detailCut.Find(".shopping-local-badge").TextContent.Trim().Should().Be("Lokal");
        });
    }

    [Fact]
    public void CalendarEventFormValidator_UsesValidUtf8SwedishCharactersWithoutReplacementGlyphs()
    {
        var messages = new[]
        {
            CalendarEventFormValidator.TitleRequiredMessage,
            CalendarEventFormValidator.DateInvalidMessage,
            CalendarEventFormValidator.StartTimeRequiredMessage,
            CalendarEventFormValidator.StartTimeInvalidMessage,
            CalendarEventFormValidator.EndTimeInvalidMessage,
            CalendarEventFormValidator.EndTimeBeforeStartTimeMessage,
            CalendarEventFormValidator.ReminderInvalidMessage,
            CalendarEventFormValidator.RecurrenceDaysRequiredMessage,
            CalendarEventFormValidator.RecurrenceEndDateInvalidMessage,
            CalendarEventFormValidator.RecurrenceEndDateBeforeStartMessage,
            CalendarEventFormValidator.EventNotFoundMessage,
            CalendarEventFormValidator.GenericSaveErrorMessage,
            CalendarEventFormValidator.TitleMaxLengthMessage,
            CalendarEventFormValidator.LocationMaxLengthMessage,
            CalendarEventFormValidator.NotesMaxLengthMessage,
            CalendarEventFormValidator.RecurrenceIntervalRangeMessage
        };

        foreach (var msg in messages)
        {
            msg.Should().NotContain("\uFFFD");
        }

        CalendarEventFormValidator.TitleRequiredMessage.Should().Be("Rubrik måste anges.");
        CalendarEventFormValidator.ReminderInvalidMessage.Should().Be("Välj en giltig påminnelse.");
        CalendarEventFormValidator.TitleMaxLengthMessage.Should().Contain("högst");
        CalendarEventFormValidator.RecurrenceDaysRequiredMessage.Should().Contain("återkommande");
    }

    [Fact]
    public void CalendarDayCard_ShowsEditAndDelete_OnlyForMutableLocalEventsOffline()
    {
        var date = new DateOnly(2026, 12, 8);
        var mutableLocal = new CalendarOccurrenceDto
        {
            CalendarEventId = -1,
            PendingOpId = "cal_op_mutable",
            CanMutateLocally = true,
            Title = "Lokal träning",
            Date = date,
            OriginalDate = date,
            IsAllDay = true
        };
        var submittedLocal = new CalendarOccurrenceDto
        {
            CalendarEventId = -2,
            PendingOpId = "cal_op_submitted",
            CanMutateLocally = false,
            Title = "Synkande träning",
            Date = date,
            OriginalDate = date,
            IsAllDay = true
        };

        var expanded = new HashSet<string>(StringComparer.Ordinal)
        {
            CalendarDisplayHelper.GetOccurrenceKey(mutableLocal),
            CalendarDisplayHelper.GetOccurrenceKey(submittedLocal)
        };

        var cut = RenderComponent<CalendarDayCard>(p => p
            .Add(c => c.Date, date)
            .Add(c => c.DisableServerMutations, true)
            .Add(c => c.Occurrences, [mutableLocal, submittedLocal])
            .Add(c => c.ExpandedOccurrenceKeys, expanded));

        // Only the mutable local event should render Edit and Delete buttons
        cut.FindAll(".calendar-event-edit-btn").Count.Should().Be(1);
        cut.FindAll(".calendar-event-delete-btn").Count.Should().Be(1);
    }

    [Fact]
    public void CalendarDayCard_RendersFamilyColorRailSegments_AndInlineExpandedParticipantDots()
    {
        var date = new DateOnly(2026, 12, 8);
        var members = new List<FamilyMemberSummaryDto>
        {
            new() { Id = 1, Name = "Pappa", ColorKey = "dusty-blue", IsActive = true, SortOrder = 1 },
            new() { Id = 2, Name = "Mamma", ColorKey = "rose", IsActive = true, SortOrder = 2 },
            new() { Id = 3, Name = "Ebba", ColorKey = "ochre", IsActive = true, SortOrder = 3 },
            new() { Id = 4, Name = "Saga", ColorKey = "#fefefe", IsActive = true, SortOrder = 4 }
        };

        var singleMemberEvent = new CalendarOccurrenceDto
        {
            CalendarEventId = 101,
            Title = "Fotbollsträning",
            Date = date,
            OriginalDate = date,
            StartTime = new TimeOnly(17, 0),
            EndTime = new TimeOnly(18, 0),
            ParticipantMemberIds = [3],
            FamilyMembers = ["Ebba"]
        };

        var multiMemberEvent = new CalendarOccurrenceDto
        {
            CalendarEventId = 102,
            Title = "Familjemiddag",
            Date = date,
            OriginalDate = date,
            StartTime = new TimeOnly(18, 30),
            EndTime = new TimeOnly(20, 0),
            ParticipantMemberIds = [1, 2, 3, 4],
            FamilyMembers = ["Pappa", "Mamma", "Ebba", "Saga"]
        };

        var sharedEvent = new CalendarOccurrenceDto
        {
            CalendarEventId = 103,
            Title = "Storstädning",
            Date = date,
            OriginalDate = date,
            IsAllDay = true,
            IsRecurring = true,
            RecurrenceIntervalWeeks = 1,
            RecurrenceDaysOfWeekMask = IsoWeekdayMask.Tuesday,
            ReminderMinutesBefore = CalendarReminderOptions.AllDaySameDay0900
        };

        var expanded = new HashSet<string>(StringComparer.Ordinal)
        {
            CalendarDisplayHelper.GetOccurrenceKey(multiMemberEvent)
        };

        var cut = RenderComponent<CalendarDayCard>(p => p
            .Add(c => c.Date, date)
            .Add(c => c.IsToday, true)
            .Add(c => c.FamilyMembers, members)
            .Add(c => c.Occurrences, [singleMemberEvent, multiMemberEvent, sharedEvent])
            .Add(c => c.ExpandedOccurrenceKeys, expanded));

        // Day axis is one accessible button containing weekday/date/today and decorative "+" icon
        var axisBtn = cut.Find(".calendar-day-axis-btn.calendar-day-add-btn");
        axisBtn.GetAttribute("aria-label").Should().Contain("tisdag 8 december");
        axisBtn.QuerySelector(".calendar-day-add-icon")!.GetAttribute("aria-hidden").Should().Be("true");
        cut.FindAll(".calendar-day-header button").Should().HaveCount(1);
        cut.Find(".calendar-day-today-indicator").TextContent.Trim().Should().Be("Idag");
        cut.Find(".calendar-day-weekday").TextContent.Trim().Should().Be("Tis");
        cut.Find(".calendar-day-date").TextContent.Trim().Should().Be("8 dec");
        CalendarDisplayHelper.FormatShortDateSwedish(new DateOnly(2026, 1, 5)).Should().Be("5 jan");
        CalendarDisplayHelper.FormatShortDateSwedish(new DateOnly(2026, 5, 19)).Should().Be("19 maj");

        // Shared event: 1 shared rail segment + secondary line ("Heldag · Gemensam")
        var sharedItem = cut.Find("[data-event-id='103']");
        sharedItem.QuerySelectorAll(".calendar-event-color-segment.is-shared").Should().HaveCount(1);
        sharedItem.QuerySelector(".calendar-row-content .calendar-row-meta .calendar-row-time")!.TextContent.Trim().Should().Be("Heldag");
        sharedItem.QuerySelector(".calendar-row-content .calendar-row-meta .calendar-meta-separator")!.TextContent.Trim().Should().Be("·");
        sharedItem.QuerySelector(".calendar-event-participant-text")!.TextContent.Trim().Should().Be("Gemensam");

        // Single participant event: 1 rail segment using Ebba's ochre color
        var singleItem = cut.Find("[data-event-id='101']");
        var singleSegments = singleItem.QuerySelectorAll(".calendar-event-color-segment");
        singleSegments.Should().HaveCount(1);
        singleSegments[0].GetAttribute("data-color-key").Should().Be("ochre");
        singleSegments[0].GetAttribute("style").Should().Contain("#C3AA65");

        // Multiple participant event: 4 equal rail segments + inline expanded dots for all 4 names
        var multiItem = cut.Find("[data-event-id='102']");
        var multiSegments = multiItem.QuerySelectorAll(".calendar-event-color-segment");
        multiSegments.Should().HaveCount(4);
        multiSegments.Select(s => s.GetAttribute("data-color-key"))
            .Should().Equal("dusty-blue", "rose", "ochre", "#fefefe");

        // Collapsed summary preserves "4 deltagare" while expanded details display all actual names inline with colored dots
        multiItem.QuerySelector(".calendar-event-participant-text")!.TextContent.Trim().Should().Be("4 deltagare");
        var expandedDetails = multiItem.QuerySelector(".calendar-event-details")!;
        expandedDetails.TextContent.Should().NotContain("4 deltagare");
        var dots = expandedDetails.QuerySelectorAll(".family-member-color-dot");
        dots.Should().HaveCount(4);
        multiSegments[3].GetAttribute("style").Should().Contain("#fefefe");
        dots[3].GetAttribute("style").Should().Contain("#fefefe");
        expandedDetails.QuerySelectorAll(".family-member-label-text[style]").Should().BeEmpty();
        dots.Select(d => d.GetAttribute("data-color-key"))
            .Should().Equal("dusty-blue", "rose", "ochre", "#fefefe");
        expandedDetails.QuerySelectorAll(".family-member-label-text").Select(l => l.TextContent.Trim())
            .Should().Equal("Pappa", "Mamma", "Ebba", "Saga");
        expandedDetails.QuerySelectorAll(".calendar-participant-separator").Should().HaveCount(3);
    }

    [Theory]
    [InlineData("back")]
    [InlineData("native")]
    [InlineData("close")]
    [InlineData("cancel")]
    [InlineData("save")]
    public async Task CalendarPage_FormDismissalPreservesWeekAndReleasesBack(string action)
    {
        var nav = Services.GetRequiredService<NavigationManager>();
        nav.NavigateTo("/calendar?datum=2026-12-06");
        var original = nav.Uri;
        var target = nav.ToAbsoluteUri("/todo").AbsoluteUri;
        JSInterop.Setup<bool>("phew.isCalendarFormBack", target).SetResult(true);
        _httpHandler.MapPost("/api/v1/calendar/events", _ => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)));
        var cut = RenderComponent<CalendarPage>();
        cut.WaitForElement("[data-date='2026-12-06'] .calendar-day-add-btn").Click();
        cut.Find("#calendar-event-title").Change("Träning");
        switch (action)
        {
            case "back": await cut.InvokeAsync(() => nav.NavigateTo(target)); break;
            case "native": await cut.InvokeAsync(cut.FindComponent<CalendarEventFormModal>().Instance.DismissCalendarFormAsync); break;
            case "close": cut.Find(".calendar-form-close-btn").Click(); break;
            case "cancel": cut.Find(".calendar-form-actions button[type=button]").Click(); break;
            case "save": cut.Find("#calendar-form-body").Submit(); break;
        }

        cut.WaitForAssertion(() => cut.FindAll("#calendar-form-dialog").Should().BeEmpty());
        cut.Find("[data-date='2026-12-06']");
        nav.Uri.Should().Be(original);
        JSInterop.Invocations["phew.setCalendarFormState"].Last().Arguments.Single().Should().BeNull();
        await cut.InvokeAsync(() => nav.NavigateTo(target));
        nav.Uri.Should().Be(target);
    }

    [Theory]
    [InlineData(CalendarEditScope.EntireSeries, false)]
    [InlineData(CalendarEditScope.EntireSeries, true)]
    [InlineData(CalendarEditScope.SingleOccurrence, true)]
    public async Task CalendarEventFormModal_BackUsesCancelForEveryEditMode(CalendarEditScope scope, bool recurring)
    {
        var nav = Services.GetRequiredService<NavigationManager>();
        var target = nav.ToAbsoluteUri("/todo").AbsoluteUri;
        JSInterop.Setup<bool>("phew.isCalendarFormBack", target).SetResult(true);
        var cancelled = 0;
        var date = new DateOnly(2026, 12, 6);
        var cut = RenderComponent<CalendarEventFormModal>(p => p
            .Add(c => c.IsVisible, true)
            .Add(c => c.EditScope, scope)
            .Add(c => c.SeriesEventToEdit, new CalendarEventDetailDto { Date = date, IsRecurring = recurring })
            .Add(c => c.OccurrenceToEdit, new CalendarOccurrenceDto { Date = date, IsRecurring = recurring })
            .Add(c => c.OnCancel, () => cancelled++));
        var original = nav.Uri;
        await cut.InvokeAsync(() => nav.NavigateTo(target));
        cancelled.Should().Be(1);
        nav.Uri.Should().Be(original);
    }

    [Fact]
    public void CalendarEventFormModal_TracksSelectionAndConditionalFields()
    {
        var members = new[] { "Pappa", "Mamma", "Ebba", "Saga" }
            .Select((name, index) => new FamilyMember { Id = index + 1, Name = name }).ToList();
        var cut = RenderComponent<CalendarEventFormModal>(p => p
            .Add(c => c.IsVisible, true)
            .Add(c => c.InitialDate, new DateOnly(2026, 12, 18))
            .Add(c => c.AvailableFamilyMembers, members));
        cut.Find(".calendar-participants-count").TextContent.Trim().Should().Be("Gemensam");
        cut.Find(".calendar-date-header #calendar-event-allday");
        cut.FindAll(".calendar-time-row input[type=time]").Should().HaveCount(2);
        cut.Find("#calendar-form-dialog > .calendar-form-header");
        cut.Find("#calendar-form-dialog > .calendar-form-actions button[type=submit]")
            .GetAttribute("form").Should().Be(cut.Find("form").Id);
        cut.Find("[data-member-id='1']").Click();
        cut.Find(".calendar-participants-count").TextContent.Trim().Should().Be("1 vald");
        cut.Find("[data-member-id='2']").Click();
        cut.Find(".calendar-participants-count").TextContent.Trim().Should().Be("2 valda");
        cut.Find("#calendar-event-recurring").Change(true);
        cut.FindAll(".calendar-weekday-btn").Should().HaveCount(7);
        cut.Find("#calendar-event-recurring").Change(false);
        cut.FindAll(".calendar-recurrence-details").Should().BeEmpty();
        cut.Find("#calendar-event-allday").Change(true);
        cut.FindAll("input[type=time]").Should().BeEmpty();
        cut.Find("#calendar-event-allday").Change(false);
        cut.Find("#calendar-event-start-time").GetAttribute("value").Should().Be("09:00");
        cut.Find("form").Submit();
        cut.Find("#calendar-form-body #calendar-event-title-error");
        JSInterop.VerifyInvoke("phew.scrollModalFieldIntoView")
            .Arguments[0].Should().Be("calendar-form-body");
    }

    [Fact]
    public void CalendarEventFormModal_LegacyEventIsSharedOnlyAfterExplicitClear()
    {
        var series = new CalendarEventDetailDto
        {
            Title = "Träning", Date = new DateOnly(2026, 12, 18), IsRecurring = true,
            LegacyFamilyMembersCsv = "Alex"
        };
        var cut = RenderComponent<CalendarEventFormModal>(p => p
            .Add(c => c.IsVisible, true)
            .Add(c => c.EditScope, CalendarEditScope.EntireSeries)
            .Add(c => c.SeriesEventToEdit, series)
            .Add(c => c.AvailableFamilyMembers, new[] { new FamilyMember { Id = 1, Name = new string('A', 80) } }));
        cut.Find("#calendar-form-body .calendar-form-info-banner");
        cut.Find(".calendar-participants-legacy-note").TextContent.Should().Contain("Alex");
        cut.FindAll(".calendar-participants-count").Should().BeEmpty();
        cut.Find(".calendar-participants-clear-legacy-btn").Click();
        cut.Find(".calendar-participants-count").TextContent.Trim().Should().Be("Gemensam");
    }

    [Fact]
    public void CalendarPage_RendersSevenDayContainers_ColorRails_AndPreselectsDayOnAdd()
    {
        var week = CalendarWeek.FromDate(new DateOnly(2026, 12, 8));
        var targetDate = week.WeekStartDate.AddDays(2); // Wednesday

        _httpHandler.MapGet("/api/v1/calendar/week", () => new CalendarWeekResponseDto
        {
            WeekStartDate = week.WeekStartDate,
            WeekEndDate = week.WeekEndDate,
            FamilyMembers =
            [
                new FamilyMemberSummaryDto { Id = 1, Name = "Pappa", ColorKey = "dusty-blue", IsActive = true, SortOrder = 1 },
                new FamilyMemberSummaryDto { Id = 2, Name = "Mamma", ColorKey = "terracotta", IsActive = true, SortOrder = 2 }
            ],
            Occurrences =
            [
                new CalendarOccurrenceDto
                {
                    CalendarEventId = 10,
                    Title = "Tandläkare",
                    Date = targetDate,
                    OriginalDate = targetDate,
                    StartTime = new TimeOnly(9, 30),
                    EndTime = new TimeOnly(10, 15),
                    ParticipantMemberIds = [1, 2],
                    FamilyMembers = ["Pappa", "Mamma"]
                }
            ]
        });

        var nav = Services.GetRequiredService<Microsoft.AspNetCore.Components.NavigationManager>();
        nav.NavigateTo("http://localhost/calendar?datum=2026-12-08");

        var cut = RenderComponent<CalendarPage>();
        cut.WaitForAssertion(() =>
        {
            cut.FindAll(".calendar-day-section").Should().HaveCount(7);
            var eventEl = cut.Find("[data-event-id='10']");
            eventEl.QuerySelectorAll(".calendar-event-color-segment").Should().HaveCount(2);
        });

        // Clicking day "+" button preselects that specific day in the existing form modal
        var wednesdayCard = cut.Find($"[data-date='{targetDate:yyyy-MM-dd}']");
        wednesdayCard.QuerySelector(".calendar-day-add-btn")!.Click();
        cut.Find("#calendar-event-date").GetAttribute("value").Should().Be(targetDate.ToString("yyyy-MM-dd"));
    }

    [Fact]
    public void CalendarMemberFilterBar_DefaultsCollapsed_RendersSummariesDotsAndInlineExpansion()
    {
        var members = new List<FamilyMemberSummaryDto>
        {
            new() { Id = 1, Name = "Pappa", ColorKey = "dusty-blue", IsActive = true, SortOrder = 1 },
            new() { Id = 2, Name = "Mamma", ColorKey = "rose", IsActive = true, SortOrder = 2 },
            new() { Id = 3, Name = "Ebba", ColorKey = "ochre", IsActive = true, SortOrder = 3 },
            new() { Id = 4, Name = "Saga", ColorKey = "lavender", IsActive = true, SortOrder = 4 }
        };

        // Summary formatting coverage across all selection states
        CalendarDisplayHelper.FormatFilterSummary(members, CalendarMemberFilterState.CreateDefault([1, 2, 3, 4]))
            .Should().Be("Alla aktiviteter");
        CalendarDisplayHelper.FormatFilterSummary(members, new CalendarMemberFilterState { IsAllMode = false, SelectedMemberIds = new HashSet<int>([3]), ShowShared = true })
            .Should().Be("Ebba + gemensamma");
        CalendarDisplayHelper.FormatFilterSummary(members, new CalendarMemberFilterState { IsAllMode = false, SelectedMemberIds = new HashSet<int>([3]), ShowShared = false })
            .Should().Be("Ebba");
        CalendarDisplayHelper.FormatFilterSummary(members, new CalendarMemberFilterState { IsAllMode = false, SelectedMemberIds = new HashSet<int>([1, 3]), ShowShared = true })
            .Should().Be("2 av 4 medlemmar + gemensamma");
        CalendarDisplayHelper.FormatFilterSummary(members, new CalendarMemberFilterState { IsAllMode = false, SelectedMemberIds = new HashSet<int>([1, 3]), ShowShared = false })
            .Should().Be("2 av 4 medlemmar");
        CalendarDisplayHelper.FormatFilterSummary(members, new CalendarMemberFilterState { IsAllMode = false, SelectedMemberIds = new HashSet<int>([1, 2, 3, 4]), ShowShared = false })
            .Should().Be("Alla medlemmar");
        CalendarDisplayHelper.FormatFilterSummary(members, new CalendarMemberFilterState { IsAllMode = false, SelectedMemberIds = new HashSet<int>(), ShowShared = true })
            .Should().Be("Gemensamma");
        CalendarDisplayHelper.FormatFilterSummary(members, new CalendarMemberFilterState { IsAllMode = false, SelectedMemberIds = new HashSet<int>(), ShowShared = false })
            .Should().Be("Inga valda");

        var partialState = new CalendarMemberFilterState
        {
            IsAllMode = false,
            SelectedMemberIds = new HashSet<int>([3]),
            ShowShared = true
        };

        var cut = RenderComponent<CalendarMemberFilterBar>(p => p
            .Add(c => c.Members, members)
            .Add(c => c.State, partialState)
            .Add(c => c.FilteredCount, 3)
            .Add(c => c.TotalCount, 7));

        // Collapsed by default
        var toggleBtn = cut.Find(".calendar-filter-toggle-btn");
        toggleBtn.GetAttribute("aria-expanded").Should().Be("false");
        cut.FindAll("#calendar-filter-panel").Should().BeEmpty();
        cut.Find(".calendar-filter-summary-text").TextContent.Trim().Should().Be("Ebba + gemensamma");

        // Filled dot only for selected member (Ebba, id=3); outlined dots for unselected
        var summaryDots = cut.FindAll(".calendar-filter-dot").ToList();
        summaryDots.Should().HaveCount(4);
        summaryDots[0].ClassList.Should().Contain("is-unselected");
        summaryDots[1].ClassList.Should().Contain("is-unselected");
        summaryDots[2].ClassList.Should().Contain("is-selected");
        summaryDots[2].GetAttribute("data-color-key").Should().Be("ochre");
        summaryDots[3].ClassList.Should().Contain("is-unselected");

        // Expand inline panel
        toggleBtn.Click();
        cut.Find(".calendar-filter-toggle-btn").GetAttribute("aria-expanded").Should().Be("true");
        var panel = cut.Find("#calendar-filter-panel");
        panel.QuerySelector(".calendar-filter-heading")!.TextContent.Trim().Should().Be("Visa aktiviteter för");
        panel.QuerySelector(".calendar-filter-count")!.TextContent.Trim().Should().Be("Visar 3 av 7");
        panel.QuerySelectorAll(".calendar-filter-member-chip .calendar-filter-member-dot").Should().HaveCount(4);

        // Collapse again preserves non-default summary without resetting
        cut.Find(".calendar-filter-toggle-btn").Click();
        cut.FindAll("#calendar-filter-panel").Should().BeEmpty();
        cut.Find(".calendar-filter-summary-text").TextContent.Trim().Should().Be("Ebba + gemensamma");

        // Larger family (> 6 members) renders capped summary dots with +N overflow indicator
        var largeFamily = Enumerable.Range(1, 9)
            .Select(i => new FamilyMemberSummaryDto { Id = i, Name = $"Medlem {i}", ColorKey = "sage", IsActive = true })
            .ToList();
        var largeCut = RenderComponent<CalendarMemberFilterBar>(p => p
            .Add(c => c.Members, largeFamily)
            .Add(c => c.State, CalendarMemberFilterState.CreateDefault(largeFamily.Select(m => m.Id).ToList())));
        largeCut.FindAll(".calendar-filter-dot").Should().HaveCount(6);
        largeCut.Find(".calendar-filter-dots-overflow").TextContent.Trim().Should().Be("+3");
    }

    [Fact]
    public async Task CalendarAndMenuClient_LocalEditDeleteAndFlushConcurrency_RespectsEverSubmittedInvariant()
    {
        var jsStore = new Dictionary<string, string>(StringComparer.Ordinal);
        var jsStub = new InMemoryTier2JsRuntime(jsStore);
        var connectivity = new ConnectivityService();

        var firstPostStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var allowFirstPostComplete = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var sentIdempotencyKeys = new List<string>();
        var sentTitles = new List<string>();

        var handler = new DelegateHttpMessageHandler(async req =>
        {
            if (req.Method == HttpMethod.Post && req.RequestUri!.AbsolutePath == "/api/v1/calendar/events")
            {
                var key = req.Headers.TryGetValues("X-Idempotency-Key", out var vals) ? vals.FirstOrDefault() ?? "" : "";
                sentIdempotencyKeys.Add(key);
                var body = await req.Content!.ReadFromJsonAsync<CalendarEventInput>();
                sentTitles.Add(body?.Title ?? "");

                if (sentTitles.Count == 1)
                {
                    firstPostStarted.TrySetResult();
                    await allowFirstPostComplete.Task;
                }

                return new HttpResponseMessage(HttpStatusCode.Created)
                {
                    Content = JsonContent.Create(new { id = sentTitles.Count })
                };
            }
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = JsonContent.Create(new { }) };
        });

        var client = new CalendarAndMenuClient(new HttpClient(handler) { BaseAddress = new Uri("http://localhost/") }, jsStub, connectivity);

        // 1. Queue two unsent local events offline
        await client.QueueOfflineSingleEventAsync(new CalendarEventInput { Title = "Felstavat", StartDate = new DateOnly(2026, 12, 8), IsAllDay = true });
        await client.QueueOfflineSingleEventAsync(new CalendarEventInput { Title = "Ta bort mig", StartDate = new DateOnly(2026, 12, 8), IsAllDay = true });

        var pending = await client.GetPendingOccurrencesInRangeAsync(new DateOnly(2026, 12, 7), new DateOnly(2026, 12, 13));
        pending.Count.Should().Be(2);
        pending.All(p => p.CanMutateLocally && !string.IsNullOrWhiteSpace(p.PendingOpId)).Should().BeTrue();

        // 2. Edit first unsent event and delete second unsent event
        var updated = await client.UpdatePendingSingleEventAsync(pending[0].PendingOpId!, new CalendarEventInput
        {
            Title = "Rättstavat",
            StartDate = new DateOnly(2026, 12, 8),
            IsAllDay = true
        });
        updated.Should().BeTrue();

        var deleted = await client.DeletePendingSingleEventAsync(pending[1].PendingOpId!);
        deleted.Should().BeTrue();

        var afterLocalEdits = await client.GetPendingOccurrencesInRangeAsync(new DateOnly(2026, 12, 7), new DateOnly(2026, 12, 13));
        afterLocalEdits.Count.Should().Be(1);
        afterLocalEdits[0].Title.Should().Be("Rättstavat");
        var flushingOpId = afterLocalEdits[0].PendingOpId!;

        // 3. Start flush: while first POST is in flight, verify item is immutable AND a concurrently queued event is NOT lost
        var flushTask = client.FlushPendingSingleEventsAsync();
        await firstPostStarted.Task;

        // Mutating the in-flight event must fail
        (await client.UpdatePendingSingleEventAsync(flushingOpId, new CalendarEventInput { Title = "För sent", StartDate = new DateOnly(2026, 12, 8), IsAllDay = true }))
            .Should().BeFalse();
        (await client.DeletePendingSingleEventAsync(flushingOpId)).Should().BeFalse();

        // Concurrently queueing a brand-new event while flush is in-flight must survive flush completion
        await client.QueueOfflineSingleEventAsync(new CalendarEventInput { Title = "Köad under flush", StartDate = new DateOnly(2026, 12, 9), IsAllDay = true });

        allowFirstPostComplete.SetResult();
        var flushedCount = await flushTask;
        flushedCount.Should().Be(1);
        sentTitles.Should().ContainSingle().Which.Should().Be("Rättstavat");
        sentIdempotencyKeys.Should().ContainSingle().Which.Should().Be(flushingOpId);

        // The concurrently queued event must still be present and mutable
        var remaining = await client.GetPendingOccurrencesInRangeAsync(new DateOnly(2026, 12, 7), new DateOnly(2026, 12, 13));
        remaining.Should().ContainSingle();
        remaining[0].Title.Should().Be("Köad under flush");
        remaining[0].CanMutateLocally.Should().BeTrue();
    }

    [Fact]
    public async Task CalendarAndMenuClient_OnlineCreateFallback_ReusesSameOpIdAndMarksImmutable()
    {
        var jsStore = new Dictionary<string, string>(StringComparer.Ordinal);
        var jsStub = new InMemoryTier2JsRuntime(jsStore);
        var connectivity = new ConnectivityService();

        var seenKeys = new List<string>();
        var failFirst = true;
        var handler = new DelegateHttpMessageHandler(req =>
        {
            if (req.Method == HttpMethod.Post && req.RequestUri!.AbsolutePath == "/api/v1/calendar/events")
            {
                var key = req.Headers.TryGetValues("X-Idempotency-Key", out var vals) ? vals.FirstOrDefault() ?? "" : "";
                seenKeys.Add(key);
                if (failFirst)
                {
                    failFirst = false;
                    throw new HttpRequestException("Simulated lost response");
                }
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.Created)
                {
                    Content = JsonContent.Create(new { id = 99 })
                });
            }
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = JsonContent.Create(new { }) });
        });

        var client = new CalendarAndMenuClient(new HttpClient(handler) { BaseAddress = new Uri("http://localhost/") }, jsStub, connectivity);
        var input = new CalendarEventInput { Title = "Tandläkare", StartDate = new DateOnly(2026, 12, 10), IsAllDay = true };
        var opId = CalendarAndMenuClient.CreateOperationId();

        // Simulate online create failing after request dispatch -> fallback queues with same OpId and everSubmitted=true
        var act = async () => await client.CreateEventAsync(input, opId);
        await act.Should().ThrowAsync<HttpRequestException>();
        await client.QueueOfflineSingleEventAsync(input, existingOpId: opId, everSubmitted: true);

        var queued = await client.GetPendingOccurrencesInRangeAsync(new DateOnly(2026, 12, 7), new DateOnly(2026, 12, 13));
        queued.Should().ContainSingle();
        queued[0].PendingOpId.Should().Be(opId);
        queued[0].CanMutateLocally.Should().BeFalse("an event whose online POST may have reached the server must be immutable");

        // Flush replays with the exact same X-Idempotency-Key
        var flushed = await client.FlushPendingSingleEventsAsync();
        flushed.Should().Be(1);
        seenKeys.Should().Equal(opId, opId);
    }

    [Fact]
    public void ShoppingListPage_OfflineLocalRowMenu_EnablesEditAndDeleteOnlyWhenCanMutateLocally()
    {
        var initialState = new ShoppingWasmStateDto
        {
            HasSnapshot = true,
            BrowserOnline = false,
            ServerReachable = false,
            CheckedServerOnce = true,
            PendingCount = 2,
            UncheckedItems =
            [
                new ShoppingWasmItemDto
                {
                    Key = "loc:mutable-1",
                    LocalItemId = "mutable-1",
                    DisplayText = "2 dl mjlk",
                    Name = "2 dl mjlk",
                    IsLocalOnly = true,
                    CanMutateLocally = true
                },
                new ShoppingWasmItemDto
                {
                    Key = "loc:submitted-2",
                    LocalItemId = "submitted-2",
                    DisplayText = "1 pkt kaffe",
                    Name = "1 pkt kaffe",
                    IsLocalOnly = true,
                    CanMutateLocally = true
                },
                new ShoppingWasmItemDto
                {
                    Key = "srv:3",
                    ServerItemId = 3,
                    DisplayText = "Smör",
                    Name = "Smör",
                    IsLocalOnly = false,
                    CanMutateLocally = false
                }
            ]
        };

        JSInterop.Setup<ShoppingWasmStateDto>("phewShoppingWasm.init", _ => true)
            .SetResult(initialState);

        var cut = RenderComponent<ShoppingListPage>();
        var menuButtons = cut.FindAll(".shopping-row-menu-btn");
        menuButtons.Count.Should().Be(3);

        // Previously synchronized item offline has its overflow button disabled instead of presenting a menu of only disabled actions
        menuButtons.ElementAt(2).HasAttribute("disabled").Should().BeTrue();

        // Open menu for mutable local item: Edit & Delete enabled; Move up & Move down disabled
        menuButtons.ElementAt(0).Click();
        cut.Find(".shopping-move-up-btn").HasAttribute("disabled").Should().BeTrue();
        cut.Find(".shopping-move-down-btn").HasAttribute("disabled").Should().BeTrue();
        cut.Find(".shopping-menu-edit-btn").HasAttribute("disabled").Should().BeFalse();
        cut.Find(".shopping-menu-delete-btn").HasAttribute("disabled").Should().BeFalse();

        // Open menu for submitted local item (in-flight/uncertain): Edit & Delete remain enabled via safe follow-up ops
        cut.FindAll(".shopping-row-menu-btn").ElementAt(1).Click();
        cut.Find(".shopping-move-up-btn").HasAttribute("disabled").Should().BeTrue();
        cut.Find(".shopping-move-down-btn").HasAttribute("disabled").Should().BeTrue();
        cut.Find(".shopping-menu-edit-btn").HasAttribute("disabled").Should().BeFalse();
        cut.Find(".shopping-menu-delete-btn").HasAttribute("disabled").Should().BeFalse();
    }

    [Fact]
    public void TodoPage_OfflineLocalRowMenu_ShowsEditAndDeleteWithoutMove_OnlyWhenCanMutateLocally()
    {
        var initialState = new TodoWasmStateDto
        {
            HasSnapshot = true,
            BrowserOnline = false,
            ServerReachable = false,
            PendingCount = 2,
            Lists =
            [
                new TodoListDto
                {
                    Id = 1,
                    Name = "Hemma",
                    Items =
                    [
                        new TodoItemDto
                        {
                            Id = -1,
                            TodoListId = 1,
                            Title = "Lokal uppgift",
                            IsLocalOnly = true,
                            LocalItemId = "todo_loc_1",
                            CanMutateLocally = true,
                            SortOrder = 1
                        },
                        new TodoItemDto
                        {
                            Id = -2,
                            TodoListId = 1,
                            Title = "Synkande uppgift",
                            IsLocalOnly = true,
                            LocalItemId = "todo_loc_2",
                            CanMutateLocally = false,
                            SortOrder = 2
                        }
                    ]
                }
            ]
        };

        JSInterop.Setup<TodoWasmStateDto>("phewTodoWasm.init", _ => true)
            .SetResult(initialState);

        var cut = RenderComponent<TodoPage>(p => p.Add(x => x.ListId, 1));
        // Only the mutable local item should have an enabled row menu button offline
        var menuButtons = cut.FindAll(".todo-task-menu-btn:not([disabled])");
        menuButtons.Count.Should().Be(1);

        menuButtons.ElementAt(0).Click();
        cut.FindAll(".todo-move-up-btn").Should().BeEmpty();
        cut.FindAll(".todo-move-down-btn").Should().BeEmpty();
        cut.FindAll(".todo-edit-task-btn").Count.Should().Be(1);
        cut.FindAll(".todo-delete-task-btn").Count.Should().Be(1);
    }

    [Fact]
    public void TodoPage_EmptyAndCompletedStates_RenderSuppliedSvgIllustrations()
    {
        // State A: No active lists
        JSInterop.Setup<TodoWasmStateDto>("phewTodoWasm.init", _ => true)
            .SetResult(new TodoWasmStateDto { HasSnapshot = true, Lists = new() });
        var noListsCut = RenderComponent<TodoPage>();
        noListsCut.WaitForAssertion(() =>
        {
            var img = noListsCut.Find("img.shopping-empty-illustration");
            img.GetAttribute("src").Should().Be("/images/illustrations/todo-no-lists.svg");
            noListsCut.Markup.Should().Contain("Vad vill ni få gjort?");
        });

        // State B: Empty selected list
        JSInterop.Setup<TodoWasmStateDto>("phewTodoWasm.init", _ => true)
            .SetResult(new TodoWasmStateDto
            {
                HasSnapshot = true,
                Lists = new() { new TodoListDto { Id = 1, Name = "Tom", Items = new() } }
            });
        var emptyListCut = RenderComponent<TodoPage>(p => p.Add(x => x.ListId, 1));
        emptyListCut.WaitForAssertion(() =>
        {
            var img = emptyListCut.Find("img.shopping-empty-illustration");
            img.GetAttribute("src").Should().Be("/images/illustrations/todo-empty-list.svg");
            emptyListCut.Markup.Should().Contain("Vad ska göras?");
            emptyListCut.FindAll(".todo-detail-progress-track").Should().BeEmpty("empty list must not show progress bar");
        });

        // State C: All tasks completed
        JSInterop.Setup<TodoWasmStateDto>("phewTodoWasm.init", _ => true)
            .SetResult(new TodoWasmStateDto
            {
                HasSnapshot = true,
                Lists = new()
                {
                    new TodoListDto
                    {
                        Id = 2,
                        Name = "Klar",
                        Items = new()
                        {
                            new TodoItemDto { Id = 1, TodoListId = 2, Title = "Fixat", IsCompleted = true, SortOrder = 1 }
                        }
                    }
                }
            });
        var completedCut = RenderComponent<TodoPage>(p => p.Add(x => x.ListId, 2));
        completedCut.WaitForAssertion(() =>
        {
            var img = completedCut.Find("img.shopping-empty-illustration");
            img.GetAttribute("src").Should().Be("/images/illustrations/todo-completed.svg");
            completedCut.Markup.Should().Contain("Allt är klart!");
            completedCut.Find(".todo-completed-section").Should().NotBeNull();
        });
    }

    [Fact]
    public void TodoPage_OnlinePendingTask_HidesLocalBadge_AndCreateFormHidesDuplicateCancel()
    {
        JSInterop.Setup<TodoWasmStateDto>("phewTodoWasm.init", _ => true)
            .SetResult(new TodoWasmStateDto
            {
                HasSnapshot = true,
                BrowserOnline = true,
                ServerReachable = true,
                Lists = new()
                {
                    new TodoListDto
                    {
                        Id = 1,
                        Name = "Hemma",
                        Items = new()
                        {
                            new TodoItemDto { Id = -1, TodoListId = 1, Title = "Online-optimistisk", IsLocalOnly = true, IsOfflinePending = false, LocalItemId = "loc_1", CanMutateLocally = true }
                        }
                    },
                    new TodoListDto { Id = 2, Name = "Arkiverad", IsArchived = true }
                }
            });

        // Overview: archived count and single Avbryt in create form
        var overviewCut = RenderComponent<TodoPage>();
        overviewCut.WaitForAssertion(() =>
        {
            overviewCut.Find("#todo-archive-entry-btn").TextContent.Should().Contain("Arkiverade listor (1)");
        });

        overviewCut.Find("#todo-new-list-toggle-btn").Click();
        overviewCut.WaitForAssertion(() =>
        {
            overviewCut.FindAll("#todo-new-list-toggle-btn").Should().BeEmpty("header cancel button must be hidden when create form is open");
            overviewCut.FindAll(".todo-create-list-panel button").Count(b => b.TextContent.Trim() == "Avbryt").Should().Be(1);
        });

        // Detail: online optimistic item must NOT show Lokal badge
        var detailCut = RenderComponent<TodoPage>(p => p.Add(x => x.ListId, 1));
        detailCut.WaitForAssertion(() =>
        {
            detailCut.FindAll(".todo-task-row").Should().HaveCount(1);
            detailCut.FindAll(".shopping-local-badge").Should().BeEmpty();
        });
    }

    [Fact]
    public void TodoPage_ArchiveLocationChanged_UpdatesViewImmediately_AndEmptyArchiveShowsReadOnlyState()
    {
        JSInterop.Setup<TodoWasmStateDto>("phewTodoWasm.init", _ => true)
            .SetResult(new TodoWasmStateDto
            {
                HasSnapshot = true,
                BrowserOnline = true,
                ServerReachable = true,
                Lists = new()
                {
                    new TodoListDto { Id = 1, Name = "Aktiv" },
                    new TodoListDto { Id = 2, Name = "Tom Arkiverad", IsArchived = true, Items = new() }
                }
            });

        var nav = Services.GetRequiredService<Microsoft.AspNetCore.Components.NavigationManager>();
        var cut = RenderComponent<TodoPage>();
        cut.WaitForAssertion(() => cut.Find("#todo-archive-entry-btn").Should().NotBeNull());

        // Single-tap navigation to /todo/archived updates TodoPage via LocationChanged
        cut.Find("#todo-archive-entry-btn").Click();
        nav.Uri.Should().EndWith("/todo/archived");
        cut.WaitForAssertion(() =>
        {
            cut.Find("h1").TextContent.Trim().Should().Be("Arkiverade listor");
            cut.Find("#todo-back-to-overview-btn").Should().NotBeNull();
        });

        // Single-tap back to /todo
        cut.Find("#todo-back-to-overview-btn").Click();
        nav.Uri.Should().EndWith("/todo");
        cut.WaitForAssertion(() => cut.Find("h1").TextContent.Trim().Should().Be("Att göra"));

        // Empty archived list detail shows read-only empty state (TODO-UX-6.4)
        var archivedDetailCut = RenderComponent<TodoPage>(p => p.Add(x => x.ListId, 2));
        archivedDetailCut.WaitForAssertion(() =>
        {
            archivedDetailCut.Find(".todo-archived-empty-state").TextContent.Should().Contain("Inga uppgifter");
            archivedDetailCut.Find(".todo-archived-empty-state").TextContent.Should().Contain("Den här arkiverade listan innehåller inga uppgifter.");
            archivedDetailCut.Markup.Should().NotContain("Vad ska göras?");
        });
    }

    [Fact]
    public void MainLayout_RoutineOnlineMutations_DoNotShowGlobalSyncBanner()
    {
        var connectivity = Services.GetRequiredService<ConnectivityService>();
        var cut = RenderComponent<MainLayout>();

        cut.FindAll("#wasm-connectivity-banner").Should().BeEmpty();

        // Routine online Shopping List check/uncheck (optimistic outbox 0 -> 1 -> syncing -> 0)
        connectivity.UpdateModuleSyncState("shopping", isSyncing: false, pendingCount: 1);
        cut.FindAll("#wasm-connectivity-banner").Should().BeEmpty();

        connectivity.UpdateModuleSyncState("shopping", isSyncing: true, pendingCount: 1);
        cut.FindAll("#wasm-connectivity-banner").Should().BeEmpty();

        connectivity.RecordSuccessfulSync(new DateTimeOffset(2026, 12, 7, 8, 0, 0, TimeSpan.Zero));
        connectivity.UpdateModuleSyncState("shopping", isSyncing: false, pendingCount: 0);
        cut.FindAll("#wasm-connectivity-banner").Should().BeEmpty();

        // Routine online Todo complete & reopen + follow-up SSE refresh
        connectivity.UpdateModuleSyncState("todo", isSyncing: false, pendingCount: 1);
        connectivity.UpdateModuleSyncState("todo", isSyncing: true, pendingCount: 1);
        connectivity.RecordSuccessfulSync(new DateTimeOffset(2026, 12, 7, 8, 1, 0, TimeSpan.Zero));
        connectivity.UpdateModuleSyncState("todo", isSyncing: false, pendingCount: 0);
        connectivity.UpdateModuleSyncState("todo", isSyncing: true, pendingCount: 0);
        connectivity.UpdateModuleSyncState("todo", isSyncing: false, pendingCount: 0);

        cut.FindAll("#wasm-connectivity-banner").Should().BeEmpty();
        connectivity.BannerState.Kind.Should().Be(ConnectivityBannerKind.Hidden);
        connectivity.TransientStatusMessage.Should().BeNull();
    }

    [Fact]
    public void MainLayout_BackgroundAndInitialRefreshes_RemainSilent()
    {
        var connectivity = Services.GetRequiredService<ConnectivityService>();
        var cut = RenderComponent<MainLayout>();

        // Initial startup snapshot fetches
        connectivity.UpdateModuleSyncState("shopping", isSyncing: true, pendingCount: 0);
        cut.FindAll("#wasm-connectivity-banner").Should().BeEmpty();
        connectivity.RecordSuccessfulSync(new DateTimeOffset(2026, 12, 7, 8, 5, 0, TimeSpan.Zero));
        connectivity.UpdateModuleSyncState("shopping", isSyncing: false, pendingCount: 0);
        cut.FindAll("#wasm-connectivity-banner").Should().BeEmpty();

        // SSE / visibility-driven background refreshes
        connectivity.UpdateModuleSyncState("todo", isSyncing: true, pendingCount: 0);
        connectivity.UpdateModuleSyncState("calendar", isSyncing: true, pendingCount: 0);
        cut.FindAll("#wasm-connectivity-banner").Should().BeEmpty();

        connectivity.UpdateModuleSyncState("todo", isSyncing: false, pendingCount: 0);
        connectivity.UpdateModuleSyncState("calendar", isSyncing: false, pendingCount: 0);
        cut.FindAll("#wasm-connectivity-banner").Should().BeEmpty();
    }

    [Fact]
    public void MainLayout_OfflineToOnlineRecovery_WithoutPendingOperations_SimplyDismissesBanner()
    {
        var connectivity = Services.GetRequiredService<ConnectivityService>();
        var cut = RenderComponent<MainLayout>();

        connectivity.UpdateBrowserOnline(false);
        cut.WaitForAssertion(() =>
        {
            var banner = cut.Find("#wasm-connectivity-banner");
            banner.ClassList.Should().Contain("is-offline");
            banner.ClassList.Should().Contain("is-persistent");
        });

        // Reconnect with zero pending operations: dismiss banner directly with no transient success text
        connectivity.UpdateBrowserOnline(true);
        connectivity.UpdateServerReachable(true);
        cut.WaitForAssertion(() => cut.FindAll("#wasm-connectivity-banner").Should().BeEmpty());

        // Follow-up background snapshot refresh after reconnect stays silent
        connectivity.UpdateModuleSyncState("shopping", isSyncing: true, pendingCount: 0);
        connectivity.UpdateModuleSyncState("shopping", isSyncing: false, pendingCount: 0);
        cut.FindAll("#wasm-connectivity-banner").Should().BeEmpty();
        connectivity.TransientStatusMessage.Should().BeNull();
    }

    [Fact]
    public void MainLayout_OfflineToOnlineRecovery_WithPendingOperations_ShowsTransientBannerAndSurvivesSseRefresh()
    {
        var connectivity = Services.GetRequiredService<ConnectivityService>();
        var cut = RenderComponent<MainLayout>();

        connectivity.UpdateBrowserOnline(false);
        connectivity.UpdateModuleSyncState("todo", isSyncing: false, pendingCount: 1);

        cut.WaitForAssertion(() =>
        {
            var banner = cut.Find("#wasm-connectivity-banner");
            banner.ClassList.Should().Contain("is-offline");
            banner.ClassList.Should().Contain("is-persistent");
            banner.GetAttribute("role").Should().Be("status");
        });

        // Reconnect with pending offline work
        connectivity.UpdateBrowserOnline(true);
        connectivity.UpdateServerReachable(true);
        cut.WaitForAssertion(() =>
        {
            var banner = cut.Find("#wasm-connectivity-banner");
            banner.ClassList.Should().Contain("is-syncing");
            banner.ClassList.Should().Contain("is-transient");
            banner.TextContent.Should().Contain("Synkroniserar 1 ändring");
        });

        connectivity.UpdateModuleSyncState("todo", isSyncing: true, pendingCount: 1);
        connectivity.UpdateModuleSyncState("todo", isSyncing: false, pendingCount: 0);
        cut.WaitForAssertion(() =>
        {
            var banner = cut.Find("#wasm-connectivity-banner");
            banner.ClassList.Should().Contain("is-synced");
            banner.ClassList.Should().Contain("is-transient");
            banner.TextContent.Should().Contain("Ändringar synkroniserade");
        });

        // Immediate SSE refresh after sync must not flash "Synkroniserar…" or wipe the confirmation
        connectivity.UpdateModuleSyncState("todo", isSyncing: true, pendingCount: 0);
        connectivity.UpdateModuleSyncState("todo", isSyncing: false, pendingCount: 0);
        var persistedConfirmation = cut.Find("#wasm-connectivity-banner");
        persistedConfirmation.ClassList.Should().Contain("is-synced");
        persistedConfirmation.TextContent.Should().Contain("Ändringar synkroniserade");
    }

    [Fact]
    public void MainLayout_FailedOrPartiallyCompletedRecovery_DoesNotShowSuccessBanner()
    {
        var connectivity = Services.GetRequiredService<ConnectivityService>();
        var cut = RenderComponent<MainLayout>();

        // 1. Offline with 2 pending ops -> reconnect -> HTTP error leaves 1 op pending
        connectivity.UpdateBrowserOnline(false);
        connectivity.UpdateModuleSyncState("shopping", isSyncing: false, pendingCount: 2);
        connectivity.UpdateBrowserOnline(true);
        connectivity.UpdateServerReachable(true);
        connectivity.UpdateModuleSyncState("shopping", isSyncing: true, pendingCount: 2);
        connectivity.UpdateModuleSyncState("shopping", isSyncing: false, pendingCount: 1, lastSyncError: "Kunde inte synkronisera med servern just nu.");

        cut.WaitForAssertion(() =>
        {
            var banner = cut.Find("#wasm-connectivity-banner");
            banner.ClassList.Should().Contain("is-error");
            banner.ClassList.Should().Contain("is-persistent");
            banner.GetAttribute("role").Should().Be("alert");
            banner.TextContent.Should().Contain("Kunde inte synkronisera");
        });
        connectivity.TransientStatusMessage.Should().BeNull();

        // 2. Remaining op is rejected into unresolved conflicts (pending -> 0, unresolvedConflictCount -> 1): no false success
        connectivity.UpdateModuleSyncState("shopping", isSyncing: false, pendingCount: 0, lastSyncError: null, unresolvedConflictCount: 1);
        cut.WaitForAssertion(() => cut.FindAll("#wasm-connectivity-banner").Should().BeEmpty());
        connectivity.TransientStatusMessage.Should().BeNull();

        // 3. Offline with 1 pending op -> reconnect -> drops offline again mid-sync: returns to Offline, no success
        connectivity.UpdateModuleSyncState("shopping", isSyncing: false, pendingCount: 0, lastSyncError: null, unresolvedConflictCount: 0);
        connectivity.UpdateBrowserOnline(false);
        connectivity.UpdateModuleSyncState("todo", isSyncing: false, pendingCount: 1);
        connectivity.UpdateBrowserOnline(true);
        connectivity.UpdateServerReachable(true);
        connectivity.UpdateModuleSyncState("todo", isSyncing: true, pendingCount: 1);
        connectivity.UpdateServerReachable(false);

        cut.WaitForAssertion(() =>
        {
            var banner = cut.Find("#wasm-connectivity-banner");
            banner.ClassList.Should().Contain("is-offline");
            banner.TextContent.Should().Contain("1 väntande");
        });
        connectivity.TransientStatusMessage.Should().BeNull();
    }

    [Fact]
    public void ConnectivityService_MultipleModulesSynchronizingInSameRecoverySession_ShowsSingleSuccessBanner()
    {
        var connectivity = new ConnectivityService();
        var syncedBannerEmissions = 0;
        ConnectivityBannerKind lastKind = ConnectivityBannerKind.Hidden;
        connectivity.OnChanged += () =>
        {
            var currentKind = connectivity.BannerState.Kind;
            if (currentKind == ConnectivityBannerKind.Synced && lastKind != ConnectivityBannerKind.Synced)
            {
                syncedBannerEmissions++;
            }
            lastKind = currentKind;
        };

        // Queue offline changes across Shopping, Todo and Calendar
        connectivity.UpdateBrowserOnline(false);
        connectivity.UpdateModuleSyncState("shopping", isSyncing: false, pendingCount: 2);
        connectivity.UpdateModuleSyncState("todo", isSyncing: false, pendingCount: 1);
        connectivity.UpdateModuleSyncState("calendar", isSyncing: false, pendingCount: 1);
        connectivity.PendingCount.Should().Be(4);
        connectivity.BannerState.Kind.Should().Be(ConnectivityBannerKind.Offline);

        // Connectivity returns
        connectivity.UpdateBrowserOnline(true);
        connectivity.UpdateServerReachable(true);
        connectivity.BannerState.Kind.Should().Be(ConnectivityBannerKind.Syncing);
        connectivity.BannerState.Message.Should().Contain("4 ändringar");

        // Shopping syncs and finishes first: must NOT emit success while todo & calendar remain pending
        connectivity.UpdateModuleSyncState("shopping", isSyncing: true, pendingCount: 2);
        connectivity.UpdateModuleSyncState("shopping", isSyncing: false, pendingCount: 0);
        connectivity.BannerState.Kind.Should().Be(ConnectivityBannerKind.Syncing);
        connectivity.BannerState.Message.Should().Contain("2 ändringar");
        syncedBannerEmissions.Should().Be(0);

        // Todo syncs and finishes next: must NOT emit success while calendar remains pending
        connectivity.UpdateModuleSyncState("todo", isSyncing: true, pendingCount: 1);
        connectivity.UpdateModuleSyncState("todo", isSyncing: false, pendingCount: 0);
        connectivity.BannerState.Kind.Should().Be(ConnectivityBannerKind.Syncing);
        connectivity.BannerState.Message.Should().Contain("1 ändring");
        syncedBannerEmissions.Should().Be(0);

        // Calendar syncs and finishes last: emit ONE single success confirmation
        connectivity.UpdateModuleSyncState("calendar", isSyncing: true, pendingCount: 1);
        connectivity.UpdateModuleSyncState("calendar", isSyncing: false, pendingCount: 0);
        connectivity.BannerState.Kind.Should().Be(ConnectivityBannerKind.Synced);
        connectivity.BannerState.Message.Should().Be("Ändringar synkroniserade");
        syncedBannerEmissions.Should().Be(1);

        // Follow-up background refreshes across modules must NOT emit additional success banners
        connectivity.UpdateModuleSyncState("shopping", isSyncing: true, pendingCount: 0);
        connectivity.UpdateModuleSyncState("shopping", isSyncing: false, pendingCount: 0);
        connectivity.UpdateModuleSyncState("todo", isSyncing: true, pendingCount: 0);
        connectivity.UpdateModuleSyncState("todo", isSyncing: false, pendingCount: 0);
        syncedBannerEmissions.Should().Be(1);
    }

    private sealed class StubHttpMessageHandler : HttpMessageHandler
    {
        public int MutationCount { get; private set; }
        private readonly Dictionary<string, Func<object>> _getRoutes = new(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, Func<HttpRequestMessage, Task<HttpResponseMessage>>> _postRoutes = new(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, Func<HttpRequestMessage, Task<HttpResponseMessage>>> _putRoutes = new(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, Func<HttpRequestMessage, Task<HttpResponseMessage>>> _deleteRoutes = new(StringComparer.OrdinalIgnoreCase);

        public void MapGet(string pathPrefix, Func<object> factory) => _getRoutes[pathPrefix] = factory;
        public void MapPost(string pathPrefix, Func<HttpRequestMessage, Task<HttpResponseMessage>> handler) => _postRoutes[pathPrefix] = handler;
        public void MapPut(string pathPrefix, Func<HttpRequestMessage, Task<HttpResponseMessage>> handler) => _putRoutes[pathPrefix] = handler;
        public void MapDelete(string pathPrefix, Func<HttpRequestMessage, Task<HttpResponseMessage>> handler) => _deleteRoutes[pathPrefix] = handler;

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var path = request.RequestUri?.AbsolutePath ?? string.Empty;
            if (request.Method != HttpMethod.Get) MutationCount++;
            if (request.Method == HttpMethod.Get && _getRoutes.TryGetValue(path, out var factory))
            {
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = JsonContent.Create(factory())
                });
            }

            if (request.Method == HttpMethod.Post && _postRoutes.TryGetValue(path, out var postHandler))
            {
                return postHandler(request);
            }

            if (request.Method == HttpMethod.Put && _putRoutes.TryGetValue(path, out var putHandler))
            {
                return putHandler(request);
            }

            if (request.Method == HttpMethod.Delete && _deleteRoutes.TryGetValue(path, out var deleteHandler))
            {
                return deleteHandler(request);
            }

            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("{}", System.Text.Encoding.UTF8, "application/json")
            });
        }
    }

    private sealed class DelegateHttpMessageHandler(Func<HttpRequestMessage, Task<HttpResponseMessage>> handler) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            => handler(request);
    }

    private sealed class InMemoryTier2JsRuntime(Dictionary<string, string> store) : IJSRuntime
    {
        public ValueTask<TValue> InvokeAsync<TValue>(string identifier, object?[]? args)
            => InvokeAsync<TValue>(identifier, CancellationToken.None, args);

        public ValueTask<TValue> InvokeAsync<TValue>(string identifier, CancellationToken cancellationToken, object?[]? args)
        {
            if (identifier == "phewTier2Store.getSnapshot" && args is { Length: >= 1 } && args[0] is string getKey)
            {
                if (store.TryGetValue(getKey, out var json))
                {
                    return ValueTask.FromResult(System.Text.Json.JsonSerializer.Deserialize<TValue>(json)!);
                }
                return ValueTask.FromResult(default(TValue)!);
            }

            if (identifier == "phewTier2Store.saveSnapshot" && args is { Length: >= 2 } && args[0] is string setKey)
            {
                store[setKey] = System.Text.Json.JsonSerializer.Serialize(args[1]);
                return ValueTask.FromResult(default(TValue)!);
            }

            return ValueTask.FromResult(default(TValue)!);
        }
    }

    [Fact]
    public void ShoppingListPage_EmptyAndAllCompletedStates_UseDistinctApprovedIllustrationsAndCopy()
    {
        // State A: Snapshot exists with 0 items
        JSInterop.Setup<ShoppingWasmStateDto>("phewShoppingWasm.init", _ => true)
            .SetResult(new ShoppingWasmStateDto
            {
                HasSnapshot = true,
                BrowserOnline = true,
                ServerReachable = true
            });

        var emptyCut = RenderComponent<ShoppingListPage>();
        emptyCut.WaitForAssertion(() =>
        {
            emptyCut.Markup.Should().Contain("Vad behöver ni handla?");
            emptyCut.Markup.Should().Contain("/images/illustrations/shopping-empty.svg");
            emptyCut.Markup.Should().NotContain("Allt är handlat!");
            emptyCut.FindAll("#shopping-header-more-btn").Should().BeEmpty();
        });

        // State B: Snapshot exists with only checked items
        JSInterop.Setup<ShoppingWasmStateDto>("phewShoppingWasm.init", _ => true)
            .SetResult(new ShoppingWasmStateDto
            {
                HasSnapshot = true,
                BrowserOnline = true,
                ServerReachable = true,
                CheckedItems =
                [
                    new ShoppingWasmItemDto
                    {
                        Key = "srv:10",
                        ServerItemId = 10,
                        Name = "Mjölk",
                        DisplayText = "1,5 l mjölk",
                        IsChecked = true
                    }
                ]
            });

        var doneCut = RenderComponent<ShoppingListPage>();
        doneCut.WaitForAssertion(() =>
        {
            doneCut.Markup.Should().Contain("Allt är handlat!");
            doneCut.Markup.Should().Contain("Inget kvar på inköpslistan.");
            doneCut.Markup.Should().Contain("/images/illustrations/shopping-completed.svg");
            doneCut.Find(".shopping-checked-title").TextContent.Trim().Should().Be("Klart (1)");
            doneCut.Find(".shopping-clear-checked-btn").TextContent.Trim().Should().Be("Rensa klara");
        });
    }

    [Fact]
    public void ShoppingListPage_HeaderOverflow_InlineEdit_AndShoppingMode_PreserveInteractionModel()
    {
        JSInterop.Setup<ShoppingWasmStateDto>("phewShoppingWasm.init", _ => true)
            .SetResult(new ShoppingWasmStateDto
            {
                HasSnapshot = true,
                BrowserOnline = true,
                ServerReachable = true,
                UncheckedItems =
                [
                    new ShoppingWasmItemDto
                    {
                        Key = "srv:1",
                        ServerItemId = 1,
                        Quantity = 1.5m,
                        Unit = "l",
                        Name = "mjölk",
                        DisplayText = "1,5 l mjölk"
                    }
                ]
            });

        var cut = RenderComponent<ShoppingListPage>();
        cut.WaitForAssertion(() =>
        {
            cut.Find("#shopping-manual-input").GetAttribute("placeholder").Should().Be("T.ex. 1,5 l mjölk");
            cut.Find("#shopping-add-manual-btn").GetAttribute("aria-label").Should().Be("Lägg till vara");
            cut.FindAll("input[type='checkbox']").Should().BeEmpty();
            cut.Find(".shopping-section-header").TextContent.Trim().Should().Be("Att handla");
            cut.Find("#shopping-recipe-toggle-btn").TextContent.Should().Contain("Från recept");
            cut.Find("#shopping-weekly-menu-btn").TextContent.Should().Contain("Från veckomeny");
        });

        // Header overflow menu exposes Töm hela listan
        cut.Find("#shopping-header-more-btn").Click();
        cut.Find("#shopping-clear-all-menu-btn").TextContent.Should().Contain("Töm hela listan");

        // Inline edit renders persistent labels Vara, Mängd, Enhet without redundant placeholders on Mängd/Enhet
        cut.Find(".shopping-row-menu-btn").Click();
        cut.Find(".shopping-menu-edit-btn").Click();
        cut.Find(".shopping-edit-panel").TextContent.Should().Contain("Vara");
        cut.Find(".shopping-edit-panel").TextContent.Should().Contain("Mängd");
        cut.Find(".shopping-edit-panel").TextContent.Should().Contain("Enhet");
        cut.Find(".shopping-edit-qty").HasAttribute("placeholder").Should().BeFalse();
        cut.Find(".shopping-edit-unit").HasAttribute("placeholder").Should().BeFalse();
        cut.Find(".shopping-cancel-edit-btn").Click();

        // Shopping mode hides Att handla, import buttons & header overflow, retains manual entry, drag handle & Avsluta exit action
        cut.Find("#shopping-enter-mode-btn").Click();
        cut.Find(".shopping-mode-topbar").TextContent.Should().Contain("1 kvar att handla");
        cut.Find("#shopping-exit-mode-btn").TextContent.Trim().Should().Be("Avsluta");
        cut.Find("#shopping-exit-mode-btn").GetAttribute("aria-label").Should().Be("Avsluta handlingsläge");
        cut.FindAll(".shopping-section-header").Should().BeEmpty();
        cut.FindAll("#shopping-recipe-toggle-btn").Should().BeEmpty();
        cut.FindAll("#shopping-weekly-menu-btn").Should().BeEmpty();
        cut.Find("#shopping-manual-input").Should().NotBeNull();
        cut.Find(".shopping-drag-handle").Should().NotBeNull();
    }

    [Fact]
    public void ShoppingListPage_ConflictDisclosure_CollapsedByDefault_AndSupportsIndividualAndBulkAck()
    {
        var twoConflictsState = new ShoppingWasmStateDto
        {
            HasSnapshot = true,
            BrowserOnline = true,
            ServerReachable = true,
            Conflicts =
            [
                new ShoppingWasmConflictDto
                {
                    ReviewId = "rev-1",
                    Outcome = "conflict_merged_item",
                    Message = "Varan \"Test\" slogs ihop med en befintlig vara på servern."
                },
                new ShoppingWasmConflictDto
                {
                    ReviewId = "rev-2",
                    Outcome = "conflict_quantity_changed",
                    Message = "Mängden eller namnet för \"Testeli\" ändrades på servern."
                }
            ]
        };

        JSInterop.Setup<ShoppingWasmStateDto>("phewShoppingWasm.init", _ => true)
            .SetResult(twoConflictsState);

        var cut = RenderComponent<ShoppingListPage>();
        cut.WaitForAssertion(() =>
        {
            var toggle = cut.Find("#shopping-conflict-toggle-btn");
            toggle.GetAttribute("aria-expanded").Should().Be("false");
            toggle.TextContent.Should().Contain("Offlineändringar att granska");
            toggle.TextContent.Should().Contain("2 ändringar behöver granskas");
            cut.FindAll("#shopping-conflict-details").Should().BeEmpty();
        });

        // Expand shows individual OK actions and bulk action
        cut.Find("#shopping-conflict-toggle-btn").Click();
        cut.Find("#shopping-conflict-toggle-btn").GetAttribute("aria-expanded").Should().Be("true");
        cut.FindAll(".shopping-conflict-ack-btn").Count.Should().Be(2);
        cut.FindAll(".shopping-conflict-ack-btn").Select(b => b.TextContent.Trim()).Should().AllBe("OK");
        cut.Find("#shopping-conflict-ack-all-btn").TextContent.Trim().Should().Be("Markera alla som lästa");

        // Collapse does not acknowledge
        cut.Find("#shopping-conflict-toggle-btn").Click();
        cut.Find("#shopping-conflict-toggle-btn").GetAttribute("aria-expanded").Should().Be("false");
        cut.FindAll("#shopping-conflict-details").Should().BeEmpty();

        // Re-expand and bulk acknowledge
        cut.Find("#shopping-conflict-toggle-btn").Click();
        JSInterop.Setup<ShoppingWasmStateDto>("phewShoppingWasm.dismissAllConflicts")
            .SetResult(new ShoppingWasmStateDto
            {
                HasSnapshot = true,
                BrowserOnline = true,
                ServerReachable = true,
                Conflicts = []
            });
        cut.Find("#shopping-conflict-ack-all-btn").Click();
        cut.WaitForAssertion(() =>
        {
            cut.FindAll("#shopping-conflict-banner").Should().BeEmpty();
        });
    }

    [Fact]
    public void CookingModePage_ExitAction_UsesShoppingModeExitStyling()
    {
        var cut = RenderComponent<CookingModePage>(p => p.Add(x => x.Id, 10));
        cut.WaitForAssertion(() =>
        {
            var exitBtn = cut.Find("#cooking-exit-btn");
            exitBtn.TextContent.Should().Contain("Avsluta");
            exitBtn.ClassList.Should().Contain("shopping-contextual-action-btn");
            exitBtn.ClassList.Should().Contain("shopping-mode-exit-btn");
            exitBtn.ClassList.Should().Contain("cooking-exit-btn");
            exitBtn.ClassList.Should().NotContain("btn-secondary-custom");
        });
    }

    private const string RatingsPath = "/api/v1/recipes/10/ratings";

    private IRenderedComponent<RecipeRatingModal> OpenRatings(Action close, Action<RecipeRatingSummary> changed)
    {
        // The third vote (5 stars) belongs to an inactive member.
        _httpHandler.MapGet(RatingsPath, () => new RecipeRatingModalDataDto(
            10, new RecipeRatingSummary(3, 3), [new(1, "Anna", 1), new(2, "Erik", 3), new(3, "Maja", null)]));
        var cut = RenderComponent<RecipeRatingModal>(p => p
            .Add(x => x.IsVisible, true).Add(x => x.RecipeId, 10)
            .Add(x => x.OnClose, EventCallback.Factory.Create(this, close))
            .Add(x => x.OnRatingChanged, EventCallback.Factory.Create(this, changed)));
        cut.WaitForAssertion(() => cut.FindAll(".rating-star-btn").Should().HaveCount(15));
        return cut;
    }

    [Theory]
    [InlineData(".rating-cancel")]
    [InlineData(".rating-modal-close")]
    [InlineData("FluentCancel")]
    public async Task RecipeRatingModal_DismissDiscardsDraftWithoutWrites(string action)
    {
        var closed = 0;
        var published = 0;
        var cut = OpenRatings(() => closed++, _ => published++);
        cut.FindAll(".rating-clear-btn").Should().HaveCount(2);
        cut.FindAll(".rating-clear-slot").Should().HaveCount(3);
        cut.Find(".rating-save").HasAttribute("disabled").Should().BeTrue();
        cut.Find("button[aria-label='Ta bort betyg för Anna']").Click();
        cut.Find(".rating-save").HasAttribute("disabled").Should().BeFalse();
        cut.Find("button[aria-label^='Ge Anna 1 av 5']").Click();
        cut.Find(".rating-save").HasAttribute("disabled").Should().BeTrue();
        cut.Find("button[aria-label^='Ge Maja 4 av 5']").Click();
        cut.Find("button[aria-label='Ta bort betyg för Maja']").Click();
        cut.Find(".rating-save").HasAttribute("disabled").Should().BeTrue();
        cut.Find("button[aria-label^='Ge Erik 5 av 5']").Click();
        if (action == "FluentCancel")
            await cut.Find("fluent-dialog").TriggerEventAsync("oncancel", EventArgs.Empty);
        else
            cut.Find(action).Click();
        closed.Should().Be(1);
        cut.SetParametersAndRender(p => p.Add(x => x.IsVisible, false));
        cut.SetParametersAndRender(p => p.Add(x => x.IsVisible, true));
        cut.WaitForAssertion(() => cut.Find("button[aria-label^='Ge Erik 3 av 5']").GetAttribute("aria-pressed").Should().Be("true"));
        _httpHandler.MutationCount.Should().Be(0);
        published.Should().Be(0);
    }

    [Fact]
    public async Task RecipeRatingModal_OnlySavesChangedMembersOnce_AndPublishesConfirmedSummary()
    {
        var closed = 0;
        var published = new List<RecipeRatingSummary>();
        var completion = new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
        Dictionary<int, int?>? sent = null;
        _httpHandler.MapPut(RatingsPath, async request =>
        {
            sent = await request.Content!.ReadFromJsonAsync<Dictionary<int, int?>>();
            return await completion.Task;
        });
        var cut = OpenRatings(() => closed++, published.Add);
        cut.Find("button[aria-label='Ta bort betyg för Anna']").Click();
        cut.Find("button[aria-label^='Ge Maja 4 av 5']").Click();
        await cut.InvokeAsync(() => Services.GetRequiredService<RealtimeEventService>().OnServerEvent("ratings", 42));
        cut.Find("button[aria-label^='Ge Maja 4 av 5']").GetAttribute("aria-pressed").Should().Be("true");
        cut.Find(".rating-modal-summary-score").TextContent.Should().Be("3,0");
        cut.Find(".rating-modal-summary-votes").TextContent.Should().Be("(3 röster)");
        _httpHandler.MutationCount.Should().Be(0);
        var saving = cut.Find(".rating-save").ClickAsync(new());
        cut.WaitForAssertion(() => cut.Find(".rating-save").HasAttribute("disabled").Should().BeTrue());
        cut.Find(".rating-cancel").HasAttribute("disabled").Should().BeTrue();
        await cut.Find("fluent-dialog").TriggerEventAsync("oncancel", EventArgs.Empty);
        cut.Find(".rating-save").Click();
        closed.Should().Be(0);
        published.Should().BeEmpty();
        var result = new RecipeRatingSummary(4, 3);
        completion.SetResult(new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = JsonContent.Create(new RecipeRatingModalDataDto(10, result,
                [new(1, "Anna", null), new(2, "Erik", 3), new(3, "Maja", 4)]))
        });
        await saving;
        sent.Should().BeEquivalentTo(new Dictionary<int, int?> { [1] = null, [3] = 4 });
        _httpHandler.MutationCount.Should().Be(1);
        published.Should().Equal(result);
        closed.Should().Be(1);
    }

    [Fact]
    public async Task RecipeRatingModal_SaveFailure_PreservesDraftUntilRetry()
    {
        var closed = 0;
        var published = new List<RecipeRatingSummary>();
        var cut = OpenRatings(() => closed++, published.Add);
        _httpHandler.MapPut(RatingsPath, _ => Task.FromResult(new HttpResponseMessage(HttpStatusCode.InternalServerError)));
        cut.Find("button[aria-label='Ta bort betyg för Anna']").Click();
        cut.Find("button[aria-label^='Ge Erik 5 av 5']").Click();
        await cut.Find(".rating-save").ClickAsync(new());
        cut.Find(".rating-modal-error").TextContent.Should().Contain("Kunde inte spara betygen");
        cut.FindAll(".rating-clear-btn").Should().HaveCount(1);
        cut.Find("button[aria-label^='Ge Erik 5 av 5']").GetAttribute("aria-pressed").Should().Be("true");
        cut.Find(".rating-save").HasAttribute("disabled").Should().BeFalse();
        closed.Should().Be(0);
        published.Should().BeEmpty();
        _httpHandler.MapPut(RatingsPath, _ => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = JsonContent.Create(new RecipeRatingModalDataDto(10, new RecipeRatingSummary(5, 2),
                [new(1, "Anna", null), new(2, "Erik", 5), new(3, "Maja", null)]))
        }));
        await cut.Find(".rating-save").ClickAsync(new());
        published.Should().Equal(new RecipeRatingSummary(5, 2));
        closed.Should().Be(1);
    }

    [Fact]
    public void TransientNotification_DoesNotReplayOnBackNavigation_AndAllowsIdenticalNewAction()
    {
        var notifications = Services.GetRequiredService<AppNotificationService>();
        var nav = Services.GetRequiredService<NavigationManager>();

        // 1. Save action enqueues one-time notification and navigates cleanly
        notifications.EnqueueTransientSuccess(
            "Receptet 'Korvstroganoff' har sparats i din receptbank och är redo att användas.",
            "Receptet har sparats!",
            "/recipes/10",
            "/recept/10");
        nav.NavigateTo("/recipes/10");

        var firstVisit = RenderComponent<RecipeDetailPage>(p => p.Add(x => x.Id, 10));
        firstVisit.WaitForAssertion(() =>
        {
            firstVisit.Markup.Should().Contain("Receptet har sparats!");
        });
        firstVisit.Dispose();

        // 2. Navigating to Cooking Mode and pressing Back (component recreated on /recipes/10) must NOT replay
        nav.NavigateTo("/recipes/10/cook");
        nav.NavigateTo("/recipes/10");

        var backVisit = RenderComponent<RecipeDetailPage>(p => p.Add(x => x.Id, 10));
        backVisit.WaitForAssertion(() =>
        {
            backVisit.Markup.Should().Contain("Korvstroganoff");
        });
        backVisit.Markup.Should().NotContain("Receptet har sparats!");
        backVisit.Dispose();

        // 3. Legacy query parameter in history must NOT replay
        nav.NavigateTo("/recipes/10?saved=true");
        var legacyQueryVisit = RenderComponent<RecipeDetailPage>(p => p.Add(x => x.Id, 10));
        legacyQueryVisit.WaitForAssertion(() =>
        {
            legacyQueryVisit.Markup.Should().Contain("Korvstroganoff");
        });
        legacyQueryVisit.Markup.Should().NotContain("Receptet har sparats!");
        legacyQueryVisit.Dispose();

        // 4. A genuinely new save action with identical text MUST still display once
        notifications.EnqueueTransientSuccess(
            "Receptet 'Korvstroganoff' har sparats i din receptbank och är redo att användas.",
            "Receptet har sparats!",
            "/recipes/10",
            "/recept/10");
        nav.NavigateTo("/recipes/10");

        var newSaveVisit = RenderComponent<RecipeDetailPage>(p => p.Add(x => x.Id, 10));
        newSaveVisit.WaitForAssertion(() =>
        {
            newSaveVisit.Markup.Should().Contain("Receptet har sparats!");
        });
    }

    [Fact]
    public void MainLayout_Navigation_DoesNotClearPendingNotificationsOrPersistentWarnings()
    {
        var notifications = Services.GetRequiredService<AppNotificationService>();
        var connectivity = Services.GetRequiredService<ConnectivityService>();
        var nav = Services.GetRequiredService<NavigationManager>();

        notifications.EnqueueTransientSuccess("Sparat", "Receptet har sparats!", "/recipes/10");
        connectivity.UpdateSyncState(isSyncing: false, pendingCount: 1, lastSyncError: "Synkroniseringen misslyckades", unresolvedConflictCount: 1);

        var layout = RenderComponent<MainLayout>(p => p.Add(x => x.Body, (RenderFragment)(_ => { })));
        nav.NavigateTo("/shopping-list");

        notifications.PendingTransientCount.Should().Be(1);
        connectivity.BannerState.IsVisible.Should().BeTrue();
        layout.Find("#wasm-connectivity-banner").Should().NotBeNull();
    }

    [Fact]
    public void ShoppingListPage_UrgentIndicator_RendersAccessibleIndicatorAndTogglesViaRowMenu()
    {
        JSInterop.Setup<ShoppingWasmStateDto>("phewShoppingWasm.init", _ => true)
            .SetResult(new ShoppingWasmStateDto
            {
                HasSnapshot = true,
                BrowserOnline = true,
                ServerReachable = true,
                UncheckedItems =
                [
                    new ShoppingWasmItemDto
                    {
                        Key = "srv:1",
                        ServerItemId = 1,
                        Name = "Mjölk",
                        DisplayText = "Mjölk",
                        IsUrgent = false
                    },
                    new ShoppingWasmItemDto
                    {
                        Key = "srv:2",
                        ServerItemId = 2,
                        Name = "Kaffe",
                        DisplayText = "Kaffe",
                        IsUrgent = true
                    }
                ],
                CheckedItems =
                [
                    new ShoppingWasmItemDto
                    {
                        Key = "srv:3",
                        ServerItemId = 3,
                        Name = "Smör",
                        DisplayText = "Smör",
                        IsChecked = true,
                        IsUrgent = true
                    }
                ]
            });

        var markUrgentInvocation = JSInterop.Setup<ShoppingWasmStateDto>("phewShoppingWasm.enqueueSetUrgent", "srv:1", true)
            .SetResult(new ShoppingWasmStateDto
            {
                HasSnapshot = true,
                BrowserOnline = true,
                ServerReachable = true,
                UncheckedItems =
                [
                    new ShoppingWasmItemDto
                    {
                        Key = "srv:1",
                        ServerItemId = 1,
                        Name = "Mjölk",
                        DisplayText = "Mjölk",
                        IsUrgent = true
                    },
                    new ShoppingWasmItemDto
                    {
                        Key = "srv:2",
                        ServerItemId = 2,
                        Name = "Kaffe",
                        DisplayText = "Kaffe",
                        IsUrgent = true
                    }
                ],
                CheckedItems =
                [
                    new ShoppingWasmItemDto
                    {
                        Key = "srv:3",
                        ServerItemId = 3,
                        Name = "Smör",
                        DisplayText = "Smör",
                        IsChecked = true,
                        IsUrgent = true
                    }
                ]
            });

        var clearUrgentInvocation = JSInterop.Setup<ShoppingWasmStateDto>("phewShoppingWasm.enqueueSetUrgent", "srv:2", false)
            .SetResult(new ShoppingWasmStateDto
            {
                HasSnapshot = true,
                BrowserOnline = true,
                ServerReachable = true,
                UncheckedItems =
                [
                    new ShoppingWasmItemDto
                    {
                        Key = "srv:1",
                        ServerItemId = 1,
                        Name = "Mjölk",
                        DisplayText = "Mjölk",
                        IsUrgent = true
                    },
                    new ShoppingWasmItemDto
                    {
                        Key = "srv:2",
                        ServerItemId = 2,
                        Name = "Kaffe",
                        DisplayText = "Kaffe",
                        IsUrgent = false
                    }
                ],
                CheckedItems =
                [
                    new ShoppingWasmItemDto
                    {
                        Key = "srv:3",
                        ServerItemId = 3,
                        Name = "Smör",
                        DisplayText = "Smör",
                        IsChecked = true,
                        IsUrgent = true
                    }
                ]
            });

        var cut = RenderComponent<ShoppingListPage>();
        cut.WaitForAssertion(() =>
        {
            var uncheckedRows = cut.FindAll(".shopping-unchecked-list .shopping-item-row");
            uncheckedRows.Count.Should().Be(2);

            // Unmarked item retains current appearance without urgent indicator
            uncheckedRows.ElementAt(0).QuerySelectorAll(".shopping-urgent-indicator").Should().BeEmpty();

            // Urgent item renders compact accessible indicator
            var indicator = uncheckedRows.ElementAt(1).QuerySelector(".shopping-urgent-indicator");
            indicator.Should().NotBeNull();
            indicator!.GetAttribute("role").Should().Be("img");
            indicator.GetAttribute("aria-label").Should().Be("Akut slut");
            indicator.GetAttribute("title").Should().Be("Akut slut");

            // Completed item does not prominently show urgent indicator
            cut.FindAll(".shopping-checked-list .shopping-urgent-indicator").Should().BeEmpty();
        });

        // Open menu on unmarked item -> "Markera som akut slut" -> invokes enqueueSetUrgent(srv:1, true)
        cut.FindAll(".shopping-unchecked-list .shopping-row-menu-btn").ElementAt(0).Click();
        var markBtn = cut.Find(".shopping-menu-urgent-btn");
        markBtn.TextContent.Should().Contain("Markera som akut slut");
        markBtn.Click();
        markUrgentInvocation.VerifyInvoke("phewShoppingWasm.enqueueSetUrgent");

        cut.WaitForAssertion(() =>
        {
            var uncheckedRows = cut.FindAll(".shopping-unchecked-list .shopping-item-row");
            uncheckedRows.ElementAt(0).QuerySelector(".shopping-urgent-indicator").Should().NotBeNull();
        });

        // Open menu on urgent item -> "Ta bort akut slut" -> invokes enqueueSetUrgent(srv:2, false)
        cut.FindAll(".shopping-unchecked-list .shopping-row-menu-btn").ElementAt(1).Click();
        var clearBtn = cut.Find(".shopping-menu-urgent-btn");
        clearBtn.TextContent.Should().Contain("Ta bort akut slut");
        clearBtn.Click();
        clearUrgentInvocation.VerifyInvoke("phewShoppingWasm.enqueueSetUrgent");

        cut.WaitForAssertion(() =>
        {
            var uncheckedRows = cut.FindAll(".shopping-unchecked-list .shopping-item-row");
            uncheckedRows.ElementAt(1).QuerySelectorAll(".shopping-urgent-indicator").Should().BeEmpty();
        });
    }
}
