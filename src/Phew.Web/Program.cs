using System.Threading.RateLimiting;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.FileProviders;
using Phew.Core.Interfaces;
using Phew.Core.Models;
using Phew.Core.Services;
using Phew.Infrastructure.Backup;
using Phew.Infrastructure.Data;
using Phew.Infrastructure.Importers;
using Phew.Infrastructure.Ocr;
using Phew.Infrastructure.Push;
using Phew.Infrastructure.Services;
using Phew.Infrastructure.Storage;
using Phew.Web.Api;
using Phew.Web.Services;

if (args.Contains("--healthcheck", StringComparer.OrdinalIgnoreCase))
{
    var exitCode = await RunHealthCheckProbeAsync(Environment.GetEnvironmentVariable("HEALTHCHECK_URL"));
    Environment.Exit(exitCode);
}

var builder = WebApplication.CreateBuilder(args);

// Ensure static web assets (e.g. _framework/blazor.web.js and RCL assets) are mapped
// when running in non-Development environments against build outputs (such as integration tests);
// safely no-ops in published containers where static assets live directly in wwwroot/.
if (!builder.Environment.IsDevelopment())
{
    builder.WebHost.UseStaticWebAssets();
}

// Configure Storage Paths
var dataPath = builder.Configuration["Storage:DataPath"] ?? Path.Combine(AppContext.BaseDirectory, "data");
Directory.CreateDirectory(dataPath);
if (File.Exists(Path.Combine(dataPath, RestoreCoordinator.PendingRestoreFile)))
    throw new InvalidOperationException("Ofullständig återställning. Kontrollera .restore-pending och återställningsunderlaget innan start.");
var dbPath = Path.Combine(dataPath, "phew.db");
var imagesPath = Path.Combine(dataPath, "images");
var keysPath = Path.Combine(dataPath, "keys");
var localBackupsPath = builder.Configuration["Backup:LocalPath"] ?? Path.Combine(dataPath, "local-backups");
Directory.CreateDirectory(imagesPath);
Directory.CreateDirectory(Path.Combine(imagesPath, "recipes"));
Directory.CreateDirectory(keysPath);
Directory.CreateDirectory(localBackupsPath);

// Persist DataProtection keys in the data volume so antiforgery tokens and external calendar token keys survive container updates.
// When a protection certificate is configured (recommended for production Docker deployments), keys are encrypted at rest.
var dpBuilder = builder.Services.AddDataProtection()
    .SetApplicationName("Phew")
    .PersistKeysToFileSystem(new DirectoryInfo(keysPath))
    .SetDefaultKeyLifetime(TimeSpan.FromDays(90));

var dpCertPath = builder.Configuration["DataProtection:CertificatePath"];
var dpCertBase64 = builder.Configuration["DataProtection:CertificateBase64"];
var dpCertPassword = builder.Configuration["DataProtection:CertificatePassword"];
var requireKeyProtectionAtRest = builder.Configuration.GetValue<bool>("DataProtection:RequireKeyProtectionAtRest");

if (!string.IsNullOrWhiteSpace(dpCertPath) && File.Exists(dpCertPath))
{
    var cert = System.Security.Cryptography.X509Certificates.X509CertificateLoader.LoadPkcs12FromFile(dpCertPath, dpCertPassword);
    dpBuilder.ProtectKeysWithCertificate(cert);
}
else if (!string.IsNullOrWhiteSpace(dpCertBase64))
{
    var certBytes = Convert.FromBase64String(dpCertBase64);
    var cert = System.Security.Cryptography.X509Certificates.X509CertificateLoader.LoadPkcs12(certBytes, dpCertPassword);
    dpBuilder.ProtectKeysWithCertificate(cert);
}
else if (requireKeyProtectionAtRest)
{
    throw new InvalidOperationException(
        "DataProtection:RequireKeyProtectionAtRest är aktiverat men inget skyddscertifikat (DataProtection:CertificatePath eller DataProtection:CertificateBase64) har konfigurerats.");
}

// Add antiforgery/services for API + WASM hosting
builder.Services.AddAntiforgery();

// EF Core SQLite via IDbContextFactory for safe concurrent API access
builder.Services.AddDbContextFactory<AppDbContext>(options =>
{
    options.UseSqlite($"Data Source={dbPath}");
});

