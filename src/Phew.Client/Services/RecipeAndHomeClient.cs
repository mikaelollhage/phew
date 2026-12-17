using System.Net.Http.Json;
using Microsoft.JSInterop;
using Phew.Core.Models;

namespace Phew.Client.Services;

public sealed class RecipeAndHomeClient
{
    private const string HomeDashboardCacheKey = "home_dashboard";
    private const string RecipesListCacheKey = "recipes_list";

    private readonly HttpClient _http;
    private readonly IJSRuntime _jsRuntime;
    private readonly ConnectivityService? _connectivity;

    public RecipeAndHomeClient(HttpClient http, IJSRuntime jsRuntime, ConnectivityService? connectivity = null)
    {
        _http = http;
        _jsRuntime = jsRuntime;
        _connectivity = connectivity;
    }

    public async Task<(HomeDashboardDto? Data, bool FromCache)> GetHomeDashboardAsync(DateOnly today, CancellationToken ct = default)
    {
        try
        {
            var data = await _http.GetFromJsonAsync<HomeDashboardDto>($"/api/v1/home/dashboard?today={today:yyyy-MM-dd}", ct);
            if (data != null)
            {
                _connectivity?.UpdateServerReachable(true);
                _connectivity?.RecordSuccessfulSync();
                await SaveCachedAsync(HomeDashboardCacheKey, data);
                return (data, false);
            }
        }
        catch (HttpRequestException)
        {
            _connectivity?.UpdateServerReachable(false);
        }
        catch
        {
        }

        var cached = await GetCachedAsync<HomeDashboardDto>(HomeDashboardCacheKey);
        return (cached, true);
    }

    public async Task<(RecipeListResponseDto? Data, bool FromCache)> GetRecipesAsync(CancellationToken ct = default)
    {
        try
        {
            var data = await _http.GetFromJsonAsync<RecipeListResponseDto>("/api/v1/recipes", ct);
            if (data != null)
            {
                _connectivity?.UpdateServerReachable(true);
                _connectivity?.RecordSuccessfulSync();
                await SaveCachedAsync(RecipesListCacheKey, data);
                return (data, false);
            }
        }
        catch (HttpRequestException)
        {
            _connectivity?.UpdateServerReachable(false);
        }
        catch
        {
        }

        var cached = await GetCachedAsync<RecipeListResponseDto>(RecipesListCacheKey);
        return (cached, true);
    }

    public async Task<(RecipeDetailDto? Data, bool FromCache)> GetRecipeByIdAsync(int id, CancellationToken ct = default)
    {
        var cacheKey = $"recipe_detail_{id}";
        try
        {
            using var resp = await _http.GetAsync($"/api/v1/recipes/{id}", ct);
            if (resp.StatusCode == System.Net.HttpStatusCode.NotFound)
            {
                _connectivity?.UpdateServerReachable(true);
                return (null, false);
            }
            resp.EnsureSuccessStatusCode();
            var data = await resp.Content.ReadFromJsonAsync<RecipeDetailDto>(ct);
            if (data != null)
            {
                _connectivity?.UpdateServerReachable(true);
                _connectivity?.RecordSuccessfulSync();
                await SaveCachedAsync(cacheKey, data);
                return (data, false);
            }
        }
        catch (HttpRequestException)
        {
            _connectivity?.UpdateServerReachable(false);
        }
        catch
        {
        }

        var cached = await GetCachedAsync<RecipeDetailDto>(cacheKey);
        return (cached, true);
    }

    public async Task<bool> ToggleFavoriteAsync(int id, CancellationToken ct = default)
    {
        using var resp = await _http.PostAsync($"/api/v1/recipes/{id}/favorite", null, ct);
        resp.EnsureSuccessStatusCode();
        var result = await resp.Content.ReadFromJsonAsync<FavoriteResponse>(ct);
        var isFavorite = result?.IsFavorite ?? false;

        // Keep cached recipe list and detail snapshots in sync so offline Favorites reflects the toggle immediately.
        var cachedList = await GetCachedAsync<RecipeListResponseDto>(RecipesListCacheKey);
        if (cachedList != null)
        {
            var match = cachedList.Recipes.FirstOrDefault(r => r.Id == id);
            if (match != null && match.IsFavorite != isFavorite)
            {
                match.IsFavorite = isFavorite;
                await SaveCachedAsync(RecipesListCacheKey, cachedList);
            }
        }

        var detailKey = $"recipe_detail_{id}";
        var cachedDetail = await GetCachedAsync<RecipeDetailDto>(detailKey);
        if (cachedDetail != null && cachedDetail.IsFavorite != isFavorite)
        {
            cachedDetail.IsFavorite = isFavorite;
            await SaveCachedAsync(detailKey, cachedDetail);
        }

        return isFavorite;
    }

