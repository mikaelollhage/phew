using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Phew.Core.Interfaces;
using Phew.Core.Models;
using Phew.Infrastructure.Data;

namespace Phew.Infrastructure.Services;

public class RecipeService
{
    private readonly IDbContextFactory<AppDbContext> _contextFactory;
    private readonly IImageStorageService _imageStorage;
    private readonly ILogger<RecipeService> _logger;
    private readonly RecipeImageLock _imageLock;

    public RecipeService(
        IDbContextFactory<AppDbContext> contextFactory,
        IImageStorageService imageStorage,
        ILogger<RecipeService> logger,
        RecipeImageLock? imageLock = null)
    {
        _contextFactory = contextFactory;
        _imageStorage = imageStorage;
        _logger = logger;
        _imageLock = imageLock ?? RecipeImageLock.Shared;
    }

    public async Task<List<Recipe>> GetRecipesAsync(
        string? searchQuery = null,
        int? categoryId = null,
        bool? favoritesOnly = null,
        CancellationToken cancellationToken = default)
    {
        await using var context = await _contextFactory.CreateDbContextAsync(cancellationToken);

        var query = context.Recipes
            .AsNoTracking()
            .AsSplitQuery()
            .Include(r => r.RecipeCategories)
                .ThenInclude(rc => rc.Category)
            .Include(r => r.Ingredients)
            .Include(r => r.Ratings)
            .AsQueryable();

        if (favoritesOnly == true)
        {
            query = query.Where(r => r.IsFavorite);
        }

        if (categoryId.HasValue && categoryId.Value > 0)
        {
            query = query.Where(r => r.RecipeCategories.Any(rc => rc.CategoryId == categoryId.Value));
        }

        if (!string.IsNullOrWhiteSpace(searchQuery))
        {
            var term = searchQuery.Trim().ToLower();
            query = query.Where(r =>
                r.Title.ToLower().Contains(term) ||
                (r.Description != null && r.Description.ToLower().Contains(term)) ||
                r.Ingredients.Any(i => i.Name.ToLower().Contains(term) || i.RawText.ToLower().Contains(term)) ||
                r.RecipeCategories.Any(rc => rc.Category.Name.ToLower().Contains(term)));
        }

        return await query
            .OrderByDescending(r => r.CreatedAt)
            .ToListAsync(cancellationToken);
    }

    public async Task<Recipe?> GetRecipeByIdAsync(int id, CancellationToken cancellationToken = default)
    {
        await using var context = await _contextFactory.CreateDbContextAsync(cancellationToken);

        return await context.Recipes
            .AsNoTracking()
            .AsSplitQuery()
            .Include(r => r.RecipeCategories)
                .ThenInclude(rc => rc.Category)
            .Include(r => r.Ingredients.OrderBy(i => i.OrderIndex))
            .Include(r => r.Instructions.OrderBy(s => s.StepNumber))
            .Include(r => r.Ratings)
            .FirstOrDefaultAsync(r => r.Id == id, cancellationToken);
    }

    public async Task<Recipe> CreateRecipeAsync(Recipe recipe, List<int>? categoryIds = null, CancellationToken cancellationToken = default)
    {
        if (recipe.Servings < 1)
        {
            throw new InvalidOperationException("Antal portioner måste vara minst 1.");
        }

        using var imageLock = await AcquireImageLocksAsync(cancellationToken, recipe.ImagePath);
        await using var context = await _contextFactory.CreateDbContextAsync(cancellationToken);

        recipe.CreatedAt = DateTimeOffset.UtcNow;
        recipe.UpdatedAt = DateTimeOffset.UtcNow;

        if (categoryIds != null && categoryIds.Count > 0)
        {
            recipe.RecipeCategories = categoryIds
                .Distinct()
                .Select(catId => new RecipeCategory { CategoryId = catId })
                .ToList();
        }

        // Ensure order indices
        for (int i = 0; i < recipe.Ingredients.Count; i++)
        {
            recipe.Ingredients[i].OrderIndex = i + 1;
        }

        for (int i = 0; i < recipe.Instructions.Count; i++)
        {
            recipe.Instructions[i].StepNumber = i + 1;
        }

        context.Recipes.Add(recipe);
        await context.SaveChangesAsync(cancellationToken);

        _logger.LogInformation("Skapade recept {Title} med id {Id}", recipe.Title, recipe.Id);
        return recipe;
    }

