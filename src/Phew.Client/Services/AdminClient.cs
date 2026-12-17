using System.Net.Http.Json;
using Microsoft.AspNetCore.Components.Forms;
using Microsoft.JSInterop;
using Phew.Core.Interfaces;
using Phew.Core.Models;

namespace Phew.Client.Services;

public sealed class AdminClient
{
    private const string CategoriesCacheKey = "categories_list";
    private const string RecipesListCacheKey = "recipes_list";
    private const string FamilyMembersAllCacheKey = "family_members_all";
    private const string FamilyMembersActiveCacheKey = "family_members_active";

    private readonly HttpClient _http;
    private readonly IJSRuntime? _jsRuntime;
    private readonly ConnectivityService? _connectivity;

    public AdminClient(HttpClient http, IJSRuntime? jsRuntime = null, ConnectivityService? connectivity = null)
    {
        _http = http;
        _jsRuntime = jsRuntime;
        _connectivity = connectivity;
    }

    // Categories
    public async Task<List<CategorySummaryDto>> GetCategoriesAsync(CancellationToken ct = default)
    {
        var data = await _http.GetFromJsonAsync<List<CategorySummaryDto>>("/api/v1/categories", ct) ?? new();
        _connectivity?.UpdateServerReachable(true);
        _connectivity?.RecordSuccessfulSync();
        await Tier2SnapshotHelper.SaveSnapshotAsync(_jsRuntime, CategoriesCacheKey, data);
        return data;
    }

