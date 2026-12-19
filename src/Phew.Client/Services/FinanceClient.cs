using System.Globalization;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.JSInterop;
using Phew.Core.Models;

namespace Phew.Client.Services;

public sealed class FinanceClient
{
    private const string OverviewCachePrefix = "finance_overview_";

    private readonly HttpClient _http;
    private readonly IJSRuntime? _jsRuntime;
    private readonly ConnectivityService? _connectivity;

    public FinanceClient(HttpClient http, IJSRuntime? jsRuntime = null, ConnectivityService? connectivity = null)
    {
        _http = http;
        _jsRuntime = jsRuntime;
        _connectivity = connectivity;
    }

    public async Task<(FinanceOverviewDto? Data, bool FromCache)> GetOverviewWithCacheAsync(
        int year,
        int month,
        ExpenseFilterQuery? filter = null,
        CancellationToken ct = default)
    {
        var url = BuildOverviewUrl(year, month, filter);
        var cacheKey = $"{OverviewCachePrefix}{year:D4}_{month:D2}";
        var isUnfilteredMonth = filter == null || !filter.HasActiveFilters;

        try
        {
            var data = await _http.GetFromJsonAsync<FinanceOverviewDto>(url, ct);
            if (data != null)
            {
                _connectivity?.UpdateServerReachable(true);
                _connectivity?.RecordSuccessfulSync();
                if (isUnfilteredMonth)
                {
                    await Tier2SnapshotHelper.SaveSnapshotAsync(_jsRuntime, cacheKey, data);
                }

                return (data, false);
            }
        }
        catch (HttpRequestException)
        {
            _connectivity?.UpdateServerReachable(false);
        }
        catch (TaskCanceledException) when (!ct.IsCancellationRequested)
        {
            _connectivity?.UpdateServerReachable(false);
        }
        catch
        {
        }

        if (isUnfilteredMonth)
        {
            var cached = await Tier2SnapshotHelper.GetSnapshotAsync<FinanceOverviewDto>(_jsRuntime, cacheKey);
            if (cached != null)
            {
                return (cached, true);
            }
        }

        return (null, true);
    }

    public async Task<ExpenseDto> CreateExpenseAsync(ExpenseDraft draft, CancellationToken ct = default)
    {
        var request = SaveExpenseRequest.FromDraft(draft);
        using var resp = await _http.PostAsJsonAsync("/api/v1/finance/expenses", request, ct);
        await EnsureSuccessAsync(resp, ct);
        _connectivity?.UpdateServerReachable(true);
        _connectivity?.RecordSuccessfulSync();
        return (await resp.Content.ReadFromJsonAsync<ExpenseDto>(ct))!;
    }

    public async Task<ExpenseDto> UpdateExpenseAsync(int id, ExpenseDraft draft, CancellationToken ct = default)
    {
        var request = SaveExpenseRequest.FromDraft(draft);
        using var resp = await _http.PutAsJsonAsync($"/api/v1/finance/expenses/{id}", request, ct);
        await EnsureSuccessAsync(resp, ct);
        _connectivity?.UpdateServerReachable(true);
        _connectivity?.RecordSuccessfulSync();
        return (await resp.Content.ReadFromJsonAsync<ExpenseDto>(ct))!;
    }

    public async Task DeleteExpenseAsync(int id, CancellationToken ct = default)
    {
        using var resp = await _http.DeleteAsync($"/api/v1/finance/expenses/{id}", ct);
        await EnsureSuccessAsync(resp, ct);
        _connectivity?.UpdateServerReachable(true);
        _connectivity?.RecordSuccessfulSync();
    }

    // Merchant management
    public async Task<List<MerchantDto>> GetMerchantsForManagementAsync(
        bool includeArchived = true,
        string? search = null,
        CancellationToken ct = default)
    {
        var url = $"/api/v1/finance/merchants/manage?includeArchived={includeArchived}";
        if (!string.IsNullOrWhiteSpace(search))
        {
            url += $"&search={Uri.EscapeDataString(search.Trim())}";
        }

        var data = await _http.GetFromJsonAsync<List<MerchantDto>>(url, ct) ?? new();
        _connectivity?.UpdateServerReachable(true);
        return data;
    }