// Image storage service
builder.Services.Configure<ImageStorageOptions>(options =>
{
    options.BaseDataPath = dataPath;
    options.ImageFolderName = "images/recipes";
});
builder.Services.AddSingleton<IImageStorageService, LocalImageStorageService>();
builder.Services.AddSingleton<RecipeImageLock>();

// Pragmatic Application Services
builder.Services.AddSingleton<ServingCalculator>();
builder.Services.AddSingleton<ShoppingListAggregator>();
builder.Services.AddSingleton<ShoppingListNotifier>();
builder.Services.AddSingleton<CalendarNotifier>();
builder.Services.AddSingleton<TodoNotifier>();
builder.Services.AddSingleton<FamilyMemberNotifier>();
builder.Services.AddSingleton<RecipeRatingNotifier>();
builder.Services.AddSingleton<FinanceNotifier>();
builder.Services.AddSingleton<IRandomProvider, SystemRandomProvider>();
builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddSingleton<PantryIngredientMatcher>();
builder.Services.AddSingleton<WeeklyMenuGenerationWeights>();
builder.Services.AddSingleton<WeeklyMenuGenerator>();
builder.Services.AddScoped<ILocalDateProvider, SwedishLocalDateProvider>();
builder.Services.AddScoped<RecipeService>();
builder.Services.AddScoped<CategoryService>();
builder.Services.AddScoped<ShoppingListService>();
builder.Services.AddScoped<ShoppingListSyncService>();
builder.Services.AddScoped<WeeklyMenuService>();
builder.Services.AddScoped<CalendarService>();
builder.Services.AddScoped<CalendarSourceService>();
builder.Services.AddScoped<ExternalCalendarEventService>();
builder.Services.AddScoped<CalendarQueryService>();
builder.Services.Configure<IcsSyncOptions>(builder.Configuration.GetSection(IcsSyncOptions.SectionName));
builder.Services.AddSingleton<IExternalCalendarTokenProtector, DataProtectionExternalCalendarTokenProtector>();
builder.Services.AddSingleton<IDnsResolver, SystemDnsResolver>();
builder.Services.AddSingleton<ISecureIcsFetcher, SecureIcsFetcher>();
builder.Services.AddSingleton<IExternalCalendarProvider, IcsCalendarProvider>();
builder.Services.AddSingleton<IExternalCalendarProviderRegistry, ExternalCalendarProviderRegistry>();
builder.Services.AddSingleton<ExternalCalendarSyncLock>();
builder.Services.AddScoped<IExternalCalendarAccountService, ExternalCalendarAccountService>();
builder.Services.AddScoped<IExternalCalendarSyncService, ExternalCalendarSyncService>();
builder.Services.AddScoped<IcsSubscriptionService>();
builder.Services.AddScoped<ScheduleReminderService>();
builder.Services.AddScoped<ScheduleQueryService>();
builder.Services.AddHostedService<IcsCalendarSyncBackgroundService>();
builder.Services.AddScoped<TodoService>();
builder.Services.AddScoped<FamilyMemberService>();
builder.Services.AddScoped<RecipeRatingService>();
builder.Services.AddScoped<ExpenseService>();
builder.Services.AddScoped<RecurringExpenseService>();
builder.Services.AddScoped<FinanceAnalyticsService>();
builder.Services.AddScoped<BudgetService>();
builder.Services.AddHostedService<RecurringExpenseBackgroundService>();
builder.Services.AddScoped<IBackupService, ZipBackupService>();

// Automated Disaster Recovery Backups & Staged Restore (BACKUP-1.0)
builder.Services.Configure<DisasterRecoveryBackupOptions>(options =>
{
    builder.Configuration.GetSection(DisasterRecoveryBackupOptions.SectionName).Bind(options);
    options.DataPath = dataPath;
    if (string.IsNullOrWhiteSpace(options.LocalPath) ||
        (options.LocalPath == "/app/data/local-backups" && dataPath != "/app/data"))
    {
        options.LocalPath = Path.Combine(dataPath, "local-backups");
    }
});
builder.Services.AddSingleton<IExternalMountVerifier, ExternalMountVerifier>();
builder.Services.AddSingleton<BackupArchiveBuilder>();
builder.Services.AddSingleton<BackupCoordinator>();
builder.Services.AddSingleton<RestoreCoordinator>();
builder.Services.AddHostedService<BackupSchedulerBackgroundService>();

