using Microsoft.AspNetCore.Http.Features;
using Phew.Core.Interfaces;
using Phew.Core.Models;
using Phew.Core.Services;
using Phew.Infrastructure.Importers;
using Phew.Infrastructure.Push;
using Phew.Infrastructure.Services;

namespace Phew.Web.Api;

public static class AdminApiEndpoints
{
    public static void MapAdminApiEndpoints(this WebApplication app)
    {
        // Categories
        var cats = app.MapGroup("/api/v1/categories");
        cats.MapGet("", async (HttpContext httpContext, CategoryService service, CancellationToken ct) =>
        {
            ApiSecurityHelpers.SetNoStoreHeaders(httpContext.Response);
            var list = await service.GetCategoriesAsync(ct);
            return Results.Ok(list.Select(c => new CategorySummaryDto
            {
                Id = c.Id,
                Name = c.Name,
                ColorHex = c.ColorHex,
                RecipeCount = c.RecipeCount
            }).ToList());
        });

        cats.MapPost("", async (SaveCategoryRequest request, CategoryService service, CancellationToken ct) =>
        {
            try
            {
                var created = await service.CreateCategoryAsync(new Category
                {
                    Name = request.Name.Trim(),
                    ColorHex = request.ColorHex
                }, ct);
                return Results.Ok(new CategorySummaryDto { Id = created.Id, Name = created.Name, ColorHex = created.ColorHex });
            }
            catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
            {
                return Results.BadRequest(new { error = ex.Message });
            }
        }).RequireSameOrigin();

        cats.MapPut("/{id:int}", async (int id, SaveCategoryRequest request, CategoryService service, CancellationToken ct) =>
        {
            try
            {
                var updated = await service.UpdateCategoryAsync(new Category
                {
                    Id = id,
                    Name = request.Name.Trim(),
                    ColorHex = request.ColorHex
                }, ct);
                return Results.Ok(new CategorySummaryDto { Id = updated.Id, Name = updated.Name, ColorHex = updated.ColorHex });
            }
            catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or KeyNotFoundException)
            {
                return Results.BadRequest(new { error = ex.Message });
            }
        }).RequireSameOrigin();

        cats.MapDelete("/{id:int}", async (int id, CategoryService service, CancellationToken ct) =>
        {
            await service.DeleteCategoryAsync(id, ct);
            return Results.Ok(new { deleted = true });
        }).RequireSameOrigin();

        // Family Members
        var family = app.MapGroup("/api/v1/family-members");
        family.MapGet("", async (bool? includeInactive, HttpContext httpContext, FamilyMemberService service, CancellationToken ct) =>
        {
            ApiSecurityHelpers.SetNoStoreHeaders(httpContext.Response);
            var list = await service.GetAllAsync(includeInactive ?? true, ct);
            return Results.Ok(list.Select(m => new FamilyMemberSummaryDto
            {
                Id = m.Id,
                Name = m.Name,
                ColorKey = m.ColorKey,
                IsActive = m.IsActive,
                SortOrder = m.SortOrder
            }).ToList());
        });

        family.MapPost("", async (CreateFamilyMemberRequest request, FamilyMemberService service, CancellationToken ct) =>
        {
            try
            {
                var created = await service.CreateAsync(request.Name, ct);
                return Results.Ok(new FamilyMemberSummaryDto
                {
                    Id = created.Id,
                    Name = created.Name,
                    ColorKey = created.ColorKey,
                    IsActive = created.IsActive,
                    SortOrder = created.SortOrder
                });
            }
            catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
            {
                return Results.BadRequest(new { error = ex.Message });
            }
        }).RequireSameOrigin();