    public async Task<Recipe> UpdateRecipeAsync(Recipe recipe, List<int>? categoryIds = null, CancellationToken cancellationToken = default)
    {
        if (recipe.Servings < 1)
        {
            throw new InvalidOperationException("Antal portioner måste vara minst 1.");
        }

        string? currentImagePath;
        await using (var preCheckContext = await _contextFactory.CreateDbContextAsync(cancellationToken))
        {
            currentImagePath = await preCheckContext.Recipes
                .AsNoTracking()
                .Where(r => r.Id == recipe.Id)
                .Select(r => r.ImagePath)
                .FirstOrDefaultAsync(cancellationToken);
        }

        // Loop if another concurrent update changed the recipe's ImagePath before we acquired its lock.
        while (true)
        {
            using var imageLocks = await AcquireImageLocksAsync(cancellationToken, currentImagePath, recipe.ImagePath);
            await using var context = await _contextFactory.CreateDbContextAsync(cancellationToken);

            var existing = await context.Recipes
                .Include(r => r.RecipeCategories)
                .Include(r => r.Ingredients)
                .Include(r => r.Instructions)
                .FirstOrDefaultAsync(r => r.Id == recipe.Id, cancellationToken);

            if (existing == null)
            {
                throw new InvalidOperationException($"Recept med id {recipe.Id} hittades inte.");
            }

            if (!AreSameImagePath(existing.ImagePath, currentImagePath))
            {
                currentImagePath = existing.ImagePath;
                continue;
            }

            var oldImagePath = existing.ImagePath;
            var imageChanged = !AreSameImagePath(oldImagePath, recipe.ImagePath);

            // Update basic fields
            existing.Title = recipe.Title;
            existing.Description = recipe.Description;
            existing.SourceUrl = recipe.SourceUrl;
            existing.SourceHost = recipe.SourceHost;
            existing.PrepTimeMinutes = recipe.PrepTimeMinutes;
            existing.CookTimeMinutes = recipe.CookTimeMinutes;
            existing.Servings = recipe.Servings;
            existing.ServingsUnit = recipe.ServingsUnit;
            existing.Notes = recipe.Notes;
            existing.IsFavorite = recipe.IsFavorite;
            existing.UpdatedAt = DateTimeOffset.UtcNow;
            existing.ImagePath = recipe.ImagePath;

            // Update ingredients
            context.Ingredients.RemoveRange(existing.Ingredients);
            for (int i = 0; i < recipe.Ingredients.Count; i++)
            {
                recipe.Ingredients[i].Id = 0;
                recipe.Ingredients[i].RecipeId = existing.Id;
                recipe.Ingredients[i].OrderIndex = i + 1;
            }
            existing.Ingredients = recipe.Ingredients;

            // Update instructions
            context.Instructions.RemoveRange(existing.Instructions);
            for (int i = 0; i < recipe.Instructions.Count; i++)
            {
                recipe.Instructions[i].Id = 0;
                recipe.Instructions[i].RecipeId = existing.Id;
                recipe.Instructions[i].StepNumber = i + 1;
            }
            existing.Instructions = recipe.Instructions;

            // Update categories
            context.RecipeCategories.RemoveRange(existing.RecipeCategories);
            if (categoryIds != null && categoryIds.Count > 0)
            {
                existing.RecipeCategories = categoryIds
                    .Distinct()
                    .Select(catId => new RecipeCategory { RecipeId = existing.Id, CategoryId = catId })
                    .ToList();
            }
            else
            {
                existing.RecipeCategories.Clear();
            }

            await context.SaveChangesAsync(cancellationToken);

            // Only delete the previous image after DB commit succeeds and no other recipe references it.
            if (imageChanged && !string.IsNullOrWhiteSpace(oldImagePath))
            {
                await DeleteImageIfUnreferencedAsync(context, oldImagePath);
            }

            _logger.LogInformation("Uppdaterade recept {Title} ({Id})", existing.Title, existing.Id);
            return existing;
        }
    }

