using Phew.Core.Interfaces;
using Phew.Core.Models;
using Phew.Core.Services;
using Phew.Infrastructure.Services;

namespace Phew.Web.Api;

public static class RecipeAndHomeApiEndpoints
{
    public static void MapRecipeAndHomeApiEndpoints(this WebApplication app)
    {
        app.MapGet("/api/v1/home/dashboard", async (
            DateOnly? today,
            HttpContext httpContext,
            WeeklyMenuService weeklyMenuService,
            CalendarService calendarService,
            RecipeRatingService ratingService,
            ILocalDateProvider localDateProvider,
            CancellationToken ct) =>
        {
            ApiSecurityHelpers.SetNoStoreHeaders(httpContext.Response);
            var targetDate = today ?? localDateProvider.GetLocalToday();
            var week = CalendarWeek.FromDate(targetDate);

            var plannedMeal = await weeklyMenuService.GetTodaysPlannedMealAsync(targetDate, ct);
            var occurrences = await calendarService.GetOccurrencesAsync(week.WeekStartDate, week.WeekEndDate, ct);

            RecipeListItemDto? mealRecipeDto = null;
            if (plannedMeal.Recipe != null)
            {
                var summary = await ratingService.GetSummaryAsync(plannedMeal.Recipe.Id, ct);
                mealRecipeDto = MapSummary(plannedMeal.Recipe, summary);
            }

            return Results.Ok(new HomeDashboardDto
            {
                Today = targetDate,
                TodayMeal = new TodaysMealDto
                {
                    Date = plannedMeal.Date,
                    HasSavedMenu = plannedMeal.HasSavedMenu,
                    MenuStatus = plannedMeal.MenuStatus,
                    Servings = plannedMeal.Servings,
                    Recipe = mealRecipeDto
                },
                WeekOccurrences = occurrences.ToList()
            });
        });

        var recipes = app.MapGroup("/api/v1/recipes");

        recipes.MapGet("", async (
            HttpContext httpContext,
            RecipeService recipeService,
            CategoryService categoryService,
            RecipeRatingService ratingService,
            CancellationToken ct) =>
        {
            ApiSecurityHelpers.SetNoStoreHeaders(httpContext.Response);
            var allRecipes = await recipeService.GetRecipesAsync(cancellationToken: ct);
            var allCategories = await categoryService.GetCategoriesAsync(ct);
            var summaries = await ratingService.GetSummariesAsync(allRecipes.Select(r => r.Id), ct);

            return Results.Ok(new RecipeListResponseDto
            {
                Recipes = allRecipes.Select(r =>
                {
                    summaries.TryGetValue(r.Id, out var summary);
                    return MapSummary(r, summary ?? RecipeRatingSummary.Empty);
                }).ToList(),
                Categories = allCategories.Select(c => new CategoryDto
                {
                    Id = c.Id,
                    Name = c.Name,
                    ColorHex = c.ColorHex
                }).ToList()
            });
        });

        recipes.MapGet("/{id:int}", async (
            int id,
            HttpContext httpContext,
            RecipeService recipeService,
            RecipeRatingService ratingService,
            CancellationToken ct) =>
        {
            ApiSecurityHelpers.SetNoStoreHeaders(httpContext.Response);
            var recipe = await recipeService.GetRecipeByIdAsync(id, ct);
            if (recipe == null)
            {
                return Results.NotFound();
            }

            var summary = await ratingService.GetSummaryAsync(id, ct);
            return Results.Ok(MapDetail(recipe, summary));
        });

        recipes.MapPost("/{id:int}/favorite", async (
            int id,
            RecipeService recipeService,
            CancellationToken ct) =>
        {
            var isFavorite = await recipeService.ToggleFavoriteAsync(id, ct);
            return Results.Ok(new { isFavorite });
        }).RequireSameOrigin();

        recipes.MapPost("/{id:int}/duplicate", async (
            int id,
            RecipeService recipeService,
            CancellationToken ct) =>
        {
            var duplicate = await recipeService.DuplicateRecipeAsync(id, ct);
            return Results.Ok(new { id = duplicate.Id });
        }).RequireSameOrigin();

        recipes.MapDelete("/{id:int}", async (
            int id,
            RecipeService recipeService,
            CancellationToken ct) =>
        {
            await recipeService.DeleteRecipeAsync(id, ct);
            return Results.Ok(new { deleted = true });
        }).RequireSameOrigin();

        recipes.MapGet("/{id:int}/ratings", async (
            int id,
            HttpContext httpContext,
            RecipeRatingService ratingService,
            CancellationToken ct) =>
        {
            ApiSecurityHelpers.SetNoStoreHeaders(httpContext.Response);
            var modal = await ratingService.GetModalDataAsync(id, ct);
            return Results.Ok(modal);
        });

        // Only supplied members change. An explicit null clears that member's vote.
        recipes.MapPut("/{id:int}/ratings", async (
            int id, Dictionary<int, int?> changes, RecipeRatingService ratingService, CancellationToken ct) =>
        {
            try
            {
                return Results.Ok(await ratingService.SaveRatingsAsync(id, changes, ct));
            }
            catch (KeyNotFoundException ex)
            {
                return Results.NotFound(new { error = ex.Message });
            }
            catch (ArgumentOutOfRangeException ex)
            {
                return Results.BadRequest(new { error = ex.Message });
            }
        }).RequireSameOrigin();

        recipes.MapDelete("/{id:int}/ratings/{familyMemberId:int}", async (
            int id, int familyMemberId, RecipeRatingService ratingService, CancellationToken ct) =>
            Results.Ok(await ratingService.ClearRatingAsync(id, familyMemberId, ct)))
            .RequireSameOrigin();

        recipes.MapPost("/{id:int}/ratings", async (
            int id,
            SetRecipeRatingRequest request,
            RecipeRatingService ratingService,
            CancellationToken ct) =>
        {
            try
            {
                await ratingService.SetRatingAsync(id, request.FamilyMemberId, request.Stars, ct);
                var modal = await ratingService.GetModalDataAsync(id, ct);
                return Results.Ok(modal);
            }
            catch (KeyNotFoundException ex)
            {
                return Results.NotFound(new { error = ex.Message });
            }
            catch (ArgumentOutOfRangeException ex)
            {
                return Results.BadRequest(new { error = ex.Message });
            }
        }).RequireSameOrigin();
    }

