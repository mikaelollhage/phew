using Microsoft.EntityFrameworkCore;
using Phew.Core.Interfaces;
using Phew.Core.Models;
using Phew.Infrastructure.Data;
using Phew.Infrastructure.Services;

namespace Phew.Web.Api;

public static class ShoppingListApiEndpoints
{
    public static void MapShoppingListApiEndpoints(this WebApplication app)
    {
        var group = app.MapGroup("/api/v1/shopping-list");

        group.MapPut("/items/{id:int}", async (
            int id,
            UpdateShoppingItemRequest request,
            ShoppingListService service,
            CancellationToken ct) =>
        {
            if (string.IsNullOrWhiteSpace(request.Name))
            {
                return Results.BadRequest(new { error = "Varans namn får inte vara tomt." });
            }

            try
            {
                var updated = await service.UpdateItemAsync(
                    id,
                    request.Quantity,
                    request.Unit,
                    request.Name,
                    ct);

                // If comment or quantityMax was provided, update via the full overload
                if (updated && (request.QuantityMax.HasValue || request.Comment != null))
                {
                    updated = await service.UpdateItemAsync(
                        id,
                        request.Quantity,
                        request.QuantityMax,
                        request.Unit,
                        request.Name,
                        request.Comment,
                        ct);
                }

                return updated ? Results.Ok(new { updated = true }) : Results.NotFound();
            }
            catch (ArgumentException ex)
            {
                return Results.BadRequest(new { error = ex.Message });
            }
        }).RequireSameOrigin();

        group.MapDelete("/items/{id:int}", async (
            int id,
            IDbContextFactory<AppDbContext> dbFactory,
            ShoppingListService service,
            CancellationToken ct) =>
        {
            ShoppingItemSnapshotDto? snapshot = null;
            await using (var db = await dbFactory.CreateDbContextAsync(ct))
            {
                var item = await db.ShoppingListItems.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, ct);
                if (item != null)
                {
                    snapshot = new ShoppingItemSnapshotDto
                    {
                        Id = item.Id,
                        Name = item.Name,
                        RawText = item.RawText,
                        Quantity = item.Quantity,
                        QuantityMax = item.QuantityMax,
                        Unit = item.Unit,
                        Comment = item.Comment,
                        Department = item.Department,
                        IsChecked = item.IsChecked,
                        IsUrgent = item.IsUrgent,
                        CheckedOrder = item.CheckedOrder,
                        SortOrder = item.SortOrder,
                        RecipeId = item.RecipeId,
                        CreatedAt = item.CreatedAt
                    };
                }
            }

            var deleted = await service.DeleteItemAsync(id, ct);
            return deleted
                ? Results.Ok(new DeleteShoppingItemResponse { Deleted = true, Snapshot = snapshot })
                : Results.NotFound();
        }).RequireSameOrigin();

        group.MapPost("/items/restore", async (
            ShoppingItemSnapshotDto snapshot,
            ShoppingListService service,
            CancellationToken ct) =>
        {
            var item = new ShoppingListItem
            {
                Id = snapshot.Id,
                Name = snapshot.Name ?? string.Empty,
                RawText = snapshot.RawText ?? string.Empty,
                Quantity = snapshot.Quantity,
                QuantityMax = snapshot.QuantityMax,
                Unit = snapshot.Unit,
                Comment = snapshot.Comment,
                Department = snapshot.Department ?? string.Empty,
                IsChecked = snapshot.IsChecked,
                IsUrgent = snapshot.IsUrgent,
                CheckedOrder = snapshot.CheckedOrder,
                SortOrder = snapshot.SortOrder,
                RecipeId = snapshot.RecipeId,
                CreatedAt = snapshot.CreatedAt
            };

            var restored = await service.RestoreDeletedItemAsync(item, ct);
            return Results.Ok(new { restored });
        }).RequireSameOrigin();

        group.MapPost("/items/{id:int}/move", async (
            int id,
            MoveShoppingItemRequest request,
            ShoppingListService service,
            CancellationToken ct) =>
        {
            var result = await service.MoveItemAsync(id, request.TargetIndex, request.ExpectedOrderingVersion, ct);
            return Results.Ok(result);
        }).RequireSameOrigin();