// Recipe Import Services with Strengthened SSRF Protection
builder.Services.AddSingleton<SwedishIngredientParser>();
builder.Services.AddSingleton<VoiceShoppingListParser>();
builder.Services.AddSingleton<JsonLdRecipeExtractor>();
builder.Services.AddSingleton<HtmlFallbackExtractor>();
builder.Services.AddSingleton<HtmlRecipeTextExtractor>();
builder.Services.AddSingleton<RecipeTextParser>();
builder.Services.AddSingleton<ReceiptTextParser>();
builder.Services.AddSingleton<ReceiptOcrConfiguration>();
builder.Services.AddSingleton<ITesseractProcessRunner, TesseractProcessRunner>();
builder.Services.AddSingleton<IReceiptOcrService, TesseractReceiptOcrService>();
builder.Services.AddHttpClient<IRecipeImporter, WebRecipeImporter>(client =>
{
    client.Timeout = TimeSpan.FromSeconds(10);
})
.ConfigurePrimaryHttpMessageHandler(() => SsrfValidator.CreateSafeSocketsHttpHandler());

// Web Push & Calendar Reminders
builder.Services.Configure<VapidOptions>(options =>
{
    builder.Configuration.GetSection("Push:Vapid").Bind(options);
    if (string.IsNullOrWhiteSpace(options.KeysFilePath))
    {
        options.KeysFilePath = Path.Combine(keysPath, "vapid.json");
    }
    else if (options.KeysFilePath == "/app/data/keys/vapid.json" && dataPath != "/app/data")
    {
        options.KeysFilePath = Path.Combine(keysPath, "vapid.json");
    }
});
builder.Services.AddSingleton<IVapidKeyProvider, VapidKeyProvider>();
builder.Services.AddHttpClient<IWebPushClient, WebPushClient>(client =>
{
    client.Timeout = TimeSpan.FromSeconds(10);
})
.ConfigurePrimaryHttpMessageHandler(() => SsrfValidator.CreateSafeSocketsHttpHandler());
builder.Services.AddSingleton<PushSubscriptionService>();
builder.Services.AddSingleton<CalendarReminderScheduler>();
builder.Services.AddHostedService<CalendarReminderBackgroundService>();

builder.Services.AddRateLimiter(options =>
{
    options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
    options.AddPolicy("shopping-sync", httpContext =>
    {
        var key = httpContext.Connection.RemoteIpAddress?.ToString() ?? "local";
        return RateLimitPartition.GetFixedWindowLimiter(key, _ => new FixedWindowRateLimiterOptions
        {
            PermitLimit = 60,
            Window = TimeSpan.FromSeconds(10),
            QueueLimit = 0,
            AutoReplenishment = true
        });
    });
});

var app = builder.Build();

// Configure the HTTP request pipeline.
var enableHttpsRedirection = builder.Configuration.GetValue<bool>("Security:EnableHttpsRedirection", false);
if (!app.Environment.IsDevelopment())
{
    app.UseExceptionHandler("/Error", createScopeForErrors: true);
    if (enableHttpsRedirection)
    {
        app.UseHsts();
    }
}

if (enableHttpsRedirection)
{
    app.UseHttpsRedirection();
}
app.UseAntiforgery();
app.UseRateLimiter();

// Prevent concurrent mutating API writes while a disaster-recovery restore is swapping live data
app.Use(async (context, next) =>
{
    var restoreCoordinator = context.RequestServices.GetRequiredService<RestoreCoordinator>();
    if (restoreCoordinator.IsWriteBlocked &&
        !HttpMethods.IsGet(context.Request.Method) &&
        !HttpMethods.IsHead(context.Request.Method) &&
        !HttpMethods.IsOptions(context.Request.Method) &&
        context.Request.Path.StartsWithSegments("/api", StringComparison.OrdinalIgnoreCase))
    {
        ApiSecurityHelpers.SetNoStoreHeaders(context.Response);
        context.Response.StatusCode = StatusCodes.Status503ServiceUnavailable;
        await context.Response.WriteAsJsonAsync(new
        {
            error = "Återställning pågår. Vänta tills återställningen är klar innan ändringar sparas."
        }, context.RequestAborted);
        return;
    }

    await next();
});

var endpointsManifestPath = Path.Combine(AppContext.BaseDirectory, "Phew.Web.staticwebassets.endpoints.json");
var offlineAssetManifest = OfflineAssetManifestBuilder.Build(endpointsManifestPath, app.Environment.WebRootPath);