    private static RecipeListItemDto MapSummary(Recipe r, RecipeRatingSummary summary) => new()
    {
        Id = r.Id,
        Title = r.Title,
        Description = r.Description,
        ImagePath = r.ImagePath,
        PrepTimeMinutes = r.PrepTimeMinutes,
        CookTimeMinutes = r.CookTimeMinutes,
        TotalTimeMinutes = r.TotalTimeMinutes,
        Servings = r.Servings,
        ServingsUnit = r.ServingsUnit,
        IsFavorite = r.IsFavorite,
        CreatedAt = r.CreatedAt,
        Categories = (r.RecipeCategories ?? [])
            .Where(rc => rc.Category != null)
            .Select(rc => new CategoryDto
            {
                Id = rc.Category!.Id,
                Name = rc.Category.Name,
                ColorHex = rc.Category.ColorHex
            })
            .ToList(),
        IngredientNames = (r.Ingredients ?? []).Select(i => i.Name).ToList(),
        RatingSummary = summary
    };

    private static RecipeDetailDto MapDetail(Recipe r, RecipeRatingSummary summary) => new()
    {
        Id = r.Id,
        Title = r.Title,
        Description = r.Description,
        ImagePath = r.ImagePath,
        SourceUrl = r.SourceUrl,
        SourceHost = r.SourceHost,
        Notes = r.Notes,
        PrepTimeMinutes = r.PrepTimeMinutes,
        CookTimeMinutes = r.CookTimeMinutes,
        TotalTimeMinutes = r.TotalTimeMinutes,
        Servings = r.Servings,
        ServingsUnit = r.ServingsUnit,
        IsFavorite = r.IsFavorite,
        CreatedAt = r.CreatedAt,
        UpdatedAt = r.UpdatedAt,
        Categories = (r.RecipeCategories ?? [])
            .Where(rc => rc.Category != null)
            .Select(rc => new CategoryDto
            {
                Id = rc.Category!.Id,
                Name = rc.Category.Name,
                ColorHex = rc.Category.ColorHex
            })
            .ToList(),
        Ingredients = (r.Ingredients ?? [])
            .OrderBy(i => i.OrderIndex)
            .ThenBy(i => i.Id)
            .Select(i => new IngredientDto
            {
                Id = i.Id,
                Name = i.Name,
                Quantity = i.Quantity,
                QuantityMax = i.QuantityMax,
                Unit = i.Unit,
                Preparation = i.Preparation,
                Comment = i.Comment,
                GroupHeader = i.GroupHeader,
                RawText = i.RawText,
                SortOrder = i.OrderIndex
            })
            .ToList(),
        Instructions = (r.Instructions ?? [])
            .OrderBy(s => s.StepNumber)
            .ThenBy(s => s.Id)
            .Select(s => new InstructionStepDto
            {
                Id = s.Id,
                StepNumber = s.StepNumber,
                Text = s.InstructionText,
                GroupHeader = s.GroupHeader
            })
            .ToList(),
        RatingSummary = summary
    };
}