        family.MapPut("/{id:int}", async (int id, UpdateFamilyMemberRequest request, FamilyMemberService service, CancellationToken ct) =>
        {
            try
            {
                var updated = await service.UpdateAsync(
                    id,
                    request.Name,
                    request.ColorKey,
                    request.ExpectedOriginalName,
                    request.ExpectedOriginalColorKey,
                    ct);
                return Results.Ok(new FamilyMemberSummaryDto
                {
                    Id = updated.Id,
                    Name = updated.Name,
                    ColorKey = updated.ColorKey,
                    IsActive = updated.IsActive,
                    SortOrder = updated.SortOrder
                });
            }
            catch (FamilyMemberConcurrencyException ex)
            {
                return Results.Conflict(new { error = ex.Message });
            }
            catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or KeyNotFoundException)
            {
                return Results.BadRequest(new { error = ex.Message });
            }
        }).RequireSameOrigin();

        family.MapPost("/{id:int}/deactivate", async (int id, FamilyMemberService service, CancellationToken ct) =>
        {
            var m = await service.DeactivateAsync(id, ct);
            return Results.Ok(new { id = m.Id, isActive = m.IsActive });
        }).RequireSameOrigin();

        family.MapPost("/{id:int}/reactivate", async (int id, FamilyMemberService service, CancellationToken ct) =>
        {
            var m = await service.ReactivateAsync(id, ct);
            return Results.Ok(new { id = m.Id, isActive = m.IsActive });
        }).RequireSameOrigin();

        family.MapDelete("/{id:int}", async (int id, FamilyMemberService service, CancellationToken ct) =>
        {
            await service.DeleteAsync(id, ct);
            return Results.Ok(new { deleted = true });
        }).RequireSameOrigin();

        // Web Push Preferences
        var push = app.MapGroup("/api/v1/push");
        push.MapGet("/status", async (string? endpoint, HttpContext httpContext, PushSubscriptionService service, CancellationToken ct) =>
        {
            ApiSecurityHelpers.SetNoStoreHeaders(httpContext.Response);
            var status = await service.GetStatusAsync(endpoint, ct);
            return Results.Ok(new PushStatusResponseDto
            {
                IsSubscribed = status.IsSubscribed,
                ActiveDeviceCount = status.ActiveDeviceCount,
                MaxActiveDevices = status.MaxActiveDevices,
                VapidPublicKey = status.VapidPublicKey
            });
        });

        push.MapPost("/subscribe", async (PushSubscribeRequest request, PushSubscriptionService service, CancellationToken ct) =>
        {
            var res = await service.SubscribeOrUpdateAsync(new PushSubscriptionInput(
                request.Endpoint,
                request.P256dh,
                request.Auth,
                request.DeviceLabel), ct);
            return res.Success ? Results.Ok(res) : Results.BadRequest(new { error = res.ErrorMessage });
        }).RequireSameOrigin();

        push.MapPost("/unsubscribe", async (PushEndpointRequest request, PushSubscriptionService service, CancellationToken ct) =>
        {
            var removed = await service.UnsubscribeAsync(request.Endpoint, ct);
            return Results.Ok(new { removed });
        }).RequireSameOrigin();

        push.MapPost("/test", async (PushEndpointRequest request, PushSubscriptionService service, CancellationToken ct) =>
        {
            var res = await service.SendTestNotificationAsync(request.Endpoint, ct);
            return Results.Ok(res);
        }).RequireSameOrigin();

        // Recipe Save / Edit / Image Upload
        app.MapPost("/api/v1/recipes", async (SaveRecipeRequest request, RecipeService service, CancellationToken ct) =>
        {
            try
            {
                var created = await service.CreateRecipeAsync(MapRecipeEntity(0, request), request.CategoryIds, ct);
                return Results.Ok(new { id = created.Id });
            }
            catch (ArgumentException ex)
            {
                return Results.BadRequest(new { error = ex.Message });
            }
        }).RequireSameOrigin();

        app.MapPut("/api/v1/recipes/{id:int}", async (int id, SaveRecipeRequest request, RecipeService service, CancellationToken ct) =>
        {
            try
            {
                var updated = await service.UpdateRecipeAsync(MapRecipeEntity(id, request), request.CategoryIds, ct);
                return Results.Ok(new { id = updated.Id });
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

        app.MapPost("/api/v1/recipes/image", async (HttpRequest httpRequest, IImageStorageService imageStorage, CancellationToken ct) =>
        {
            if (!httpRequest.HasFormContentType)
            {
                return Results.BadRequest(new { error = "Multipart form data krävs." });
            }
            var form = await httpRequest.ReadFormAsync(ct);
            var file = form.Files["file"];
            if (file == null || file.Length == 0)
            {
                return Results.BadRequest(new { error = "Ingen bildfil skickades." });
            }
            if (file.Length > 10 * 1024 * 1024)
            {
                return Results.StatusCode(StatusCodes.Status413PayloadTooLarge);
            }
            await using var stream = file.OpenReadStream();
            var path = await imageStorage.SaveImageAsync(stream, file.FileName, ct);
            return Results.Ok(new { imagePath = path });
        }).RequireSameOrigin();

        app.MapPost("/api/v1/recipes/image/download", async (DownloadRemoteImageRequest request, IRecipeImporter importer, CancellationToken ct) =>
        {
            if (string.IsNullOrWhiteSpace(request.RemoteImageUrl))
            {
                return Results.BadRequest(new { error = "Bildadress saknas." });
            }
            var baseUri = Uri.TryCreate(request.BaseUrl, UriKind.Absolute, out var parsed) ? parsed : null;
            var path = await importer.DownloadAndSaveImageAsync(request.RemoteImageUrl, baseUri, ct);
            return Results.Ok(new { imagePath = path });
        }).RequireSameOrigin();

        app.MapPost("/api/v1/recipes/image/delete", async (DeleteRecipeImageRequest request, IImageStorageService imageStorage, CancellationToken ct) =>
        {
            if (!string.IsNullOrWhiteSpace(request.ImagePath))
            {
                await imageStorage.DeleteImageAsync(request.ImagePath, ct);
            }
            return Results.Ok(new { deleted = true });
        }).RequireSameOrigin();

        // Recipe Import (URL & Text)
        app.MapPost("/api/v1/import/url", async (ImportUrlRequest request, IRecipeImporter importer, CancellationToken ct) =>
        {
            var result = await importer.ImportFromUrlAsync(request.Url, ct);
            return Results.Ok(MapImportResult(result));
        }).RequireSameOrigin();

        app.MapPost("/api/v1/import/text", (ImportTextRequest request, IRecipeImporter importer) =>
        {
            var trimmed = request.Text?.Trim() ?? string.Empty;
            if (string.IsNullOrWhiteSpace(trimmed))
            {
                return Results.BadRequest(new { error = "Klistra in recepttext eller JSON-LD." });
            }

            var mode = request.Mode?.Trim().ToLowerInvariant();
            RecipeImportResult result;
            if (mode == "jsonld")
            {
                result = importer.ParseFromJsonLd(trimmed, request.FallbackSourceUrl);
            }
            else if (mode == "text")
            {
                result = importer.ParseFromText(trimmed, request.FallbackSourceUrl);
            }
            else
            {
                result = trimmed.StartsWith('{') || trimmed.StartsWith('[')
                    ? importer.ParseFromJsonLd(trimmed, request.FallbackSourceUrl)
                    : importer.ParseFromText(trimmed, request.FallbackSourceUrl);
            }
            return Results.Ok(MapImportResult(result));
        }).RequireSameOrigin();

        // Backup Restore (up to 100 MB)
        app.MapPost("/api/v1/backup/restore", async (
            HttpContext httpContext,
            bool replaceExisting,
            IBackupService backupService,
            CancellationToken ct) =>
        {
            var bodySizeFeature = httpContext.Features.Get<IHttpMaxRequestBodySizeFeature>();
            if (bodySizeFeature is { IsReadOnly: false })
            {
                bodySizeFeature.MaxRequestBodySize = 100L * 1024 * 1024;
            }

            if (!httpContext.Request.HasFormContentType)
            {
                return Results.BadRequest(new { error = "Multipart form data krävs." });
            }

            var form = await httpContext.Request.ReadFormAsync(ct);
            var file = form.Files["file"];
            if (file == null || file.Length == 0)
            {
                return Results.BadRequest(new { error = "Ingen backupfil valdes." });
            }

            await using var stream = file.OpenReadStream();
            var result = await backupService.RestoreFromArchiveAsync(stream, replaceExisting, ct);
            return Results.Ok(result);
        }).RequireSameOrigin();

        // Household Finances OCR POC
        app.MapPost("/api/v1/finances/ocr", async (
            HttpRequest httpRequest,
            int? psm,
            ReceiptPreprocessingMode? preprocessing,
            IReceiptOcrService ocrService,
            CancellationToken ct) =>
        {
            if (!httpRequest.HasFormContentType)
            {
                return Results.BadRequest(new { error = "Multipart form data krävs." });
            }
            var form = await httpRequest.ReadFormAsync(ct);
            var file = form.Files["file"];
            if (file == null || file.Length == 0)
            {
                return Results.BadRequest(new { error = "Ingen kvittobild skickades." });
            }
            await using var stream = file.OpenReadStream();
            var psmMode = Enum.IsDefined(typeof(ReceiptPsmMode), psm ?? 6)
                ? (ReceiptPsmMode)(psm ?? 6)
                : new ReceiptOcrOptions().PsmMode;
            var options = new ReceiptOcrOptions(
                psmMode,
                preprocessing ?? ReceiptPreprocessingMode.Standard);
            var result = await ocrService.RecognizeReceiptAsync(stream, file.FileName, options, ct);
            return Results.Ok(result);
        }).RequireSameOrigin();
    }

    private static Recipe MapRecipeEntity(int id, SaveRecipeRequest req) => new()
    {
        Id = id,
        Title = req.Title.Trim(),
        Description = string.IsNullOrWhiteSpace(req.Description) ? null : req.Description.Trim(),
        ImagePath = string.IsNullOrWhiteSpace(req.ImagePath) ? null : req.ImagePath.Trim(),
        SourceUrl = string.IsNullOrWhiteSpace(req.SourceUrl) ? null : req.SourceUrl.Trim(),
        SourceHost = string.IsNullOrWhiteSpace(req.SourceHost) ? null : req.SourceHost.Trim(),
        Notes = string.IsNullOrWhiteSpace(req.Notes) ? null : req.Notes.Trim(),
        PrepTimeMinutes = req.PrepTimeMinutes,
        CookTimeMinutes = req.CookTimeMinutes,
        Servings = req.Servings > 0 ? req.Servings : 4,
        ServingsUnit = string.IsNullOrWhiteSpace(req.ServingsUnit) ? "port" : req.ServingsUnit.Trim(),
        IsFavorite = req.IsFavorite,
        Ingredients = req.Ingredients.Select((i, idx) => new Ingredient
        {
            OrderIndex = idx,
            Name = i.Name.Trim(),
            Quantity = i.Quantity,
            QuantityMax = i.QuantityMax,
            Unit = string.IsNullOrWhiteSpace(i.Unit) ? null : i.Unit.Trim(),
            Preparation = string.IsNullOrWhiteSpace(i.Preparation) ? null : i.Preparation.Trim(),
            Comment = string.IsNullOrWhiteSpace(i.Comment) ? null : i.Comment.Trim(),
            GroupHeader = string.IsNullOrWhiteSpace(i.GroupHeader) ? null : i.GroupHeader.Trim(),
            RawText = string.IsNullOrWhiteSpace(i.RawText) ? string.Empty : i.RawText.Trim()
        }).ToList(),
        Instructions = req.Instructions.Select((s, idx) => new InstructionStep
        {
            StepNumber = idx + 1,
            InstructionText = s.Text.Trim()
        }).ToList()
    };

    private static ImportedRecipeDraftDto MapImportResult(RecipeImportResult res) => new()
    {
        Success = res.Success,
        ErrorMessage = res.ErrorMessage,
        WarningMessage = res.WarningMessage,
        FailureReason = res.FailureReason,
        RemoteImageUrl = res.RemoteImageUrl,
        HasImageProperty = res.HasImageProperty,
        Title = res.DraftRecipe?.Title ?? string.Empty,
        Description = res.DraftRecipe?.Description,
        SourceUrl = res.DraftRecipe?.SourceUrl,
        SourceHost = res.DraftRecipe?.SourceHost,
        Notes = res.DraftRecipe?.Notes,
        ImagePath = res.DraftRecipe?.ImagePath,
        PrepTimeMinutes = res.DraftRecipe?.PrepTimeMinutes,
        CookTimeMinutes = res.DraftRecipe?.CookTimeMinutes,
        Servings = res.DraftRecipe?.Servings ?? 4,
        ServingsUnit = res.DraftRecipe?.ServingsUnit ?? "port",
        Ingredients = (res.DraftRecipe?.Ingredients ?? []).Select((i, idx) => new IngredientDto
        {
            SortOrder = idx,
            Name = i.Name,
            Quantity = i.Quantity,
            QuantityMax = i.QuantityMax,
            Unit = i.Unit,
            Preparation = i.Preparation,
            Comment = i.Comment,
            GroupHeader = i.GroupHeader,
            RawText = i.RawText
        }).ToList(),
        Instructions = (res.DraftRecipe?.Instructions ?? []).Select((s, idx) => new InstructionStepDto
        {
            StepNumber = idx + 1,
            Text = s.InstructionText
        }).ToList()
    };
}
