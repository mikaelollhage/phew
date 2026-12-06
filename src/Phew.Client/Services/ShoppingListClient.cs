using System.Net.Http.Json;
using Phew.Core.Models;

namespace Phew.Client.Services;

public sealed class ShoppingListClient
{
    private readonly HttpClient _http;

    public ShoppingListClient(HttpClient http)
    {
        _http = http;
    }

    public async Task<bool> UpdateItemAsync(int id, UpdateShoppingItemRequest request, CancellationToken ct = default)
    {
        using var resp = await _http.PutAsJsonAsync($"/api/v1/shopping-list/items/{id}", request, ct);
        if (resp.StatusCode == System.Net.HttpStatusCode.NotFound)
        {
            return false;
        }
        resp.EnsureSuccessStatusCode();
        return true;
    }

    public async Task<DeleteShoppingItemResponse?> DeleteItemAsync(int id, CancellationToken ct = default)
    {
        using var resp = await _http.DeleteAsync($"/api/v1/shopping-list/items/{id}", ct);
        if (resp.StatusCode == System.Net.HttpStatusCode.NotFound)
        {
            return new DeleteShoppingItemResponse { Deleted = false };
        }
        resp.EnsureSuccessStatusCode();
        return await resp.Content.ReadFromJsonAsync<DeleteShoppingItemResponse>(ct);
    }

    public async Task<bool> RestoreDeletedItemAsync(ShoppingItemSnapshotDto snapshot, CancellationToken ct = default)
    {
        using var resp = await _http.PostAsJsonAsync("/api/v1/shopping-list/items/restore", snapshot, ct);
        resp.EnsureSuccessStatusCode();
        var result = await resp.Content.ReadFromJsonAsync<RestoreResponse>(ct);
        return result?.Restored ?? false;
    }

    public async Task<ShoppingListReorderResult?> MoveItemAsync(int id, int targetIndex, long expectedOrderingVersion, CancellationToken ct = default)
    {
        using var resp = await _http.PostAsJsonAsync(
            $"/api/v1/shopping-list/items/{id}/move",
            new MoveShoppingItemRequest { TargetIndex = targetIndex, ExpectedOrderingVersion = expectedOrderingVersion },
            ct);
        resp.EnsureSuccessStatusCode();
        return await resp.Content.ReadFromJsonAsync<ShoppingListReorderResult>(ct);
    }

    public async Task<long> GetOrderingVersionAsync(CancellationToken ct = default)
    {
        var result = await _http.GetFromJsonAsync<OrderingVersionResponse>("/api/v1/shopping-list/ordering-version", ct);
        return result?.OrderingVersion ?? 0;
    }

    public async Task<int> ClearCheckedItemsAsync(CancellationToken ct = default)
    {
        using var resp = await _http.PostAsync("/api/v1/shopping-list/clear-checked", null, ct);
        resp.EnsureSuccessStatusCode();
        var result = await resp.Content.ReadFromJsonAsync<ClearCheckedResponse>(ct);
        return result?.ClearedCount ?? 0;
    }

    public async Task ClearAllItemsAsync(CancellationToken ct = default)
    {
        using var resp = await _http.PostAsync("/api/v1/shopping-list/clear-all", null, ct);
        resp.EnsureSuccessStatusCode();
    }

    public async Task<RecipePickerResponseDto> GetRecipePickerDataAsync(CancellationToken ct = default)
    {
        return await _http.GetFromJsonAsync<RecipePickerResponseDto>("/api/v1/recipes/picker", ct)
            ?? new RecipePickerResponseDto();
    }

    public async Task<RecipeShoppingPreview?> GetRecipePreviewAsync(int recipeId, int? servings = null, CancellationToken ct = default)
    {
        var url = servings.HasValue
            ? $"/api/v1/shopping-list/recipe-preview/{recipeId}?servings={servings.Value}"
            : $"/api/v1/shopping-list/recipe-preview/{recipeId}";
        using var resp = await _http.GetAsync(url, ct);
        if (resp.StatusCode == System.Net.HttpStatusCode.NotFound)
        {
            return null;
        }
        resp.EnsureSuccessStatusCode();
        return await resp.Content.ReadFromJsonAsync<RecipeShoppingPreview>(ct);
    }

    public async Task<RecipeShoppingConfirmResult?> ConfirmRecipeImportAsync(ConfirmRecipeShoppingRequest request, CancellationToken ct = default)
    {
        using var resp = await _http.PostAsJsonAsync("/api/v1/shopping-list/recipe-import", request, ct);
        resp.EnsureSuccessStatusCode();
        return await resp.Content.ReadFromJsonAsync<RecipeShoppingConfirmResult>(ct);
    }

    public async Task<WeeklyMenuShoppingPreview?> GetWeeklyMenuPreviewAsync(DateOnly weekDate, CancellationToken ct = default)
    {
        var url = $"/api/v1/shopping-list/weekly-menu-preview?weekDate={weekDate:yyyy-MM-dd}";
        return await _http.GetFromJsonAsync<WeeklyMenuShoppingPreview>(url, ct);
    }

    public async Task<WeeklyMenuShoppingConfirmResult?> ConfirmWeeklyMenuImportAsync(ConfirmWeeklyMenuShoppingRequest request, CancellationToken ct = default)
    {
        using var resp = await _http.PostAsJsonAsync("/api/v1/shopping-list/weekly-menu-import", request, ct);
        resp.EnsureSuccessStatusCode();
        return await resp.Content.ReadFromJsonAsync<WeeklyMenuShoppingConfirmResult>(ct);
    }

    private sealed class RestoreResponse
    {
        public bool Restored { get; set; }
    }

    private sealed class OrderingVersionResponse
    {
        public long OrderingVersion { get; set; }
    }
}