    public async Task<int> DuplicateRecipeAsync(int id, CancellationToken ct = default)
    {
        using var resp = await _http.PostAsync($"/api/v1/recipes/{id}/duplicate", null, ct);
        resp.EnsureSuccessStatusCode();
        var result = await resp.Content.ReadFromJsonAsync<DuplicateResponse>(ct);
        return result?.Id ?? 0;
    }

    public async Task DeleteRecipeAsync(int id, CancellationToken ct = default)
    {
        using var resp = await _http.DeleteAsync($"/api/v1/recipes/{id}", ct);
        resp.EnsureSuccessStatusCode();
    }

    // Serialize modal reads and saves so older reads cannot overwrite the saved snapshot.
    private readonly SemaphoreSlim _ratingGate = new(1, 1);

    private async Task<T> InRatingOrderAsync<T>(Func<Task<T>> operation, CancellationToken ct)
    {
        await _ratingGate.WaitAsync(ct);
        try
        {
            return await operation();
        }
        finally
        {
            _ratingGate.Release();
        }
    }

    public Task<(RecipeRatingModalDataDto? Data, bool FromCache)> GetRatingsModalWithCacheAsync(int recipeId, CancellationToken ct = default) =>
        InRatingOrderAsync(() => LoadRatingsAsync(recipeId, ct), ct);

    private async Task<(RecipeRatingModalDataDto? Data, bool FromCache)> LoadRatingsAsync(int recipeId, CancellationToken ct)
    {
        var cacheKey = $"recipe_ratings_{recipeId}";
        try
        {
            var data = await _http.GetFromJsonAsync<RecipeRatingModalDataDto>($"/api/v1/recipes/{recipeId}/ratings", ct);
            if (data != null)
            {
                _connectivity?.UpdateServerReachable(true);
                _connectivity?.RecordSuccessfulSync();
                await SaveCachedAsync(cacheKey, data);
                return (data, false);
            }
        }
        catch (HttpRequestException)
        {
            _connectivity?.UpdateServerReachable(false);
        }
        catch
        {
        }

        var cached = await GetCachedAsync<RecipeRatingModalDataDto>(cacheKey);
        return (cached, true);
    }

    public async Task<RecipeRatingModalDataDto?> GetRatingsModalAsync(int recipeId, CancellationToken ct = default)
    {
        var (data, _) = await GetRatingsModalWithCacheAsync(recipeId, ct);
        return data;
    }

    public Task<RecipeRatingModalDataDto> SaveRatingsAsync(
        int recipeId, IReadOnlyDictionary<int, int?> changes, CancellationToken ct = default) =>
        InRatingOrderAsync(async () =>
        {
            using var response = await _http.PutAsJsonAsync($"/api/v1/recipes/{recipeId}/ratings", changes, ct);
            response.EnsureSuccessStatusCode();
            var updated = await response.Content.ReadFromJsonAsync<RecipeRatingModalDataDto>(ct)
                ?? throw new InvalidOperationException("Betygssvar saknas.");
            await SaveCachedAsync($"recipe_ratings_{recipeId}", updated);

            var detailKey = $"recipe_detail_{recipeId}";
            var detail = await GetCachedAsync<RecipeDetailDto>(detailKey);
            if (detail != null)
            {
                detail.RatingSummary = updated.Summary;
                await SaveCachedAsync(detailKey, detail);
            }
            var list = await GetCachedAsync<RecipeListResponseDto>(RecipesListCacheKey);
            if (list?.Recipes.FirstOrDefault(r => r.Id == recipeId) is { } item)
            {
                item.RatingSummary = updated.Summary;
                await SaveCachedAsync(RecipesListCacheKey, list);
            }
            var home = await GetCachedAsync<HomeDashboardDto>(HomeDashboardCacheKey);
            if (home?.TodayMeal?.Recipe is { } today && today.Id == recipeId)
            {
                today.RatingSummary = updated.Summary;
                await SaveCachedAsync(HomeDashboardCacheKey, home);
            }
            return updated;
        }, ct);

    public Task<T?> GetCachedAsync<T>(string key) =>
        Tier2SnapshotHelper.GetSnapshotAsync<T>(_jsRuntime, key);

    public Task SaveCachedAsync<T>(string key, T data) =>
        Tier2SnapshotHelper.SaveSnapshotAsync(_jsRuntime, key, data);

    private sealed class FavoriteResponse { public bool IsFavorite { get; set; } }
    private sealed class DuplicateResponse { public int Id { get; set; } }
}