var swVersionSeed = new System.Text.StringBuilder();
swVersionSeed.Append(Phew.Web.OfflineShellBuildInfo.AssetManifest);
swVersionSeed.Append('|').Append(typeof(Phew.Client.Pages.ShoppingListPage).Assembly.ManifestModule.ModuleVersionId);
swVersionSeed.Append('|').Append(offlineAssetManifest.Version);
if (File.Exists(endpointsManifestPath))
{
    var endpointsHash = Convert.ToHexString(
        System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(endpointsManifestPath)));
    swVersionSeed.Append('|').Append(endpointsHash);
}
var blazorWasmJsPath = Path.Combine(app.Environment.WebRootPath, "_framework", "blazor.webassembly.js");
if (File.Exists(blazorWasmJsPath))
{
    var wasmJsHash = Convert.ToHexString(
        System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(blazorWasmJsPath)));
    swVersionSeed.Append('|').Append(wasmJsHash);
}
var offlineShellCacheHash = Convert.ToHexString(
    System.Security.Cryptography.SHA256.HashData(
        System.Text.Encoding.UTF8.GetBytes(swVersionSeed.ToString())))[..16].ToLowerInvariant();

app.Use(async (context, next) =>
{
    if (HttpMethods.IsGet(context.Request.Method) || HttpMethods.IsHead(context.Request.Method))
    {
        if (string.Equals(context.Request.Path.Value, "/service-worker-assets.js", StringComparison.Ordinal))
        {
            context.Response.ContentType = "application/javascript; charset=utf-8";
            context.Response.Headers.CacheControl = "no-cache, no-store, must-revalidate";
            context.Response.Headers.Pragma = "no-cache";
            if (HttpMethods.IsGet(context.Request.Method))
            {
                await context.Response.WriteAsync(offlineAssetManifest.JavaScriptContent, context.RequestAborted);
            }
            return;
        }

        if (string.Equals(context.Request.Path.Value, "/sw.js", StringComparison.Ordinal))
        {
            var swPath = Path.Combine(app.Environment.WebRootPath, "sw.js");
            if (File.Exists(swPath))
            {
                var swTemplate = await File.ReadAllTextAsync(swPath, context.RequestAborted);
                var swContent = swTemplate.Replace("__OFFLINE_CACHE_HASH__", offlineShellCacheHash, StringComparison.Ordinal);
                context.Response.ContentType = "application/javascript; charset=utf-8";
                context.Response.Headers.CacheControl = "no-cache, no-store, must-revalidate";
                context.Response.Headers.Pragma = "no-cache";
                if (HttpMethods.IsGet(context.Request.Method))
                {
                    await context.Response.WriteAsync(swContent, context.RequestAborted);
                }
                return;
            }
        }
    }

    await next();
});

// Serve optimized static web assets (.NET 10 MapStaticAssets) and standard static files
app.MapStaticAssets();
app.UseStaticFiles();

// Serve user uploaded & imported recipe images from persistent data directory
app.UseStaticFiles(new StaticFileOptions
{
    FileProvider = new PhysicalFileProvider(imagesPath),
    RequestPath = "/images"
});

app.MapGet("/health", async (IDbContextFactory<AppDbContext> dbFactory, CancellationToken ct) =>
{
    try
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var canConnect = await db.Database.CanConnectAsync(ct);
        if (!canConnect)
        {
            return Results.Json(
                new { status = "Unhealthy", database = "Disconnected" },
                statusCode: StatusCodes.Status503ServiceUnavailable);
        }

        await db.Database.ExecuteSqlRawAsync("SELECT 1;", ct);
        return Results.Ok(new { status = "Healthy", database = "Connected" });
    }
    catch (Exception)
    {
        return Results.Json(
            new { status = "Unhealthy", database = "Error" },
            statusCode: StatusCodes.Status503ServiceUnavailable);
    }
});

app.MapGet("/api/backup/export", async (IBackupService backupService, CancellationToken ct) =>
{
    var bytes = await backupService.CreateBackupArchiveAsync(ct);
    var fileName = $"phew-backup-{DateTime.Now:yyyyMMdd-HHmm}.zip";
    return Results.File(bytes, "application/zip", fileName);
});