    public async Task<(List<CategorySummaryDto>? Data, bool FromCache)> GetCategoriesWithCacheAsync(CancellationToken ct = default)
    {
        try
        {
            var data = await _http.GetFromJsonAsync<List<CategorySummaryDto>>("/api/v1/categories", ct);
            if (data != null)
            {
                _connectivity?.UpdateServerReachable(true);
                _connectivity?.RecordSuccessfulSync();
                await Tier2SnapshotHelper.SaveSnapshotAsync(_jsRuntime, CategoriesCacheKey, data);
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

        var cached = await Tier2SnapshotHelper.GetSnapshotAsync<List<CategorySummaryDto>>(_jsRuntime, CategoriesCacheKey);
        if (cached != null)
        {
            return (cached, true);
        }

        // Fallback to categories already cached in recipes_list snapshot so offline Categories works
        // even when /recipes was visited online before /categories.
        var cachedRecipes = await Tier2SnapshotHelper.GetSnapshotAsync<RecipeListResponseDto>(_jsRuntime, RecipesListCacheKey);
        if (cachedRecipes != null)
        {
            var derived = cachedRecipes.Categories
                .Select(c => new CategorySummaryDto
                {
                    Id = c.Id,
                    Name = c.Name,
                    ColorHex = c.ColorHex,
                    RecipeCount = cachedRecipes.Recipes.Count(r => r.Categories.Any(rc => rc.Id == c.Id))
                })
                .ToList();
            return (derived, true);
        }

        return (null, true);
    }

    public async Task<CategorySummaryDto> CreateCategoryAsync(SaveCategoryRequest req, CancellationToken ct = default)
    {
        using var resp = await _http.PostAsJsonAsync("/api/v1/categories", req, ct);
        await EnsureSuccessAsync(resp, ct);
        return (await resp.Content.ReadFromJsonAsync<CategorySummaryDto>(ct))!;
    }

    public async Task<CategorySummaryDto> UpdateCategoryAsync(int id, SaveCategoryRequest req, CancellationToken ct = default)
    {
        using var resp = await _http.PutAsJsonAsync($"/api/v1/categories/{id}", req, ct);
        await EnsureSuccessAsync(resp, ct);
        return (await resp.Content.ReadFromJsonAsync<CategorySummaryDto>(ct))!;
    }

    public async Task DeleteCategoryAsync(int id, CancellationToken ct = default)
    {
        using var resp = await _http.DeleteAsync($"/api/v1/categories/{id}", ct);
        await EnsureSuccessAsync(resp, ct);
    }

    // Family Members
    public async Task<List<FamilyMemberSummaryDto>> GetFamilyMembersAsync(bool includeInactive = true, CancellationToken ct = default)
    {
        var data = await _http.GetFromJsonAsync<List<FamilyMemberSummaryDto>>($"/api/v1/family-members?includeInactive={includeInactive}", ct) ?? new();
        _connectivity?.UpdateServerReachable(true);
        _connectivity?.RecordSuccessfulSync();
        await Tier2SnapshotHelper.SaveSnapshotAsync(
            _jsRuntime,
            includeInactive ? FamilyMembersAllCacheKey : FamilyMembersActiveCacheKey,
            data);
        if (includeInactive)
        {
            await Tier2SnapshotHelper.SaveSnapshotAsync(
                _jsRuntime,
                FamilyMembersActiveCacheKey,
                data.Where(m => m.IsActive).ToList());
        }
        return data;
    }

    public async Task<(List<FamilyMemberSummaryDto>? Data, bool FromCache)> GetFamilyMembersWithCacheAsync(bool includeInactive = true, CancellationToken ct = default)
    {
        try
        {
            var data = await GetFamilyMembersAsync(includeInactive, ct);
            return (data, false);
        }
        catch (HttpRequestException)
        {
            _connectivity?.UpdateServerReachable(false);
        }
        catch
        {
        }

        var key = includeInactive ? FamilyMembersAllCacheKey : FamilyMembersActiveCacheKey;
        var cached = await Tier2SnapshotHelper.GetSnapshotAsync<List<FamilyMemberSummaryDto>>(_jsRuntime, key);
        if (cached == null && includeInactive)
        {
            cached = await Tier2SnapshotHelper.GetSnapshotAsync<List<FamilyMemberSummaryDto>>(_jsRuntime, FamilyMembersActiveCacheKey);
        }
        return (cached, true);
    }

    public async Task<FamilyMemberSummaryDto> CreateFamilyMemberAsync(string name, CancellationToken ct = default)
    {
        using var resp = await _http.PostAsJsonAsync("/api/v1/family-members", new CreateFamilyMemberRequest { Name = name }, ct);
        await EnsureSuccessAsync(resp, ct);
        return (await resp.Content.ReadFromJsonAsync<FamilyMemberSummaryDto>(ct))!;
    }

    public async Task<FamilyMemberSummaryDto> UpdateFamilyMemberAsync(int id, UpdateFamilyMemberRequest req, CancellationToken ct = default)
    {
        using var resp = await _http.PutAsJsonAsync($"/api/v1/family-members/{id}", req, ct);
        await EnsureSuccessAsync(resp, ct);
        return (await resp.Content.ReadFromJsonAsync<FamilyMemberSummaryDto>(ct))!;
    }

    public async Task DeactivateFamilyMemberAsync(int id, CancellationToken ct = default)
    {
        using var resp = await _http.PostAsync($"/api/v1/family-members/{id}/deactivate", null, ct);
        await EnsureSuccessAsync(resp, ct);
    }

    public async Task ReactivateFamilyMemberAsync(int id, CancellationToken ct = default)
    {
        using var resp = await _http.PostAsync($"/api/v1/family-members/{id}/reactivate", null, ct);
        await EnsureSuccessAsync(resp, ct);
    }

    public async Task DeleteFamilyMemberAsync(int id, CancellationToken ct = default)
    {
        using var resp = await _http.DeleteAsync($"/api/v1/family-members/{id}", ct);
        await EnsureSuccessAsync(resp, ct);
    }

    // Push
    public async Task<PushStatusResponseDto?> GetPushStatusAsync(string? endpoint = null, CancellationToken ct = default)
    {
        var url = string.IsNullOrWhiteSpace(endpoint)
            ? "/api/v1/push/status"
            : $"/api/v1/push/status?endpoint={Uri.EscapeDataString(endpoint)}";
        return await _http.GetFromJsonAsync<PushStatusResponseDto>(url, ct);
    }

    public async Task SubscribePushAsync(PushSubscribeRequest req, CancellationToken ct = default)
    {
        using var resp = await _http.PostAsJsonAsync("/api/v1/push/subscribe", req, ct);
        await EnsureSuccessAsync(resp, ct);
    }

    public async Task UnsubscribePushAsync(string endpoint, CancellationToken ct = default)
    {
        using var resp = await _http.PostAsJsonAsync("/api/v1/push/unsubscribe", new PushEndpointRequest { Endpoint = endpoint }, ct);
        await EnsureSuccessAsync(resp, ct);
    }

    public async Task<(bool Success, string Message)> SendTestPushResultAsync(string endpoint, CancellationToken ct = default)
    {
        using var resp = await _http.PostAsJsonAsync("/api/v1/push/test", new PushEndpointRequest { Endpoint = endpoint }, ct);
        await EnsureSuccessAsync(resp, ct);
        var res = await resp.Content.ReadFromJsonAsync<PushTestResponse>(ct);
        return (res?.Success ?? true, res?.Message ?? "Testnotis skickad.");
    }

    public async Task<string> SendTestPushAsync(string endpoint, CancellationToken ct = default)
    {
        var (_, message) = await SendTestPushResultAsync(endpoint, ct);
        return message;
    }

    // Recipe Save / Upload / Import
    public async Task<int> CreateRecipeAsync(SaveRecipeRequest req, CancellationToken ct = default)
    {
        using var resp = await _http.PostAsJsonAsync("/api/v1/recipes", req, ct);
        await EnsureSuccessAsync(resp, ct);
        var res = await resp.Content.ReadFromJsonAsync<IdResponse>(ct);
        return res?.Id ?? 0;
    }

    public async Task<int> UpdateRecipeAsync(int id, SaveRecipeRequest req, CancellationToken ct = default)
    {
        using var resp = await _http.PutAsJsonAsync($"/api/v1/recipes/{id}", req, ct);
        await EnsureSuccessAsync(resp, ct);
        var res = await resp.Content.ReadFromJsonAsync<IdResponse>(ct);
        return res?.Id ?? id;
    }

    public async Task<string?> UploadRecipeImageAsync(IBrowserFile file, CancellationToken ct = default)
    {
        using var content = new MultipartFormDataContent();
        await using var stream = file.OpenReadStream(10 * 1024 * 1024, ct);
        using var fileContent = new StreamContent(stream);
        content.Add(fileContent, "file", file.Name);
        using var resp = await _http.PostAsync("/api/v1/recipes/image", content, ct);
        await EnsureSuccessAsync(resp, ct);
        var res = await resp.Content.ReadFromJsonAsync<ImageUploadResponse>(ct);
        return res?.ImagePath;
    }

    public async Task<string?> DownloadRemoteRecipeImageAsync(string remoteImageUrl, string? baseUrl = null, CancellationToken ct = default)
    {
        using var resp = await _http.PostAsJsonAsync("/api/v1/recipes/image/download", new DownloadRemoteImageRequest
        {
            RemoteImageUrl = remoteImageUrl,
            BaseUrl = baseUrl
        }, ct);
        await EnsureSuccessAsync(resp, ct);
        var res = await resp.Content.ReadFromJsonAsync<ImageUploadResponse>(ct);
        return res?.ImagePath;
    }

    public async Task DeleteRecipeImageAsync(string imagePath, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(imagePath)) return;
        using var resp = await _http.PostAsJsonAsync("/api/v1/recipes/image/delete", new DeleteRecipeImageRequest { ImagePath = imagePath }, ct);
        await EnsureSuccessAsync(resp, ct);
    }

    public async Task<ImportedRecipeDraftDto> ImportFromUrlAsync(string url, CancellationToken ct = default)
    {
        using var resp = await _http.PostAsJsonAsync("/api/v1/import/url", new ImportUrlRequest { Url = url }, ct);
        await EnsureSuccessAsync(resp, ct);
        return (await resp.Content.ReadFromJsonAsync<ImportedRecipeDraftDto>(ct))!;
    }

    public async Task<ImportedRecipeDraftDto> ImportFromTextAsync(string text, string? fallbackSourceUrl = null, string? mode = null, CancellationToken ct = default)
    {
        using var resp = await _http.PostAsJsonAsync("/api/v1/import/text", new ImportTextRequest
        {
            Text = text,
            FallbackSourceUrl = fallbackSourceUrl,
            Mode = mode
        }, ct);
        await EnsureSuccessAsync(resp, ct);
        return (await resp.Content.ReadFromJsonAsync<ImportedRecipeDraftDto>(ct))!;
    }

    // Backup & Disaster Recovery (BACKUP-1.0)
    public async Task<BackupOverviewDto> GetBackupOverviewAsync(CancellationToken ct = default)
    {
        var data = await _http.GetFromJsonAsync<BackupOverviewDto>("/api/v1/backups", ct) ?? new BackupOverviewDto();
        _connectivity?.UpdateServerReachable(true);
        return data;
    }

    public async Task<BackupRunResultDto> RunManualBackupAsync(CancellationToken ct = default)
    {
        using var resp = await _http.PostAsync("/api/v1/backups/run", null, ct);
        if (resp.StatusCode == System.Net.HttpStatusCode.InternalServerError)
        {
            var failed = await resp.Content.ReadFromJsonAsync<BackupRunResultDto>(ct);
            if (failed != null) return failed;
        }
        await EnsureSuccessAsync(resp, ct);
        return (await resp.Content.ReadFromJsonAsync<BackupRunResultDto>(ct))!;
    }

    public async Task<RestoreJobStatusDto> StartBackupRestoreAsync(string backupId, CancellationToken ct = default)
    {
        using var resp = await _http.PostAsync($"/api/v1/backups/{Uri.EscapeDataString(backupId)}/restore", null, ct);
        await EnsureSuccessAsync(resp, ct);
        return (await resp.Content.ReadFromJsonAsync<RestoreJobStatusDto>(ct))!;
    }

    public async Task<RestoreJobStatusDto?> GetRestoreStatusAsync(CancellationToken ct = default)
    {
        return await _http.GetFromJsonAsync<RestoreJobStatusDto>("/api/v1/backups/restore/status", ct);
    }

    public async Task<BackupRestoreResult> RestoreBackupAsync(IBrowserFile file, bool replaceExisting, CancellationToken ct = default)
    {
        using var content = new MultipartFormDataContent();
        await using var stream = file.OpenReadStream(100L * 1024 * 1024, ct);
        using var fileContent = new StreamContent(stream);
        content.Add(fileContent, "file", file.Name);
        using var resp = await _http.PostAsync($"/api/v1/backup/restore?replaceExisting={replaceExisting}", content, ct);
        await EnsureSuccessAsync(resp, ct);
        return (await resp.Content.ReadFromJsonAsync<BackupRestoreResult>(ct))!;
    }

    // Receipt OCR POC
    public async Task<ReceiptOcrResult> RecognizeReceiptAsync(IBrowserFile file, int psm, ReceiptPreprocessingMode preprocessing, CancellationToken ct = default)
    {
        using var content = new MultipartFormDataContent();
        await using var stream = file.OpenReadStream(10 * 1024 * 1024, ct);
        using var fileContent = new StreamContent(stream);
        content.Add(fileContent, "file", file.Name);
        using var resp = await _http.PostAsync($"/api/v1/finances/ocr?psm={psm}&preprocessing={preprocessing}", content, ct);
        await EnsureSuccessAsync(resp, ct);
        return (await resp.Content.ReadFromJsonAsync<ReceiptOcrResult>(ct))!;
    }

    public async Task<ReceiptOcrResult> RecognizeReceiptBytesAsync(byte[] imageBytes, string fileName, int psm, ReceiptPreprocessingMode preprocessing, CancellationToken ct = default)
    {
        using var content = new MultipartFormDataContent();
        using var fileContent = new ByteArrayContent(imageBytes);
        content.Add(fileContent, "file", fileName);
        using var resp = await _http.PostAsync($"/api/v1/finances/ocr?psm={psm}&preprocessing={preprocessing}", content, ct);
        await EnsureSuccessAsync(resp, ct);
        return (await resp.Content.ReadFromJsonAsync<ReceiptOcrResult>(ct))!;
    }

    private static async Task EnsureSuccessAsync(HttpResponseMessage resp, CancellationToken ct)
    {
        if (resp.IsSuccessStatusCode) return;
        string? msg = null;
        try
        {
            var err = await resp.Content.ReadFromJsonAsync<ErrorDto>(ct);
            msg = err?.Error;
        }
        catch
        {
        }
        throw new InvalidOperationException(msg ?? $"Begäran misslyckades ({(int)resp.StatusCode}).");
    }

    private sealed class IdResponse { public int Id { get; set; } }
    private sealed class ImageUploadResponse { public string? ImagePath { get; set; } }
    private sealed class PushTestResponse { public bool Success { get; set; } public string? Message { get; set; } }
    private sealed class ErrorDto { public string? Error { get; set; } }
}