        group.MapPost("/clear-checked", async (
            ShoppingListService service,
            CancellationToken ct) =>
        {
            var cleared = await service.ClearCheckedItemsAsync(ct);
            return Results.Ok(new ClearCheckedResponse { ClearedCount = cleared });
        }).RequireSameOrigin();

        group.MapPost("/clear-all", async (
            ShoppingListService service,
            CancellationToken ct) =>
        {
            await service.ClearAllItemsAsync(ct);
            return Results.Ok(new { cleared = true });
        }).RequireSameOrigin();

        group.MapGet("/ordering-version", (HttpContext httpContext, ShoppingListService service) =>
        {
            ApiSecurityHelpers.SetNoStoreHeaders(httpContext.Response);
            return Results.Ok(new { orderingVersion = service.CurrentOrderingVersion });
        });

        group.MapGet("/recipe-preview/{recipeId:int}", async (
            int recipeId,
            int? servings,
            HttpContext httpContext,
            ShoppingListService service,
            CancellationToken ct) =>
        {
            ApiSecurityHelpers.SetNoStoreHeaders(httpContext.Response);
            var preview = await service.BuildRecipeShoppingPreviewAsync(recipeId, servings, ct);
            return preview == null ? Results.NotFound() : Results.Ok(preview);
        });

        group.MapPost("/recipe-import", async (
            ConfirmRecipeShoppingRequest request,
            ShoppingListService service,
            CancellationToken ct) =>
        {
            var result = await service.ConfirmRecipeShoppingAdditionsAsync(
                request.RecipeId,
                request.TargetServings,
                request.ExpectedPreviewStamp,
                request.SelectedPreviewItemKeys,
                request.QuantityFreePreviewItemKeys,
                ct);
            return Results.Ok(result);
        }).RequireSameOrigin();

        group.MapGet("/weekly-menu-preview", async (
            DateOnly? weekDate,
            HttpContext httpContext,
            ShoppingListService service,
            ILocalDateProvider localDateProvider,
            CancellationToken ct) =>
        {
            ApiSecurityHelpers.SetNoStoreHeaders(httpContext.Response);
            var targetDate = weekDate ?? localDateProvider.GetLocalToday();
            var preview = await service.BuildWeeklyMenuPreviewAsync(targetDate, ct);
            return Results.Ok(preview);
        });

        group.MapPost("/weekly-menu-import", async (
            ConfirmWeeklyMenuShoppingRequest request,
            ShoppingListService service,
            CancellationToken ct) =>
        {
            var result = await service.ConfirmWeeklyMenuAdditionsAsync(
                request.DateInWeek,
                request.ExpectedPreviewStamp,
                request.SelectedPreviewItemKeys,
                request.QuantityFreePreviewItemKeys,
                ct);
            return Results.Ok(result);
        }).RequireSameOrigin();

        app.MapGet("/api/v1/recipes/picker", async (
            HttpContext httpContext,
            RecipeService recipeService,
            CategoryService categoryService,
            CancellationToken ct) =>
        {
            ApiSecurityHelpers.SetNoStoreHeaders(httpContext.Response);
            var recipes = await recipeService.GetRecipesAsync(cancellationToken: ct);
            var categories = await categoryService.GetCategoriesAsync(ct);

            var categoryDtos = categories
                .Select(c => new CategoryDto { Id = c.Id, Name = c.Name, ColorHex = c.ColorHex })
                .ToList();

            var recipeDtos = recipes.Select(r => new RecipePickerItemDto
            {
                Id = r.Id,
                Title = r.Title,
                ImagePath = r.ImagePath,
                TotalMinutes = r.TotalTimeMinutes,
                Servings = r.Servings,
                ServingsUnit = r.ServingsUnit,
                IsFavorite = r.IsFavorite,
                RatingSummary = RecipeRatingSummary.FromRatings(r.Ratings),
                Categories = r.RecipeCategories
                    .Where(rc => rc.Category != null)
                    .Select(rc => new CategoryDto
                    {
                        Id = rc.Category!.Id,
                        Name = rc.Category.Name,
                        ColorHex = rc.Category.ColorHex
                    })
                    .ToList(),
                IngredientNames = r.Ingredients.Select(i => i.Name).ToList()
            }).ToList();

            return Results.Ok(new RecipePickerResponseDto
            {
                Recipes = recipeDtos,
                Categories = categoryDtos
            });
        });
    }
}