app.MapPost("/api/voice/shopping-list/add", async (
    [Microsoft.AspNetCore.Mvc.FromBody] VoiceShoppingListRequest? request,
    ShoppingListService shoppingListService,
    VoiceShoppingListParser parser,
    CancellationToken ct) =>
{
    if (request == null || request.Items == null || request.Items.Count == 0)
    {
        return Results.BadRequest(new
        {
            error = "Inga varor angavs. Fältet 'items' måste innehålla minst en varufras."
        });
    }

    if (request.Items.Count > VoiceShoppingListParser.MaxItemsPerRequest)
    {
        return Results.BadRequest(new
        {
            error = $"Maximalt {VoiceShoppingListParser.MaxItemsPerRequest} varufraser kan tolkas per anrop."
        });
    }

    var result = await shoppingListService.AddVoiceItemsAsync(request, parser, ct);
    return Results.Ok(result);
});

app.MapGet("/api/v1/shopping-list/sync/snapshot", async (
    HttpContext httpContext,
    ShoppingListSyncService syncService,
    CancellationToken ct) =>
{
    ApiSecurityHelpers.SetNoStoreHeaders(httpContext.Response);
    var snapshot = await syncService.GetSnapshotAsync(ct);
    return Results.Ok(snapshot);
}).RequireRateLimiting("shopping-sync");

app.MapPost("/api/v1/shopping-list/sync/operations", async (
    HttpContext httpContext,
    ShoppingListSyncService syncService,
    CancellationToken ct) =>
{
    ApiSecurityHelpers.SetNoStoreHeaders(httpContext.Response);

    if (!ApiSecurityHelpers.IsSameOriginOrNonBrowserRequest(httpContext.Request))
    {
        return Results.StatusCode(StatusCodes.Status403Forbidden);
    }

    var bodySizeFeature = httpContext.Features.Get<IHttpMaxRequestBodySizeFeature>();
    if (bodySizeFeature is { IsReadOnly: false })
    {
        bodySizeFeature.MaxRequestBodySize = ShoppingListSyncProtocol.MaxRequestBodyBytes;
    }

    if (httpContext.Request.ContentLength > ShoppingListSyncProtocol.MaxRequestBodyBytes)
    {
        return Results.StatusCode(StatusCodes.Status413PayloadTooLarge);
    }

    ShoppingListSyncBatchRequest? request;
    try
    {
        request = await httpContext.Request.ReadFromJsonAsync<ShoppingListSyncBatchRequest>(ct);
    }
    catch (BadHttpRequestException ex) when (ex.StatusCode == StatusCodes.Status413PayloadTooLarge)
    {
        return Results.StatusCode(StatusCodes.Status413PayloadTooLarge);
    }
    catch (Exception)
    {
        return Results.BadRequest(new { error = "Invalid JSON synchronization payload." });
    }

    if (request == null)
    {
        return Results.BadRequest(new { error = "Synchronization request body is required." });
    }

    try
    {
        var result = await syncService.ApplyBatchAsync(request, ct);
        if (string.Equals(result.Status, ShoppingListSyncBatchStatuses.IdentityMismatch, StringComparison.Ordinal))
        {
            return Results.Conflict(result);
        }

        return Results.Ok(result);
    }
    catch (ArgumentException ex)
    {
        return Results.BadRequest(new { error = ex.Message });
    }
}).RequireRateLimiting("shopping-sync");