    public async Task DeleteRecipeAsync(int id, CancellationToken cancellationToken = default)
    {
        string? currentImagePath;
        await using (var preCheckContext = await _contextFactory.CreateDbContextAsync(cancellationToken))
        {
            var preCheck = await preCheckContext.Recipes
                .AsNoTracking()
                .Where(r => r.Id == id)
                .Select(r => new { r.Id, r.ImagePath })
                .FirstOrDefaultAsync(cancellationToken);

            if (preCheck == null)
            {
                return;
            }

            currentImagePath = preCheck.ImagePath;
        }

        while (true)
        {
            using var imageLock = await AcquireImageLocksAsync(cancellationToken, currentImagePath);
            await using var context = await _contextFactory.CreateDbContextAsync(cancellationToken);

            var recipe = await context.Recipes.FirstOrDefaultAsync(r => r.Id == id, cancellationToken);
            if (recipe == null)
            {
                return;
            }

            if (!AreSameImagePath(recipe.ImagePath, currentImagePath))
            {
                currentImagePath = recipe.ImagePath;
                continue;
            }

            var imagePath = recipe.ImagePath;
            context.Recipes.Remove(recipe);
            await context.SaveChangesAsync(cancellationToken);

            if (!string.IsNullOrWhiteSpace(imagePath))
            {
                await DeleteImageIfUnreferencedAsync(context, imagePath);
            }

            _logger.LogInformation("Raderade recept {Id}", id);
            return;
        }
    }

    public async Task<bool> ToggleFavoriteAsync(int id, CancellationToken cancellationToken = default)
    {
        await using var context = await _contextFactory.CreateDbContextAsync(cancellationToken);

        var recipe = await context.Recipes.FirstOrDefaultAsync(r => r.Id == id, cancellationToken);
        if (recipe == null) return false;

        recipe.IsFavorite = !recipe.IsFavorite;
        recipe.UpdatedAt = DateTimeOffset.UtcNow;
        await context.SaveChangesAsync(cancellationToken);

        return recipe.IsFavorite;
    }

    public async Task<Recipe> DuplicateRecipeAsync(int id, CancellationToken cancellationToken = default)
    {
        string? currentImagePath;
        await using (var preCheckContext = await _contextFactory.CreateDbContextAsync(cancellationToken))
        {
            currentImagePath = await preCheckContext.Recipes
                .AsNoTracking()
                .Where(r => r.Id == id)
                .Select(r => r.ImagePath)
                .FirstOrDefaultAsync(cancellationToken);
        }

        while (true)
        {
            using var imageLock = await AcquireImageLocksAsync(cancellationToken, currentImagePath);
            await using var context = await _contextFactory.CreateDbContextAsync(cancellationToken);

            var original = await context.Recipes
                .AsNoTracking()
                .Include(r => r.RecipeCategories)
                .Include(r => r.Ingredients)
                .Include(r => r.Instructions)
                .FirstOrDefaultAsync(r => r.Id == id, cancellationToken);

            if (original == null)
            {
                throw new InvalidOperationException($"Recept med id {id} hittades inte.");
            }

            if (!AreSameImagePath(original.ImagePath, currentImagePath))
            {
                currentImagePath = original.ImagePath;
                continue;
            }

            var copy = new Recipe
            {
                Title = $"{original.Title} (Kopia)",
                Description = original.Description,
                SourceUrl = original.SourceUrl,
                SourceHost = original.SourceHost,
                ImagePath = original.ImagePath, // shares immutable image reference; cleanup checks all references
                PrepTimeMinutes = original.PrepTimeMinutes,
                CookTimeMinutes = original.CookTimeMinutes,
                Servings = original.Servings,
                ServingsUnit = original.ServingsUnit,
                Notes = original.Notes,
                IsFavorite = false,
                CreatedAt = DateTimeOffset.UtcNow,
                UpdatedAt = DateTimeOffset.UtcNow,
                Ingredients = original.Ingredients.Select(i => new Ingredient
                {
                    RawText = i.RawText,
                    Quantity = i.Quantity,
                    QuantityMax = i.QuantityMax,
                    Unit = i.Unit,
                    Name = i.Name,
                    Comment = i.Comment,
                    Preparation = i.Preparation,
                    GroupHeader = i.GroupHeader,
                    OrderIndex = i.OrderIndex
                }).ToList(),
                Instructions = original.Instructions.Select(s => new InstructionStep
                {
                    StepNumber = s.StepNumber,
                    InstructionText = s.InstructionText,
                    GroupHeader = s.GroupHeader
                }).ToList(),
                RecipeCategories = original.RecipeCategories.Select(rc => new RecipeCategory
                {
                    CategoryId = rc.CategoryId
                }).ToList()
            };

            context.Recipes.Add(copy);
            await context.SaveChangesAsync(cancellationToken);

            _logger.LogInformation("Duplicerade recept {OriginalId} -> nytt id {NewId}", id, copy.Id);
            return copy;
        }
    }

