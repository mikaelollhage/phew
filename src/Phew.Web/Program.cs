using System.Threading.RateLimiting;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.FileProviders;
using Microsoft.FluentUI.AspNetCore.Components;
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
using Phew.Web.Components;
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
var dbPath = Path.Combine(dataPath, "phew.db");
var imagesPath = Path.Combine(dataPath, "images");
var keysPath = Path.Combine(dataPath, "keys");
Directory.CreateDirectory(imagesPath);
Directory.CreateDirectory(Path.Combine(imagesPath, "recipes"));
Directory.CreateDirectory(keysPath);

// Persist DataProtection keys in the data volume so antiforgery tokens survive container updates
builder.Services.AddDataProtection()
    .SetApplicationName("Phew")
    .PersistKeysToFileSystem(new DirectoryInfo(keysPath));

// Add services to the container.
builder.Services.AddRazorComponents()
    .AddInteractiveServerComponents()
    .AddHubOptions(options =>
    {
        // Default is 32 KB. Pasted JSON-LD (max WebRecipeImporter.MaxJsonLdLength characters) is sent
        // through the circuit on input; a message above the limit would terminate the circuit.
        options.MaximumReceiveMessageSize = 1024 * 1024;
    });

// Microsoft Fluent UI Blazor
builder.Services.AddFluentUIComponents();

// EF Core SQLite via IDbContextFactory for safe Blazor Server concurrency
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
builder.Services.AddSingleton<IRandomProvider, SystemRandomProvider>();
builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddSingleton<PantryIngredientMatcher>();
builder.Services.AddSingleton<WeeklyMenuGenerationWeights>();
builder.Services.AddSingleton<WeeklyMenuGenerator>();
builder.Services.AddScoped<ILocalDateProvider, SwedishLocalDateProvider>();
builder.Services.AddScoped<LocalDateSyncService>();
builder.Services.AddScoped<RecipeService>();
builder.Services.AddScoped<CategoryService>();
builder.Services.AddScoped<ShoppingListService>();
builder.Services.AddScoped<ShoppingListSyncService>();
builder.Services.AddScoped<WeeklyMenuService>();
builder.Services.AddScoped<CalendarService>();
builder.Services.AddScoped<TodoService>();
builder.Services.AddScoped<FamilyMemberService>();
builder.Services.AddScoped<RecipeRatingService>();
builder.Services.AddScoped<IBackupService, ZipBackupService>();
builder.Services.AddScoped<AppNotificationService>();
builder.Services.AddScoped<AppThemeService>();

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

var offlineShellCacheHash = Convert.ToHexString(
    System.Security.Cryptography.SHA256.HashData(
        System.Text.Encoding.UTF8.GetBytes(Phew.Web.OfflineShellBuildInfo.AssetManifest)))[..12].ToLowerInvariant();
var pocShellCacheHash = Convert.ToHexString(
    System.Security.Cryptography.SHA256.HashData(
        System.Text.Encoding.UTF8.GetBytes(Phew.Web.OfflineShellBuildInfo.PocAssetManifest)))[..12].ToLowerInvariant();

