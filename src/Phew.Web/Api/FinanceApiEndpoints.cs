using System.Globalization;
using Phew.Core.Interfaces;
using Phew.Core.Models;
using Phew.Infrastructure.Services;

namespace Phew.Web.Api;

public static class FinanceApiEndpoints
{
    public static void MapFinanceApiEndpoints(this WebApplication app)
    {
        var group = app.MapGroup("/api/v1/finance");

        group.MapGet("/categories", async (
            HttpContext httpContext,
            bool? includeArchived,
            ExpenseService expenseService,
            CancellationToken ct) =>
        {
            ApiSecurityHelpers.SetNoStoreHeaders(httpContext.Response);
            var categories = await expenseService.GetCategoriesAsync(includeArchived ?? false, ct);
            return Results.Ok(categories);
        });

        group.MapGet("/overview", async (
            HttpContext httpContext,
            int? year,
            int? month,
            string? fromDate,
            string? toDate,
            int? categoryId,
            string? merchant,
            ILocalDateProvider localDateProvider,
            ExpenseService expenseService,
            CancellationToken ct) =>
        {
            ApiSecurityHelpers.SetNoStoreHeaders(httpContext.Response);

            var today = localDateProvider.GetLocalToday();
            var targetYear = year ?? today.Year;
            var targetMonth = month ?? today.Month;

            if (!TryParseOptionalDate(fromDate, out var parsedFrom, out var fromError))
            {
                return Results.BadRequest(new { error = fromError });
            }

            if (!TryParseOptionalDate(toDate, out var parsedTo, out var toError))
            {
                return Results.BadRequest(new { error = toError });
            }

            try
            {
                var filter = new ExpenseFilterQuery
                {
                    Year = targetYear,
                    Month = targetMonth,
                    FromDate = parsedFrom,
                    ToDate = parsedTo,
                    CategoryId = categoryId,
                    Merchant = merchant
                };

                var overview = await expenseService.GetOverviewAsync(targetYear, targetMonth, filter, ct);
                return Results.Ok(overview);
            }
            catch (ArgumentException ex)
            {
                return Results.BadRequest(new { error = ex.Message });
            }
        });

        group.MapGet("/expenses", async (
            HttpContext httpContext,
            int? year,
            int? month,
            string? fromDate,
            string? toDate,
            int? categoryId,
            string? merchant,
            ExpenseService expenseService,
            CancellationToken ct) =>
        {
            ApiSecurityHelpers.SetNoStoreHeaders(httpContext.Response);

            if (!TryParseOptionalDate(fromDate, out var parsedFrom, out var fromError))
            {
                return Results.BadRequest(new { error = fromError });
            }

            if (!TryParseOptionalDate(toDate, out var parsedTo, out var toError))
            {
                return Results.BadRequest(new { error = toError });
            }

            try
            {
                var filter = new ExpenseFilterQuery
                {
                    Year = year,
                    Month = month,
                    FromDate = parsedFrom,
                    ToDate = parsedTo,
                    CategoryId = categoryId,
                    Merchant = merchant
                };

                var expenses = await expenseService.GetExpensesAsync(filter, ct);
                return Results.Ok(expenses);
            }
            catch (ArgumentException ex)
            {
                return Results.BadRequest(new { error = ex.Message });
            }
        });

        group.MapGet("/expenses/{id:int}", async (
            HttpContext httpContext,
            int id,
            ExpenseService expenseService,
            CancellationToken ct) =>
        {
            ApiSecurityHelpers.SetNoStoreHeaders(httpContext.Response);
            var expense = await expenseService.GetByIdAsync(id, ct);
            return expense == null ? Results.NotFound() : Results.Ok(expense);
        });

        group.MapPost("/expenses", async (
            SaveExpenseRequest? request,
            ExpenseService expenseService,
            CancellationToken ct) =>
        {
            if (request == null)
            {
                return Results.BadRequest(new { error = "Utgiftsdata saknas." });
            }

            try
            {
                var created = await expenseService.CreateExpenseAsync(request.ToDraft(), ct);
                return Results.Created($"/api/v1/finance/expenses/{created.Id}", created);
            }
            catch (ArgumentException ex)
            {
                return Results.BadRequest(new { error = ex.Message });
            }
        }).RequireSameOrigin();

        group.MapPut("/expenses/{id:int}", async (
            int id,
            SaveExpenseRequest? request,
            ExpenseService expenseService,
            CancellationToken ct) =>
        {
            if (request == null)
            {
                return Results.BadRequest(new { error = "Utgiftsdata saknas." });
            }

            try
            {
                var updated = await expenseService.UpdateExpenseAsync(id, request.ToDraft(), ct);
                return Results.Ok(updated);
            }
            catch (KeyNotFoundException ex)
            {
                return Results.NotFound(new { error = ex.Message });
            }
            catch (ArgumentException ex)
            {
                return Results.BadRequest(new { error = ex.Message });
            }
        }).RequireSameOrigin();

        group.MapDelete("/expenses/{id:int}", async (
            int id,
            ExpenseService expenseService,
            CancellationToken ct) =>
        {
            var deleted = await expenseService.DeleteExpenseAsync(id, ct);
            return deleted ? Results.Ok(new { deleted = true }) : Results.NotFound();
        }).RequireSameOrigin();

        group.MapGet("/merchants", HandleMerchantDiscoveryAsync);

        group.MapPost("/expenses/quick", HandleQuickExpenseAsync)
            .RequireSameOrigin();

        // Voice / Home Assistant / Jarvis integration routes (consistent with /api/voice/shopping-list/add)
        var voiceGroup = app.MapGroup("/api/voice/finance");
        voiceGroup.MapGet("/merchants", HandleMerchantDiscoveryAsync);
        voiceGroup.MapPost("/add", HandleQuickExpenseAsync)
            .RequireSameOrigin();

        // Merchant management endpoints
        group.MapGet("/merchants/manage", async (
            HttpContext httpContext,
            bool? includeArchived,
            string? search,
            ExpenseService expenseService,
            CancellationToken ct) =>
        {
            ApiSecurityHelpers.SetNoStoreHeaders(httpContext.Response);
            var merchants = await expenseService.GetMerchantsAsync(includeArchived ?? true, search, ct);
            return Results.Ok(merchants);
        });

        group.MapPost("/merchants", async (
            SaveMerchantRequest? request,
            ExpenseService expenseService,
            CancellationToken ct) =>
        {
            if (request == null) return Results.BadRequest(new { error = "Butiksdata saknas." });
            try
            {
                var created = await expenseService.CreateMerchantAsync(request, ct);
                return Results.Created($"/api/v1/finance/merchants/{created.Id}", created);
            }
            catch (ArgumentException ex)
            {
                return Results.BadRequest(new { error = ex.Message });
            }
        }).RequireSameOrigin();

        group.MapPut("/merchants/{id:int}", async (
            int id,
            SaveMerchantRequest? request,
            ExpenseService expenseService,
            CancellationToken ct) =>
        {
            if (request == null) return Results.BadRequest(new { error = "Butiksdata saknas." });
            try
            {
                var updated = await expenseService.UpdateMerchantAsync(id, request, ct);
                return Results.Ok(updated);
            }
            catch (KeyNotFoundException ex)
            {
                return Results.NotFound(new { error = ex.Message });
            }
            catch (ArgumentException ex)
            {
                return Results.BadRequest(new { error = ex.Message });
            }
        }).RequireSameOrigin();

        group.MapPost("/merchants/{id:int}/aliases", async (
            int id,
            AddMerchantAliasRequest? request,
            ExpenseService expenseService,
            CancellationToken ct) =>
        {
            if (request == null) return Results.BadRequest(new { error = "Alias saknas." });
            try
            {
                var updated = await expenseService.AddMerchantAliasAsync(id, request.Alias, ct);
                return Results.Ok(updated);
            }
            catch (KeyNotFoundException ex)
            {
                return Results.NotFound(new { error = ex.Message });
            }
            catch (ArgumentException ex)
            {
                return Results.BadRequest(new { error = ex.Message });
            }
        }).RequireSameOrigin();

        group.MapDelete("/merchants/{id:int}/aliases/{aliasId:int}", async (
            int id,
            int aliasId,
            ExpenseService expenseService,
            CancellationToken ct) =>
        {
            try
            {
                var updated = await expenseService.RemoveMerchantAliasAsync(id, aliasId, ct);
                return Results.Ok(updated);
            }
            catch (KeyNotFoundException ex)
            {
                return Results.NotFound(new { error = ex.Message });
            }
        }).RequireSameOrigin();

        group.MapPost("/merchants/{id:int}/archive", async (
            int id,
            ExpenseService expenseService,
            CancellationToken ct) =>
        {
            try
            {
                var updated = await expenseService.ArchiveMerchantAsync(id, ct);
                return Results.Ok(updated);
            }
            catch (KeyNotFoundException ex)
            {
                return Results.NotFound(new { error = ex.Message });
            }
        }).RequireSameOrigin();

        group.MapPost("/merchants/{id:int}/restore", async (
            int id,
            ExpenseService expenseService,
            CancellationToken ct) =>
        {
            try
            {
                var updated = await expenseService.RestoreMerchantAsync(id, ct);
                return Results.Ok(updated);
            }
            catch (KeyNotFoundException ex)
            {
                return Results.NotFound(new { error = ex.Message });
            }
            catch (ArgumentException ex)
            {
                return Results.BadRequest(new { error = ex.Message });
            }
        }).RequireSameOrigin();

        group.MapDelete("/merchants/{id:int}", async (
            int id,
            ExpenseService expenseService,
            CancellationToken ct) =>
        {
            try
            {
                var deleted = await expenseService.DeleteMerchantAsync(id, ct);
                return deleted ? Results.Ok(new { deleted = true }) : Results.NotFound();
            }
            catch (InvalidOperationException ex)
            {
                return Results.Conflict(new { error = ex.Message });
            }
        }).RequireSameOrigin();

        group.MapPost("/merchants/merge", async (
            MergeMerchantsRequest? request,
            ExpenseService expenseService,
            CancellationToken ct) =>
        {
            if (request == null) return Results.BadRequest(new { error = "Sammanslagningsdata saknas." });
            try
            {
                var merged = await expenseService.MergeMerchantsAsync(request.SourceMerchantId, request.DestinationMerchantId, ct);
                return Results.Ok(merged);
            }
            catch (KeyNotFoundException ex)
            {
                return Results.NotFound(new { error = ex.Message });
            }
            catch (ArgumentException ex)
            {
                return Results.BadRequest(new { error = ex.Message });
            }
        }).RequireSameOrigin();

        // Expense category management endpoints
        group.MapPost("/categories", async (
            SaveExpenseCategoryRequest? request,
            ExpenseService expenseService,
            CancellationToken ct) =>
        {
            if (request == null) return Results.BadRequest(new { error = "Kategoridata saknas." });
            try
            {
                var created = await expenseService.CreateCategoryAsync(request, ct);
                return Results.Created($"/api/v1/finance/categories/{created.Id}", created);
            }
            catch (ArgumentException ex)
            {
                return Results.BadRequest(new { error = ex.Message });
            }
        }).RequireSameOrigin();

        group.MapPut("/categories/{id:int}", async (
            int id,
            SaveExpenseCategoryRequest? request,
            ExpenseService expenseService,
            CancellationToken ct) =>
        {
            if (request == null) return Results.BadRequest(new { error = "Kategoridata saknas." });
            try
            {
                var updated = await expenseService.UpdateCategoryAsync(id, request, ct);
                return Results.Ok(updated);
            }
            catch (KeyNotFoundException ex)
            {
                return Results.NotFound(new { error = ex.Message });
            }
            catch (ArgumentException ex)
            {
                return Results.BadRequest(new { error = ex.Message });
            }
        }).RequireSameOrigin();

        group.MapPost("/categories/{id:int}/archive", async (
            int id,
            ArchiveExpenseCategoryRequest? request,
            ExpenseService expenseService,
            CancellationToken ct) =>
        {
            try
            {
                var updated = await expenseService.ArchiveCategoryAsync(id, request?.ReplacementDefaultCategoryId, ct);
                return Results.Ok(updated);
            }
            catch (KeyNotFoundException ex)
            {
                return Results.NotFound(new { error = ex.Message });
            }
            catch (CategoryArchiveRequiresReplacementException ex)
            {
                return Results.Conflict(new
                {
                    error = "replacement_required",
                    message = ex.Message,
                    affectedMerchantCount = ex.AffectedMerchantCount
                });
            }
            catch (ArgumentException ex)
            {
                return Results.BadRequest(new { error = ex.Message });
            }
        }).RequireSameOrigin();

        group.MapPost("/categories/{id:int}/restore", async (
            int id,
            ExpenseService expenseService,
            CancellationToken ct) =>
        {
            try
            {
                var updated = await expenseService.RestoreCategoryAsync(id, ct);
                return Results.Ok(updated);
            }
            catch (KeyNotFoundException ex)
            {
                return Results.NotFound(new { error = ex.Message });
            }
        }).RequireSameOrigin();

        group.MapDelete("/categories/{id:int}", async (
            int id,
            ExpenseService expenseService,
            CancellationToken ct) =>
        {
            try
            {
                var deleted = await expenseService.DeleteCategoryAsync(id, ct);
                return deleted ? Results.Ok(new { deleted = true }) : Results.NotFound();
            }
            catch (InvalidOperationException ex)
            {
                return Results.Conflict(new { error = ex.Message });
            }
        }).RequireSameOrigin();

        group.MapGet("/analytics", async (
            HttpContext httpContext,
            int? preset,
            string? fromDate,
            string? toDate,
            int? categoryId,
            string? merchant,
            FinanceAnalyticsService analyticsService,
            CancellationToken ct) =>
        {
            ApiSecurityHelpers.SetNoStoreHeaders(httpContext.Response);

            if (!TryParseOptionalDate(fromDate, out var parsedFrom, out var fromError))
            {
                return Results.BadRequest(new { error = fromError });
            }

            if (!TryParseOptionalDate(toDate, out var parsedTo, out var toError))
            {
                return Results.BadRequest(new { error = toError });
            }

            var resolvedPreset = preset.HasValue && Enum.IsDefined(typeof(AnalyticsPeriodPreset), preset.Value)
                ? (AnalyticsPeriodPreset)preset.Value
                : AnalyticsPeriodPreset.Last6Months;

            try
            {
                var dto = await analyticsService.GetAnalyticsAsync(new FinanceAnalyticsQuery
                {
                    Preset = resolvedPreset,
                    FromDate = parsedFrom,
                    ToDate = parsedTo,
                    CategoryId = categoryId,
                    Merchant = merchant
                }, ct);
                return Results.Ok(dto);
            }
            catch (ArgumentException ex)
            {
                return Results.BadRequest(new { error = ex.Message });
            }
        });

        // Budgets (ECON-4)
        group.MapGet("/budgets", async (
            HttpContext httpContext,
            int? year,
            int? month,
            ILocalDateProvider localDateProvider,
            BudgetService budgetService,
            CancellationToken ct) =>
        {
            ApiSecurityHelpers.SetNoStoreHeaders(httpContext.Response);
            var today = localDateProvider.GetLocalToday();
            try
            {
                var overview = await budgetService.GetOverviewAsync(year ?? today.Year, month ?? today.Month, ct);
                return Results.Ok(overview);
            }
            catch (ArgumentException ex)
            {
                return Results.BadRequest(new { error = ex.Message });
            }
        });

        group.MapPost("/budgets", async (
            SaveBudgetRequest? request,
            BudgetService budgetService,
            CancellationToken ct) =>
        {
            if (request == null)
            {
                return Results.BadRequest(new { error = "Budgetdata saknas." });
            }

            try
            {
                var saved = await budgetService.SaveBudgetAsync(request, ct);
                return Results.Ok(saved);
            }
            catch (ArgumentException ex)
            {
                return Results.BadRequest(new { error = ex.Message });
            }
        }).RequireSameOrigin();

        group.MapPost("/budgets/pause", async (
            int? categoryId,
            int year,
            int month,
            BudgetService budgetService,
            CancellationToken ct) =>
        {
            try
            {
                await budgetService.SetBudgetActiveAsync(categoryId, year, month, isActive: false, ct);
                return Results.Ok(new { paused = true });
            }
            catch (KeyNotFoundException)
            {
                return Results.NotFound();
            }
            catch (ArgumentException ex)
            {
                return Results.BadRequest(new { error = ex.Message });
            }
        }).RequireSameOrigin();

        group.MapPost("/budgets/resume", async (
            int? categoryId,
            int year,
            int month,
            BudgetService budgetService,
            CancellationToken ct) =>
        {
            try
            {
                await budgetService.SetBudgetActiveAsync(categoryId, year, month, isActive: true, ct);
                return Results.Ok(new { resumed = true });
            }
            catch (KeyNotFoundException)
            {
                return Results.NotFound();
            }
            catch (ArgumentException ex)
            {
                return Results.BadRequest(new { error = ex.Message });
            }
        }).RequireSameOrigin();

        group.MapDelete("/budgets", async (
            int? categoryId,
            BudgetService budgetService,
            CancellationToken ct) =>
        {
            var deleted = await budgetService.DeleteBudgetAsync(categoryId, ct);
            return deleted ? Results.NoContent() : Results.NotFound();
        }).RequireSameOrigin();

        // Recurring expenses (ECON-2)
        group.MapGet("/recurring", async (
            HttpContext httpContext,
            RecurringExpenseService recurringService,
            CancellationToken ct) =>
        {
            ApiSecurityHelpers.SetNoStoreHeaders(httpContext.Response);
            var overview = await recurringService.GetOverviewAsync(ct);
            return Results.Ok(overview);
        });

        group.MapGet("/recurring/rules/{id:int}/occurrences", async (
            int id,
            HttpContext httpContext,
            RecurringExpenseService recurringService,
            CancellationToken ct) =>
        {
            ApiSecurityHelpers.SetNoStoreHeaders(httpContext.Response);
            var occurrences = await recurringService.GetRuleOccurrencesAsync(id, ct);
            return Results.Ok(occurrences);
        });

        group.MapPost("/recurring/rules", async (
            SaveRecurringExpenseRuleRequest? request,
            RecurringExpenseService recurringService,
            CancellationToken ct) =>
        {
            if (request == null)
            {
                return Results.BadRequest(new { error = "Regeldata saknas." });
            }

            try
            {
                var created = await recurringService.CreateRuleAsync(request, ct);
                return Results.Created($"/api/v1/finance/recurring/rules/{created.Id}", created);
            }
            catch (ArgumentException ex)
            {
                return Results.BadRequest(new { error = ex.Message });
            }
        }).RequireSameOrigin();

        group.MapPut("/recurring/rules/{id:int}", async (
            int id,
            SaveRecurringExpenseRuleRequest? request,
            RecurringExpenseService recurringService,
            CancellationToken ct) =>
        {
            if (request == null)
            {
                return Results.BadRequest(new { error = "Regeldata saknas." });
            }

            try
            {
                var updated = await recurringService.UpdateRuleAsync(id, request, ct);
                return Results.Ok(updated);
            }
            catch (KeyNotFoundException)
            {
                return Results.NotFound();
            }
            catch (ArgumentException ex)
            {
                return Results.BadRequest(new { error = ex.Message });
            }
        }).RequireSameOrigin();

        group.MapPost("/recurring/rules/{id:int}/pause", async (
            int id,
            RecurringExpenseService recurringService,
            CancellationToken ct) =>
        {
            try
            {
                var updated = await recurringService.SetRuleStatusAsync(id, RecurringExpenseStatus.Paused, ct);
                return Results.Ok(updated);
            }
            catch (KeyNotFoundException)
            {
                return Results.NotFound();
            }
        }).RequireSameOrigin();

        group.MapPost("/recurring/rules/{id:int}/resume", async (
            int id,
            RecurringExpenseService recurringService,
            CancellationToken ct) =>
        {
            try
            {
                var updated = await recurringService.SetRuleStatusAsync(id, RecurringExpenseStatus.Active, ct);
                return Results.Ok(updated);
            }
            catch (KeyNotFoundException)
            {
                return Results.NotFound();
            }
        }).RequireSameOrigin();

        group.MapDelete("/recurring/rules/{id:int}", async (
            int id,
            RecurringExpenseService recurringService,
            CancellationToken ct) =>
        {
            var deleted = await recurringService.DeleteRuleAsync(id, ct);
            return deleted ? Results.NoContent() : Results.NotFound();
        }).RequireSameOrigin();

        group.MapPost("/recurring/occurrences/{id:int}/confirm", async (
            int id,
            ConfirmRecurringOccurrenceRequest? request,
            RecurringExpenseService recurringService,
            CancellationToken ct) =>
        {
            try
            {
                var expense = await recurringService.ConfirmOccurrenceAsync(id, request ?? new ConfirmRecurringOccurrenceRequest(), ct);
                return Results.Ok(expense);
            }
            catch (KeyNotFoundException)
            {
                return Results.NotFound();
            }
            catch (InvalidOperationException ex)
            {
                return Results.Conflict(new { error = ex.Message });
            }
            catch (ArgumentException ex)
            {
                return Results.BadRequest(new { error = ex.Message });
            }
        }).RequireSameOrigin();

        group.MapPost("/recurring/occurrences/{id:int}/skip", async (
            int id,
            RecurringExpenseService recurringService,
            CancellationToken ct) =>
        {
            try
            {
                var occ = await recurringService.SkipOccurrenceAsync(id, ct);
                return Results.Ok(occ);
            }
            catch (KeyNotFoundException)
            {
                return Results.NotFound();
            }
            catch (InvalidOperationException ex)
            {
                return Results.Conflict(new { error = ex.Message });
            }
        }).RequireSameOrigin();
    }

