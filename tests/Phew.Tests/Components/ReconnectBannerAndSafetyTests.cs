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
using Phew.Infrastructure.Services;
using Phew.Tests.Infrastructure;
using Phew.Web.Components.Layout;
using Phew.Web.Components.Pages;
using Phew.Web.Services;

namespace Phew.Tests.Components;

public class ReconnectBannerAndSafetyTests : TestContext
{
    private sealed class FixedLocalDateProvider : ILocalDateProvider
    {
        private readonly DateOnly _today;
        public FixedLocalDateProvider(DateOnly today) => _today = today;
        public DateOnly GetLocalToday() => _today;
        public void SetClientLocalDate(DateOnly clientDate) { }
    }

    private (TestDbContextFactory DbFactory, RecipeService RecipeService) SetupTestContext()
    {
        var dbFactory = new TestDbContextFactory();
        var imageStorage = new MockImageStorageService();
        var recipeService = new RecipeService(dbFactory, imageStorage, NullLogger<RecipeService>.Instance);
        var categoryService = new CategoryService(dbFactory, NullLogger<CategoryService>.Instance);
        var pantryMatcher = new PantryIngredientMatcher();
        var generator = new WeeklyMenuGenerator(new SeededRandomProvider(42), pantryMatcher);
        var weeklyMenuService = new WeeklyMenuService(dbFactory, generator, pantryMatcher, NullLogger<WeeklyMenuService>.Instance);
        var localDateProvider = new FixedLocalDateProvider(new DateOnly(2026, 11, 2));
        var calc = new ServingCalculator();
        var aggregator = new ShoppingListAggregator(calc);
        var parser = new SwedishIngredientParser();
        var notifier = new ShoppingListNotifier();
        var shoppingService = new ShoppingListService(dbFactory, aggregator, parser, notifier);

        Services.AddFluentUIComponents();
        Services.AddScoped<AppNotificationService>();
        Services.AddScoped<AppThemeService>();
        Services.AddSingleton<IDbContextFactory<AppDbContext>>(dbFactory);
        Services.AddSingleton<IImageStorageService>(imageStorage);
        Services.AddSingleton<ILocalDateProvider>(localDateProvider);
        Services.AddSingleton(recipeService);
        Services.AddSingleton(categoryService);
        Services.AddSingleton(pantryMatcher);
        Services.AddSingleton(generator);
        Services.AddSingleton(weeklyMenuService);
        Services.AddSingleton(calc);
        Services.AddSingleton(aggregator);
        Services.AddSingleton(parser);
        Services.AddSingleton(notifier);
        Services.AddSingleton(shoppingService);
        JSInterop.Mode = JSRuntimeMode.Loose;

        return (dbFactory, recipeService);
    }

    [Fact]
    public void MainLayout_ShouldRenderAccessibleReconnectStatusSurfaceBelowMobileHeader()
    {
        var (dbFactory, _) = SetupTestContext();
        using var _ = dbFactory;

        var cut = RenderComponent<MainLayout>();

        var topChrome = cut.Find(".app-main > .app-top-chrome");
        var header = topChrome.QuerySelector("header.app-mobile-header");
        var modal = topChrome.QuerySelector("#components-reconnect-modal");
        header.Should().NotBeNull();
        modal.Should().NotBeNull();
        modal!.GetAttribute("role").Should().Be("status");
        modal.GetAttribute("aria-live").Should().Be("polite");
        modal.GetAttribute("data-phew-reconnect-visible").Should().BeNull();

        modal.QuerySelector("[data-reconnect-text='retrying']")!.TextContent.Should().Be("Återansluter…");
        modal.QuerySelector("[data-reconnect-text='offline']")!.TextContent.Should().Be("Ingen nätverksanslutning");
        modal.QuerySelector("[data-reconnect-subtext='offline']")!.TextContent.Should().Be("Vi försöker igen när nätverket återkommer.");
        modal.QuerySelector("[data-reconnect-text='paused']")!.TextContent.Should().Be("Återställer sessionen…");
        modal.QuerySelector("[data-reconnect-text='failed']")!.TextContent.Should().Be("Kunde inte återansluta");
        modal.QuerySelector("[data-reconnect-subtext='failed']")!.TextContent.Should().Be("Du kan försöka igen eller ladda om sidan.");
        modal.QuerySelector("[data-reconnect-text='rejected']")!.TextContent.Should().Contain("Sessionen har upphört");

        modal.QuerySelector("[data-reconnect-action='retry']")!.TextContent.Should().Be("Försök igen");
        modal.QuerySelectorAll("[data-reconnect-action='reload']").Should().HaveCount(2);
    }

    [Fact]
    public async Task CookingMode_ShouldRenderClientSideActiveMarker()
    {
        var (dbFactory, recipeService) = SetupTestContext();
        using var _ = dbFactory;

        var recipe = await recipeService.CreateRecipeAsync(new Recipe
        {
            Title = "Testpasta",
            Servings = 4,
            ServingsUnit = "portioner",
            Ingredients = new List<Ingredient> { new() { Name = "Pasta", Quantity = 400, Unit = "g", RawText = "400 g Pasta" } },
            Instructions = new List<InstructionStep> { new() { StepNumber = 1, InstructionText = "Koka pastan." } }
        });

        var cut = RenderComponent<CookingMode>(p => p.Add(x => x.Id, recipe.Id));

        cut.WaitForAssertion(() =>
        {
            var container = cut.Find(".cooking-mode-container");
            container.GetAttribute("data-phew-cooking-active").Should().Be("true");
        });
    }

    [Fact]
    public void RecipeEdit_ShouldRenderDirtyOnInputMarker()
    {
        var (dbFactory, _) = SetupTestContext();
        using var _ = dbFactory;

        var cut = RenderComponent<RecipeEdit>();

        cut.WaitForAssertion(() =>
        {
            var sections = cut.Find(".recipe-edit-sections");
            sections.GetAttribute("data-phew-dirty-on-input").Should().Be("recipe-edit");
        });
    }
}