    private async Task<IDisposable?> AcquireImageLocksAsync(CancellationToken cancellationToken, params string?[] imagePaths)
    {
        var keys = imagePaths
            .Select(NormalizeImagePath)
            .Where(p => p != null)
            .Select(p => p!)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(p => p, StringComparer.OrdinalIgnoreCase)
            .ToList();

        if (keys.Count == 0)
        {
            return null;
        }

        if (keys.Count == 1)
        {
            return await _imageLock.AcquireAsync(keys[0], cancellationToken);
        }

        var acquired = new List<IDisposable>(keys.Count);
        try
        {
            foreach (var key in keys)
            {
                acquired.Add(await _imageLock.AcquireAsync(key, cancellationToken));
            }
            return new CompositeLockReleaser(acquired);
        }
        catch
        {
            for (int i = acquired.Count - 1; i >= 0; i--)
            {
                acquired[i].Dispose();
            }
            throw;
        }
    }

    private async Task DeleteImageIfUnreferencedAsync(AppDbContext context, string imagePath)
    {
        try
        {
            // Post-commit cleanup uses CancellationToken.None so a caller cancellation
            // after DB commit cannot cause a false failure or skip reference checks.
            if (await IsImageReferencedAsync(context, imagePath, CancellationToken.None))
            {
                return;
            }

            await _imageStorage.DeleteImageAsync(imagePath, CancellationToken.None);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Kunde inte slutföra bilduppröjning efter databasuppdatering för {ImagePath}", imagePath);
        }
    }

    private static async Task<bool> IsImageReferencedAsync(
        AppDbContext context,
        string imagePath,
        CancellationToken cancellationToken)
    {
        var normalizedTarget = NormalizeImagePath(imagePath);
        if (normalizedTarget == null)
        {
            return false;
        }

        if (await context.Recipes.AsNoTracking().AnyAsync(r => r.ImagePath == imagePath, cancellationToken))
        {
            return true;
        }

        var allPaths = await context.Recipes
            .AsNoTracking()
            .Where(r => r.ImagePath != null && r.ImagePath != "")
            .Select(r => r.ImagePath!)
            .ToListAsync(cancellationToken);

        return allPaths.Any(p => string.Equals(NormalizeImagePath(p), normalizedTarget, StringComparison.OrdinalIgnoreCase));
    }

    private static string? NormalizeImagePath(string? imagePath)
    {
        if (string.IsNullOrWhiteSpace(imagePath))
        {
            return null;
        }

        var normalized = imagePath.Trim().Replace('\\', '/').TrimStart('/');
        return normalized.Length == 0 ? null : normalized;
    }

    private static bool AreSameImagePath(string? left, string? right)
    {
        return string.Equals(NormalizeImagePath(left), NormalizeImagePath(right), StringComparison.OrdinalIgnoreCase);
    }

    private sealed class CompositeLockReleaser(List<IDisposable> locks) : IDisposable
    {
        public void Dispose()
        {
            for (int i = locks.Count - 1; i >= 0; i--)
            {
                locks[i].Dispose();
            }
        }
    }
}