app.Use(async (context, next) =>
{
    if (HttpMethods.IsGet(context.Request.Method) || HttpMethods.IsHead(context.Request.Method))
    {
        if (string.Equals(context.Request.Path.Value, "/sw.js", StringComparison.Ordinal))
        {
            var swPath = Path.Combine(app.Environment.WebRootPath, "sw.js");
            if (File.Exists(swPath))
            {
                var swTemplate = await File.ReadAllTextAsync(swPath, context.RequestAborted);
                var swContent = swTemplate.Replace("__OFFLINE_CACHE_HASH__", offlineShellCacheHash, StringComparison.Ordinal);
                context.Response.ContentType = "application/javascript; charset=utf-8";
                context.Response.Headers.CacheControl = "no-cache";
                if (HttpMethods.IsGet(context.Request.Method))
                {
                    await context.Response.WriteAsync(swContent, context.RequestAborted);
                }
                return;
            }
        }
        else if (string.Equals(context.Request.Path.Value, "/poc/sw.js", StringComparison.Ordinal))
        {
            var pocSwPath = Path.Combine(app.Environment.WebRootPath, "poc", "sw.js");
            if (File.Exists(pocSwPath))
            {
                var swTemplate = await File.ReadAllTextAsync(pocSwPath, context.RequestAborted);
                var swContent = swTemplate.Replace("__POC_CACHE_HASH__", pocShellCacheHash, StringComparison.Ordinal);
                context.Response.ContentType = "application/javascript; charset=utf-8";
                context.Response.Headers.CacheControl = "no-cache";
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
    SetNoStoreHeaders(httpContext.Response);
    var snapshot = await syncService.GetSnapshotAsync(ct);
    return Results.Ok(snapshot);
}).RequireRateLimiting("shopping-sync");

app.MapPost("/api/v1/shopping-list/sync/operations", async (
    HttpContext httpContext,
    ShoppingListSyncService syncService,
    CancellationToken ct) =>
{
    SetNoStoreHeaders(httpContext.Response);

    if (!IsSameOriginOrNonBrowserRequest(httpContext.Request))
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

// Isolated ARCH-OFFLINE-1B POC endpoints (does not affect production routes or offline behavior)
app.MapGet("/api/v1/poc/shopping-events", async (
    HttpContext httpContext,
    ShoppingListNotifier notifier,
    CancellationToken ct) =>
{
    SetNoStoreHeaders(httpContext.Response);
    httpContext.Response.ContentType = "text/event-stream; charset=utf-8";
    httpContext.Response.Headers["X-Accel-Buffering"] = "no";

    var channel = System.Threading.Channels.Channel.CreateBounded<long>(
        new System.Threading.Channels.BoundedChannelOptions(1)
        {
            FullMode = System.Threading.Channels.BoundedChannelFullMode.DropOldest,
            SingleReader = true,
            SingleWriter = false
        });

    void OnChanged(long version) => channel.Writer.TryWrite(version);
    notifier.OnChanged += OnChanged;

    try
    {
        await httpContext.Response.WriteAsync($"event: connected\ndata: {{\"version\":{notifier.Version}}}\n\n", ct);
        await httpContext.Response.Body.FlushAsync(ct);

        while (!ct.IsCancellationRequested)
        {
            using var keepAliveCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            keepAliveCts.CancelAfter(TimeSpan.FromSeconds(25));
            try
            {
                if (await channel.Reader.WaitToReadAsync(keepAliveCts.Token))
                {
                    while (channel.Reader.TryRead(out var version))
                    {
                        await httpContext.Response.WriteAsync($"event: shopping-changed\ndata: {{\"version\":{version}}}\n\n", ct);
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
        notifier.OnChanged -= OnChanged;
        channel.Writer.TryComplete();
    }
});

app.MapGet("/poc/shopping", async (HttpContext httpContext) =>
{
    var pocHtmlPath = Path.Combine(app.Environment.WebRootPath, "poc", "index.html");
    if (!File.Exists(pocHtmlPath))
    {
        return Results.NotFound();
    }

    httpContext.Response.Headers.CacheControl = "no-cache";
    return Results.File(pocHtmlPath, "text/html; charset=utf-8");
});

app.MapRazorComponents<App>()
    .AddInteractiveServerRenderMode();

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
    private static void SetNoStoreHeaders(HttpResponse response)
    {
        response.Headers.CacheControl = "no-store, no-cache, must-revalidate";
        response.Headers.Pragma = "no-cache";
        response.Headers.Expires = "0";
    }

    private static bool IsSameOriginOrNonBrowserRequest(HttpRequest request)
    {
        if (request.Headers.TryGetValue("Sec-Fetch-Site", out var secFetchSite))
        {
            var value = secFetchSite.ToString().Trim();
            if (string.Equals(value, "cross-site", StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }
        }

        if (request.Headers.TryGetValue("Origin", out var originValues))
        {
            var origin = originValues.ToString().Trim();
            if (!Uri.TryCreate(origin, UriKind.Absolute, out var originUri) ||
                (!string.Equals(originUri.Scheme, Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase) &&
                 !string.Equals(originUri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase)))
            {
                return false;
            }

            if (!request.Host.HasValue)
            {
                return false;
            }

            if (!string.Equals(originUri.Host, request.Host.Host, StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            if (request.Host.Port.HasValue)
            {
                if (originUri.Port != request.Host.Port.Value)
                {
                    return false;
                }
            }
            else if (!originUri.IsDefaultPort)
            {
                return false;
            }
        }

        return true;
    }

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