    public async Task<MerchantDto> CreateMerchantAsync(SaveMerchantRequest req, CancellationToken ct = default)
    {
        using var resp = await _http.PostAsJsonAsync("/api/v1/finance/merchants", req, ct);
        await EnsureSuccessAsync(resp, ct);
        _connectivity?.UpdateServerReachable(true);
        return (await resp.Content.ReadFromJsonAsync<MerchantDto>(ct))!;
    }

    public async Task<MerchantDto> UpdateMerchantAsync(int id, SaveMerchantRequest req, CancellationToken ct = default)
    {
        using var resp = await _http.PutAsJsonAsync($"/api/v1/finance/merchants/{id}", req, ct);
        await EnsureSuccessAsync(resp, ct);
        _connectivity?.UpdateServerReachable(true);
        return (await resp.Content.ReadFromJsonAsync<MerchantDto>(ct))!;
    }

    public async Task<MerchantDto> AddMerchantAliasAsync(int merchantId, string alias, CancellationToken ct = default)
    {
        using var resp = await _http.PostAsJsonAsync($"/api/v1/finance/merchants/{merchantId}/aliases", new AddMerchantAliasRequest { Alias = alias }, ct);
        await EnsureSuccessAsync(resp, ct);
        _connectivity?.UpdateServerReachable(true);
        return (await resp.Content.ReadFromJsonAsync<MerchantDto>(ct))!;
    }

    public async Task<MerchantDto> RemoveMerchantAliasAsync(int merchantId, int aliasId, CancellationToken ct = default)
    {
        using var resp = await _http.DeleteAsync($"/api/v1/finance/merchants/{merchantId}/aliases/{aliasId}", ct);
        await EnsureSuccessAsync(resp, ct);
        _connectivity?.UpdateServerReachable(true);
        return (await resp.Content.ReadFromJsonAsync<MerchantDto>(ct))!;
    }

    public async Task<MerchantDto> ArchiveMerchantAsync(int id, CancellationToken ct = default)
    {
        using var resp = await _http.PostAsync($"/api/v1/finance/merchants/{id}/archive", null, ct);
        await EnsureSuccessAsync(resp, ct);
        _connectivity?.UpdateServerReachable(true);
        return (await resp.Content.ReadFromJsonAsync<MerchantDto>(ct))!;
    }

    public async Task<MerchantDto> RestoreMerchantAsync(int id, CancellationToken ct = default)
    {
        using var resp = await _http.PostAsync($"/api/v1/finance/merchants/{id}/restore", null, ct);
        await EnsureSuccessAsync(resp, ct);
        _connectivity?.UpdateServerReachable(true);
        return (await resp.Content.ReadFromJsonAsync<MerchantDto>(ct))!;
    }

    public async Task DeleteMerchantAsync(int id, CancellationToken ct = default)
    {
        using var resp = await _http.DeleteAsync($"/api/v1/finance/merchants/{id}", ct);
        await EnsureSuccessAsync(resp, ct);
        _connectivity?.UpdateServerReachable(true);
    }

    public async Task<MerchantDto> MergeMerchantsAsync(int sourceMerchantId, int destinationMerchantId, CancellationToken ct = default)
    {
        using var resp = await _http.PostAsJsonAsync("/api/v1/finance/merchants/merge", new MergeMerchantsRequest
        {
            SourceMerchantId = sourceMerchantId,
            DestinationMerchantId = destinationMerchantId
        }, ct);
        await EnsureSuccessAsync(resp, ct);
        _connectivity?.UpdateServerReachable(true);
        return (await resp.Content.ReadFromJsonAsync<MerchantDto>(ct))!;
    }

    // Expense category management
    public async Task<List<ExpenseCategoryDto>> GetCategoriesAsync(bool includeArchived = true, CancellationToken ct = default)
    {
        var data = await _http.GetFromJsonAsync<List<ExpenseCategoryDto>>($"/api/v1/finance/categories?includeArchived={includeArchived}", ct) ?? new();
        _connectivity?.UpdateServerReachable(true);
        return data;
    }