    private static async Task<IResult> HandleMerchantDiscoveryAsync(
        HttpContext httpContext,
        ExpenseService expenseService,
        CancellationToken ct)
    {
        ApiSecurityHelpers.SetNoStoreHeaders(httpContext.Response);
        var merchants = await expenseService.GetActiveMerchantsForDiscoveryAsync(ct);
        return Results.Ok(merchants);
    }

    private static async Task<IResult> HandleQuickExpenseAsync(
        QuickExpenseRequest? request,
        ExpenseService expenseService,
        CancellationToken ct)
    {
        var result = await expenseService.QuickRegisterExpenseAsync(request, ct);
        if (result.Response != null)
        {
            return Results.Created($"/api/v1/finance/expenses/{result.Response.ExpenseId}", result.Response);
        }

        return Results.Json(result.Error, statusCode: result.StatusCode);
    }

    private static bool TryParseOptionalDate(string? raw, out DateOnly? parsed, out string? error)
    {
        parsed = null;
        error = null;
        if (string.IsNullOrWhiteSpace(raw))
        {
            return true;
        }

        if (DateOnly.TryParseExact(raw.Trim(), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var value))
        {
            parsed = value;
            return true;
        }

        error = "Ogiltigt datumformat. Använd ÅÅÅÅ-MM-DD.";
        return false;
    }
}