// Unified stateless SSE stream for WASM client real-time invalidation across all modules
app.MapGet("/api/v1/events/stream", async (
    HttpContext httpContext,
    ShoppingListNotifier shoppingNotifier,
    TodoNotifier todoNotifier,
    CalendarNotifier calendarNotifier,
    FamilyMemberNotifier familyNotifier,
    RecipeRatingNotifier ratingNotifier,
    FinanceNotifier financeNotifier,
    CancellationToken ct) =>
{
    ApiSecurityHelpers.SetNoStoreHeaders(httpContext.Response);
    httpContext.Response.ContentType = "text/event-stream; charset=utf-8";
    httpContext.Response.Headers["X-Accel-Buffering"] = "no";

    var channel = System.Threading.Channels.Channel.CreateBounded<(string Module, long Version)>(
        new System.Threading.Channels.BoundedChannelOptions(16)
        {
            FullMode = System.Threading.Channels.BoundedChannelFullMode.DropOldest,
            SingleReader = true,
            SingleWriter = false
        });

    void OnShopping(long v) => channel.Writer.TryWrite(("shopping", v));
    void OnTodo(long v) => channel.Writer.TryWrite(("todo", v));
    void OnCalendar(long v) => channel.Writer.TryWrite(("calendar", v));
    void OnFamily(long v) => channel.Writer.TryWrite(("family", v));
    void OnRatings(long v) => channel.Writer.TryWrite(("ratings", v));
    void OnFinance(long v) => channel.Writer.TryWrite(("finance", v));

    shoppingNotifier.OnChanged += OnShopping;
    todoNotifier.OnChanged += OnTodo;
    calendarNotifier.OnChanged += OnCalendar;
    familyNotifier.OnChanged += OnFamily;
    ratingNotifier.OnChanged += OnRatings;
    financeNotifier.OnChanged += OnFinance;

    try
    {
        var initial = $"{{\"shopping\":{shoppingNotifier.Version},\"todo\":{todoNotifier.Version},\"calendar\":{calendarNotifier.Version},\"family\":{familyNotifier.Version},\"ratings\":{ratingNotifier.Version},\"finance\":{financeNotifier.Version}}}";
        await httpContext.Response.WriteAsync($"event: connected\ndata: {initial}\n\n", ct);
        await httpContext.Response.Body.FlushAsync(ct);

        while (!ct.IsCancellationRequested)
        {
            using var keepAliveCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            keepAliveCts.CancelAfter(TimeSpan.FromSeconds(25));
            try
            {
                if (await channel.Reader.WaitToReadAsync(keepAliveCts.Token))
                {
                    while (channel.Reader.TryRead(out var item))
                    {
                        await httpContext.Response.WriteAsync($"event: changed\ndata: {{\"module\":\"{item.Module}\",\"version\":{item.Version}}}\n\n", ct);
                    }
                    await httpContext.Response.Body.FlushAsync(ct);
                }
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                await httpContext.Response.WriteAsync(": keepalive\n\n", ct);
                await httpContext.Response.Body.FlushAsync(ct);
            }
        }
    }
    catch (OperationCanceledException)
    {
        // Normal client disconnect
    }
    finally
    {
        shoppingNotifier.OnChanged -= OnShopping;
        todoNotifier.OnChanged -= OnTodo;
        calendarNotifier.OnChanged -= OnCalendar;
        familyNotifier.OnChanged -= OnFamily;
        ratingNotifier.OnChanged -= OnRatings;
        financeNotifier.OnChanged -= OnFinance;
        channel.Writer.TryComplete();
    }
});

app.MapShoppingListApiEndpoints();
app.MapTodoApiEndpoints();
app.MapRecipeAndHomeApiEndpoints();
app.MapCalendarAndMenuApiEndpoints();
app.MapAdminApiEndpoints();
app.MapBackupApiEndpoints();
app.MapFinanceApiEndpoints();

// Unified Blazor WebAssembly SPA fallback (all client routes served by wwwroot/app.html)
app.MapFallbackToFile("/app.html");

// Initialize database schema and default seed data (fail-fast if migration or initialization fails)
using (var scope = app.Services.CreateScope())
{
    try
    {
        var factory = scope.ServiceProvider.GetRequiredService<IDbContextFactory<AppDbContext>>();
        await using var context = await factory.CreateDbContextAsync();
        var logger = scope.ServiceProvider.GetRequiredService<ILogger<Program>>();
        await DbInitializer.InitializeAsync(context, logger, dataPath);
    }
    catch (Exception ex)
    {
        var logger = scope.ServiceProvider.GetRequiredService<ILogger<Program>>();
        logger.LogCritical(ex, "Kritiskt fel vid databasinitiering. Applikationen avbryter uppstart.");
        throw;
    }
}

app.Run();

public partial class Program
{
    public static async Task<int> RunHealthCheckProbeAsync(string? url = null, HttpMessageHandler? handler = null)
    {
        var targetUrl = string.IsNullOrWhiteSpace(url) ? "http://127.0.0.1:8080/health" : url;
        try
        {
            using var client = handler != null
                ? new HttpClient(handler, disposeHandler: false)
                : new HttpClient();
            client.Timeout = TimeSpan.FromSeconds(4);

            using var response = await client.GetAsync(targetUrl);
            return response.IsSuccessStatusCode ? 0 : 1;
        }
        catch
        {
            return 1;
        }
    }
}