    public async Task<ExpenseCategoryDto> CreateCategoryAsync(SaveExpenseCategoryRequest req, CancellationToken ct = default)
    {
        using var resp = await _http.PostAsJsonAsync("/api/v1/finance/categories", req, ct);
        await EnsureSuccessAsync(resp, ct);
        _connectivity?.UpdateServerReachable(true);
        return (await resp.Content.ReadFromJsonAsync<ExpenseCategoryDto>(ct))!;
    }

    public async Task<ExpenseCategoryDto> UpdateCategoryAsync(int id, SaveExpenseCategoryRequest req, CancellationToken ct = default)
    {
        using var resp = await _http.PutAsJsonAsync($"/api/v1/finance/categories/{id}", req, ct);
        await EnsureSuccessAsync(resp, ct);
        _connectivity?.UpdateServerReachable(true);
        return (await resp.Content.ReadFromJsonAsync<ExpenseCategoryDto>(ct))!;
    }

    public async Task<ExpenseCategoryDto> ArchiveCategoryAsync(int id, int? replacementDefaultCategoryId = null, CancellationToken ct = default)
    {
        using var resp = await _http.PostAsJsonAsync($"/api/v1/finance/categories/{id}/archive", new ArchiveExpenseCategoryRequest
        {
            ReplacementDefaultCategoryId = replacementDefaultCategoryId
        }, ct);

        if (resp.StatusCode == System.Net.HttpStatusCode.Conflict)
        {
            var body = await resp.Content.ReadAsStringAsync(ct);
            using var doc = JsonDocument.Parse(body);
            var msg = doc.RootElement.TryGetProperty("message", out var m) ? m.GetString() : "Ersättningskategori krävs.";
            var count = doc.RootElement.TryGetProperty("affectedMerchantCount", out var c) ? c.GetInt32() : 1;
            throw new InvalidOperationException($"REPLACEMENT_REQUIRED:{count}:{msg}");
        }

        await EnsureSuccessAsync(resp, ct);
        _connectivity?.UpdateServerReachable(true);
        return (await resp.Content.ReadFromJsonAsync<ExpenseCategoryDto>(ct))!;
    }

    public async Task<ExpenseCategoryDto> RestoreCategoryAsync(int id, CancellationToken ct = default)
    {
        using var resp = await _http.PostAsync($"/api/v1/finance/categories/{id}/restore", null, ct);
        await EnsureSuccessAsync(resp, ct);
        _connectivity?.UpdateServerReachable(true);
        return (await resp.Content.ReadFromJsonAsync<ExpenseCategoryDto>(ct))!;
    }

    public async Task DeleteCategoryAsync(int id, CancellationToken ct = default)
    {
        using var resp = await _http.DeleteAsync($"/api/v1/finance/categories/{id}", ct);
        await EnsureSuccessAsync(resp, ct);
        _connectivity?.UpdateServerReachable(true);
    }

    private static string BuildOverviewUrl(int year, int month, ExpenseFilterQuery? filter)
    {
        var queryParts = new List<string>
        {
            $"year={year}",
            $"month={month}"
        };

        if (filter != null)
        {
            if (filter.FromDate.HasValue)
            {
                queryParts.Add($"fromDate={filter.FromDate.Value.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)}");
            }

            if (filter.ToDate.HasValue)
            {
                queryParts.Add($"toDate={filter.ToDate.Value.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)}");
            }

            if (filter.CategoryId.HasValue)
            {
                queryParts.Add($"categoryId={filter.CategoryId.Value}");
            }

            if (!string.IsNullOrWhiteSpace(filter.Merchant))
            {
                queryParts.Add($"merchant={Uri.EscapeDataString(filter.Merchant.Trim())}");
            }
        }

        return "/api/v1/finance/overview?" + string.Join("&", queryParts);
    }

    // Analytics (ECON-3)
    public async Task<FinanceAnalyticsDto> GetAnalyticsAsync(
        FinanceAnalyticsQuery? query = null,
        CancellationToken ct = default)
    {
        query ??= new FinanceAnalyticsQuery();
        var parts = new List<string>
        {
            $"preset={(int)query.Preset}"
        };

        if (query.FromDate.HasValue)
        {
            parts.Add($"fromDate={query.FromDate.Value.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)}");
        }
        if (query.ToDate.HasValue)
        {
            parts.Add($"toDate={query.ToDate.Value.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)}");
        }
        if (query.CategoryId.HasValue)
        {
            parts.Add($"categoryId={query.CategoryId.Value}");
        }
        if (!string.IsNullOrWhiteSpace(query.Merchant))
        {
            parts.Add($"merchant={Uri.EscapeDataString(query.Merchant.Trim())}");
        }

        var url = "/api/v1/finance/analytics?" + string.Join("&", parts);
        var data = await _http.GetFromJsonAsync<FinanceAnalyticsDto>(url, ct) ?? new();
        _connectivity?.UpdateServerReachable(true);
        return data;
    }

    // Budgets (ECON-4)
    public async Task<BudgetOverviewDto> GetBudgetOverviewAsync(int year, int month, CancellationToken ct = default)
    {
        var data = await _http.GetFromJsonAsync<BudgetOverviewDto>($"/api/v1/finance/budgets?year={year}&month={month}", ct) ?? new();
        _connectivity?.UpdateServerReachable(true);
        return data;
    }

    public async Task<BudgetProgressDto> SaveBudgetAsync(SaveBudgetRequest request, CancellationToken ct = default)
    {
        using var resp = await _http.PostAsJsonAsync("/api/v1/finance/budgets", request, ct);
        await EnsureSuccessAsync(resp, ct);
        _connectivity?.UpdateServerReachable(true);
        return (await resp.Content.ReadFromJsonAsync<BudgetProgressDto>(ct))!;
    }

    public async Task PauseBudgetAsync(int? categoryId, int year, int month, CancellationToken ct = default)
    {
        var url = $"/api/v1/finance/budgets/pause?year={year}&month={month}" +
                  (categoryId.HasValue ? $"&categoryId={categoryId.Value}" : string.Empty);
        using var resp = await _http.PostAsync(url, null, ct);
        await EnsureSuccessAsync(resp, ct);
        _connectivity?.UpdateServerReachable(true);
    }

    public async Task ResumeBudgetAsync(int? categoryId, int year, int month, CancellationToken ct = default)
    {
        var url = $"/api/v1/finance/budgets/resume?year={year}&month={month}" +
                  (categoryId.HasValue ? $"&categoryId={categoryId.Value}" : string.Empty);
        using var resp = await _http.PostAsync(url, null, ct);
        await EnsureSuccessAsync(resp, ct);
        _connectivity?.UpdateServerReachable(true);
    }

    public async Task DeleteBudgetAsync(int? categoryId, CancellationToken ct = default)
    {
        var url = "/api/v1/finance/budgets" +
                  (categoryId.HasValue ? $"?categoryId={categoryId.Value}" : string.Empty);
        using var resp = await _http.DeleteAsync(url, ct);
        await EnsureSuccessAsync(resp, ct);
        _connectivity?.UpdateServerReachable(true);
    }

    // Recurring expenses (ECON-2)
    public async Task<RecurringOverviewDto> GetRecurringOverviewAsync(CancellationToken ct = default)
    {
        var data = await _http.GetFromJsonAsync<RecurringOverviewDto>("/api/v1/finance/recurring", ct) ?? new();
        _connectivity?.UpdateServerReachable(true);
        return data;
    }

    public async Task<List<RecurringExpenseOccurrenceDto>> GetRecurringRuleOccurrencesAsync(int ruleId, CancellationToken ct = default)
    {
        var data = await _http.GetFromJsonAsync<List<RecurringExpenseOccurrenceDto>>($"/api/v1/finance/recurring/rules/{ruleId}/occurrences", ct) ?? new();
        _connectivity?.UpdateServerReachable(true);
        return data;
    }

    public async Task<RecurringExpenseRuleDto> CreateRecurringRuleAsync(SaveRecurringExpenseRuleRequest req, CancellationToken ct = default)
    {
        using var resp = await _http.PostAsJsonAsync("/api/v1/finance/recurring/rules", req, ct);
        await EnsureSuccessAsync(resp, ct);
        _connectivity?.UpdateServerReachable(true);
        return (await resp.Content.ReadFromJsonAsync<RecurringExpenseRuleDto>(ct))!;
    }

    public async Task<RecurringExpenseRuleDto> UpdateRecurringRuleAsync(int id, SaveRecurringExpenseRuleRequest req, CancellationToken ct = default)
    {
        using var resp = await _http.PutAsJsonAsync($"/api/v1/finance/recurring/rules/{id}", req, ct);
        await EnsureSuccessAsync(resp, ct);
        _connectivity?.UpdateServerReachable(true);
        return (await resp.Content.ReadFromJsonAsync<RecurringExpenseRuleDto>(ct))!;
    }

    public async Task<RecurringExpenseRuleDto> PauseRecurringRuleAsync(int id, CancellationToken ct = default)
    {
        using var resp = await _http.PostAsync($"/api/v1/finance/recurring/rules/{id}/pause", null, ct);
        await EnsureSuccessAsync(resp, ct);
        _connectivity?.UpdateServerReachable(true);
        return (await resp.Content.ReadFromJsonAsync<RecurringExpenseRuleDto>(ct))!;
    }

    public async Task<RecurringExpenseRuleDto> ResumeRecurringRuleAsync(int id, CancellationToken ct = default)
    {
        using var resp = await _http.PostAsync($"/api/v1/finance/recurring/rules/{id}/resume", null, ct);
        await EnsureSuccessAsync(resp, ct);
        _connectivity?.UpdateServerReachable(true);
        return (await resp.Content.ReadFromJsonAsync<RecurringExpenseRuleDto>(ct))!;
    }

    public async Task DeleteRecurringRuleAsync(int id, CancellationToken ct = default)
    {
        using var resp = await _http.DeleteAsync($"/api/v1/finance/recurring/rules/{id}", ct);
        await EnsureSuccessAsync(resp, ct);
        _connectivity?.UpdateServerReachable(true);
    }

    public async Task<ExpenseDto> ConfirmRecurringOccurrenceAsync(int occurrenceId, ConfirmRecurringOccurrenceRequest req, CancellationToken ct = default)
    {
        using var resp = await _http.PostAsJsonAsync($"/api/v1/finance/recurring/occurrences/{occurrenceId}/confirm", req, ct);
        await EnsureSuccessAsync(resp, ct);
        _connectivity?.UpdateServerReachable(true);
        return (await resp.Content.ReadFromJsonAsync<ExpenseDto>(ct))!;
    }

    public async Task<RecurringExpenseOccurrenceDto> SkipRecurringOccurrenceAsync(int occurrenceId, CancellationToken ct = default)
    {
        using var resp = await _http.PostAsync($"/api/v1/finance/recurring/occurrences/{occurrenceId}/skip", null, ct);
        await EnsureSuccessAsync(resp, ct);
        _connectivity?.UpdateServerReachable(true);
        return (await resp.Content.ReadFromJsonAsync<RecurringExpenseOccurrenceDto>(ct))!;
    }

    private static async Task EnsureSuccessAsync(HttpResponseMessage response, CancellationToken ct)
    {
        if (response.IsSuccessStatusCode)
        {
            return;
        }

        var message = "Åtgärden kunde inte genomföras.";
        try
        {
            var body = await response.Content.ReadAsStringAsync(ct);
            if (!string.IsNullOrWhiteSpace(body))
            {
                using var doc = JsonDocument.Parse(body);
                if (doc.RootElement.TryGetProperty("error", out var errorProp) &&
                    errorProp.ValueKind == JsonValueKind.String &&
                    !string.IsNullOrWhiteSpace(errorProp.GetString()))
                {
                    message = errorProp.GetString()!;
                }
            }
        }
        catch
        {
        }

        throw new InvalidOperationException(message);
    }
}
