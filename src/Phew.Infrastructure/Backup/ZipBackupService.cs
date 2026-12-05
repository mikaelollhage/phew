using System.IO.Compression;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Phew.Core.Interfaces;
using Phew.Core.Models;
using Phew.Core.Services;
using Phew.Infrastructure.Data;
using Phew.Infrastructure.Services;
using Phew.Infrastructure.Storage;

namespace Phew.Infrastructure.Backup;

public class BackupLimitsOptions
{
    public long MaxCompressedBytes { get; set; } = 100L * 1024 * 1024; // 100 MB
    public long MaxUncompressedTotalBytes { get; set; } = 500L * 1024 * 1024; // 500 MB
    public long MaxSingleEntryBytes { get; set; } = 50L * 1024 * 1024; // 50 MB
    public int MaxEntryCount { get; set; } = 5_000;
}

public class ZipBackupService : IBackupService
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase
    };

    private readonly IDbContextFactory<AppDbContext> _dbFactory;
    private readonly ImageStorageOptions _storageOptions;
    private readonly BackupLimitsOptions _limits;
    private readonly ILogger<ZipBackupService> _logger;
    private readonly ShoppingListNotifier? _shoppingListNotifier;
    private readonly CalendarNotifier? _calendarNotifier;
    private readonly TodoNotifier? _todoNotifier;
    private readonly FamilyMemberNotifier? _familyMemberNotifier;
    private readonly RecipeRatingNotifier? _recipeRatingNotifier;
    private readonly TimeProvider _timeProvider;

    /// <summary>
    /// Optional hook for testing transactional + filesystem rollback when an error occurs right before commit.
    /// </summary>
    public Action? BeforeCommitTestHook { get; set; }

    public ZipBackupService(
        IDbContextFactory<AppDbContext> dbFactory,
        IOptions<ImageStorageOptions> storageOptions,
        ILogger<ZipBackupService> logger,
        BackupLimitsOptions? limits = null,
        ShoppingListNotifier? shoppingListNotifier = null,
        CalendarNotifier? calendarNotifier = null,
        TimeProvider? timeProvider = null,
        TodoNotifier? todoNotifier = null,
        FamilyMemberNotifier? familyMemberNotifier = null,
        RecipeRatingNotifier? recipeRatingNotifier = null)
    {
        _dbFactory = dbFactory;
        _storageOptions = storageOptions.Value;
        _logger = logger;
        _limits = limits ?? new BackupLimitsOptions();
        _shoppingListNotifier = shoppingListNotifier;
        _calendarNotifier = calendarNotifier;
        _todoNotifier = todoNotifier;
        _familyMemberNotifier = familyMemberNotifier;
        _recipeRatingNotifier = recipeRatingNotifier;
        _timeProvider = timeProvider ?? TimeProvider.System;
    }

    public async Task<byte[]> CreateBackupArchiveAsync(CancellationToken cancellationToken = default)
    {
        await using var db = await _dbFactory.CreateDbContextAsync(cancellationToken);

        var categories = await db.Categories
            .AsNoTracking()
            .OrderBy(c => c.Name)
            .ToListAsync(cancellationToken);

        var recipes = await db.Recipes
            .AsNoTracking()
            .Include(r => r.Ingredients.OrderBy(i => i.OrderIndex))
            .Include(r => r.Instructions.OrderBy(s => s.StepNumber))
            .Include(r => r.RecipeCategories)
                .ThenInclude(rc => rc.Category)
            .OrderBy(r => r.Id)
            .ToListAsync(cancellationToken);

        var shoppingItems = await db.ShoppingListItems
            .AsNoTracking()
            .OrderBy(x => x.Id)
            .ToListAsync(cancellationToken);

        var weeklyMenus = await db.WeeklyMenus
            .AsNoTracking()
            .Include(m => m.PantryItems.OrderBy(p => p.OrderIndex))
            .Include(m => m.Days.OrderBy(d => d.DayIndex))
                .ThenInclude(d => d.Recipe)
            .Include(m => m.Days)
                .ThenInclude(d => d.SelectedCategories)
                    .ThenInclude(sc => sc.Category)
            .Include(m => m.ShoppingContributions)
            .OrderBy(m => m.WeekStartDate)
            .ToListAsync(cancellationToken);

        var calendarEvents = await db.CalendarEvents
            .AsNoTracking()
            .AsSplitQuery()
            .Include(e => e.Participants)
                .ThenInclude(p => p.FamilyMember)
            .Include(e => e.Exceptions.OrderBy(ex => ex.OriginalDate))
                .ThenInclude(ex => ex.Participants)
                    .ThenInclude(p => p.FamilyMember)
            .OrderBy(e => e.Id)
            .ToListAsync(cancellationToken);

        var todoLists = await db.TodoLists
            .AsNoTracking()
            .Include(l => l.Items.OrderBy(i => i.SortOrder).ThenBy(i => i.Id))
            .OrderBy(l => l.IsArchived)
            .ThenBy(l => l.SortOrder)
            .ThenBy(l => l.Id)
            .ToListAsync(cancellationToken);

        var familyMembers = await db.FamilyMembers
            .AsNoTracking()
            .OrderBy(m => m.IsActive ? 0 : 1)
            .ThenBy(m => m.SortOrder)
            .ThenBy(m => m.Id)
            .ToListAsync(cancellationToken);

        var recipeRatings = await db.RecipeRatings
            .AsNoTracking()
            .OrderBy(r => r.RecipeId)
            .ThenBy(r => r.FamilyMemberId)
            .ToListAsync(cancellationToken);

        var recipeTitleById = recipes.ToDictionary(r => r.Id, r => r.Title);
        var familyMemberNameById = familyMembers.ToDictionary(m => m.Id, m => m.Name);

        var payload = new BackupDataPayload
        {
            Categories = categories.Select(c => new BackupCategoryDto
            {
                Name = c.Name,
                ColorHex = c.ColorHex ?? "#e07a5f"
            }).ToList(),
            Recipes = recipes.Select(r => new BackupRecipeDto
            {
                Id = r.Id,
                Title = r.Title,
                Description = r.Description,
                Notes = r.Notes,
                PrepTimeMinutes = r.PrepTimeMinutes,
                CookTimeMinutes = r.CookTimeMinutes,
                Servings = r.Servings,
                ServingsUnit = r.ServingsUnit,
                ImagePath = r.ImagePath,
                SourceUrl = r.SourceUrl,
                SourceHost = r.SourceHost,
                IsFavorite = r.IsFavorite,
                CreatedAt = r.CreatedAt,
                UpdatedAt = r.UpdatedAt,
                CategoryNames = r.RecipeCategories
                    .Where(rc => rc.Category != null)
                    .Select(rc => rc.Category.Name)
                    .ToList(),
                Ingredients = r.Ingredients.Select(i => new BackupIngredientDto
                {
                    OrderIndex = i.OrderIndex,
                    RawText = i.RawText,
                    Quantity = i.Quantity,
                    QuantityMax = i.QuantityMax,
                    Unit = i.Unit,
                    Name = i.Name,
                    Comment = i.Comment,
                    Preparation = i.Preparation,
                    GroupHeader = i.GroupHeader
                }).ToList(),
                Instructions = r.Instructions.Select(s => new BackupInstructionDto
                {
                    StepNumber = s.StepNumber,
                    InstructionText = s.InstructionText,
                    GroupHeader = s.GroupHeader
                }).ToList()
            }).ToList(),
            ShoppingListItems = shoppingItems.Select(s => new BackupShoppingItemDto
            {
                RawText = s.RawText,
                Quantity = s.Quantity,
                QuantityMax = s.QuantityMax,
                Unit = s.Unit,
                Name = s.Name,
                Comment = s.Comment,
                IsChecked = s.IsChecked,
                SortOrder = s.SortOrder,
                Department = s.Department,
                CreatedAt = s.CreatedAt
            }).ToList(),
            WeeklyMenus = weeklyMenus.Select(m => new BackupWeeklyMenuDto
            {
                WeekStartDate = m.WeekStartDate,
                IsoYear = m.IsoYear,
                IsoWeek = m.IsoWeek,
                Status = m.Status,
                ConfirmedAt = m.ConfirmedAt,
                CreatedAt = m.CreatedAt,
                UpdatedAt = m.UpdatedAt,
                PantryIngredients = m.PantryItems
                    .OrderBy(p => p.OrderIndex)
                    .Select(p => p.IngredientName)
                    .ToList(),
                Days = m.Days.OrderBy(d => d.DayIndex).Select(d => new BackupWeeklyMenuDayDto
                {
                    DayIndex = d.DayIndex,
                    Date = d.Date,
                    RecipeTitle = d.Recipe?.Title ?? (d.RecipeId.HasValue && recipeTitleById.TryGetValue(d.RecipeId.Value, out var t) ? t : null),
                    Servings = d.Servings,
                    CategoryNames = d.SelectedCategories
                        .Where(sc => sc.Category != null)
                        .Select(sc => sc.Category!.Name)
                        .ToList()
                }).ToList(),
                ShoppingContributions = m.ShoppingContributions
                    .OrderBy(c => c.DayIndex)
                    .ThenBy(c => c.ContributionKey)
                    .Select(c => new BackupWeeklyMenuContributionDto
                    {
                        DayIndex = c.DayIndex,
                        RecipeTitle = recipeTitleById.TryGetValue(c.RecipeId, out var rt) ? rt : string.Empty,
                        ContributionKey = c.ContributionKey,
                        TargetServings = c.TargetServings,
                        AddedQuantity = c.AddedQuantity,
                        AddedQuantityMax = c.AddedQuantityMax,
                        Unit = c.Unit,
                        UpdatedAt = c.UpdatedAt
                    }).ToList()
            }).ToList(),
            CalendarEvents = calendarEvents.Select(e => new BackupCalendarEventDto
            {
                Title = e.Title,
                StartDate = e.StartDate,
                IsAllDay = e.IsAllDay,
                StartTime = e.StartTime,
                EndTime = e.EndTime,
                Location = e.Location,
                Notes = e.Notes,
                FamilyMembersCsv = e.FamilyMembersCsv,
                ParticipantNames = e.Participants
                    .Where(p => p.FamilyMember != null)
                    .OrderBy(p => p.FamilyMember!.SortOrder)
                    .ThenBy(p => p.FamilyMember!.Name, StringComparer.OrdinalIgnoreCase)
                    .ThenBy(p => p.FamilyMemberId)
                    .Select(p => p.FamilyMember!.Name)
                    .ToList(),
                ReminderMinutesBefore = e.ReminderMinutesBefore,
                RecurrenceIntervalWeeks = e.RecurrenceIntervalWeeks,
                RecurrenceDaysOfWeekMask = e.RecurrenceDaysOfWeekMask,
                RecurrenceEndDate = e.RecurrenceEndDate,
                CreatedAt = e.CreatedAt,
                UpdatedAt = e.UpdatedAt,
                Exceptions = e.Exceptions
                    .OrderBy(ex => ex.OriginalDate)
                    .Select(ex => new BackupCalendarEventExceptionDto
                    {
                        OriginalDate = ex.OriginalDate,
                        IsCancelled = ex.IsCancelled,
                        OverrideDate = ex.OverrideDate,
                        OverrideTitle = ex.OverrideTitle,
                        OverrideIsAllDay = ex.OverrideIsAllDay,
                        OverrideStartTime = ex.OverrideStartTime,
                        OverrideEndTime = ex.OverrideEndTime,
                        OverrideLocation = ex.OverrideLocation,
                        OverrideNotes = ex.OverrideNotes,
                        OverrideFamilyMembersCsv = ex.OverrideFamilyMembersCsv,
                        OverrideParticipants = ex.OverrideParticipants,
                        ParticipantNames = ex.OverrideParticipants
                            ? ex.Participants
                                .Where(p => p.FamilyMember != null)
                                .OrderBy(p => p.FamilyMember!.SortOrder)
                                .ThenBy(p => p.FamilyMember!.Name, StringComparer.OrdinalIgnoreCase)
                                .ThenBy(p => p.FamilyMemberId)
                                .Select(p => p.FamilyMember!.Name)
                                .ToList()
                            : new List<string>(),
                        OverrideReminderMinutesBefore = ex.OverrideReminderMinutesBefore,
                        OverrideReminderCleared = ex.OverrideReminderCleared,
                        CreatedAt = ex.CreatedAt,
                        UpdatedAt = ex.UpdatedAt
                    }).ToList()
            }).ToList(),
            TodoLists = todoLists.Select(l => new BackupTodoListDto
            {
                Name = l.Name,
                SortOrder = l.SortOrder,
                IsArchived = l.IsArchived,
                ArchivedAt = l.ArchivedAt,
                CreatedAt = l.CreatedAt,
                UpdatedAt = l.UpdatedAt,
                Items = l.Items
                    .OrderBy(i => i.SortOrder)
                    .ThenBy(i => i.Id)
                    .Select(i => new BackupTodoItemDto
                    {
                        Title = i.Title,
                        Notes = i.Notes,
                        IsCompleted = i.IsCompleted,
                        CompletedAt = i.CompletedAt,
                        SortOrder = i.SortOrder,
                        CreatedAt = i.CreatedAt,
                        UpdatedAt = i.UpdatedAt
                    }).ToList()
            }).ToList(),
            FamilyMembers = familyMembers.Select(m => new BackupFamilyMemberDto
            {
                Id = m.Id,
                Name = m.Name,
                ColorKey = FamilyMemberColorPalette.ResolveOrDefault(m.ColorKey).Key,
                IsActive = m.IsActive,
                SortOrder = m.SortOrder,
                CreatedAt = m.CreatedAt,
                UpdatedAt = m.UpdatedAt
            }).ToList(),
            RecipeRatings = recipeRatings.Select(rr => new BackupRecipeRatingDto
            {
                RecipeId = rr.RecipeId,
                RecipeTitle = recipeTitleById.GetValueOrDefault(rr.RecipeId),
                FamilyMemberId = rr.FamilyMemberId,
                FamilyMemberName = familyMemberNameById.GetValueOrDefault(rr.FamilyMemberId),
                Stars = rr.Stars,
                CreatedAt = rr.CreatedAt,
                UpdatedAt = rr.UpdatedAt
            }).ToList()
        };

        var recipesImageFolder = Path.Combine(
            _storageOptions.BaseDataPath,
            _storageOptions.ImageFolderName.Replace('/', Path.DirectorySeparatorChar));

        var imageFiles = Directory.Exists(recipesImageFolder)
            ? Directory.GetFiles(recipesImageFolder)
            : [];

        var manifest = new BackupManifest
        {
            FormatVersion = 1,
            Application = BackupManifest.CanonicalApplicationName,
            ExportedAtUtc = DateTimeOffset.UtcNow,
            CategoryCount = payload.Categories.Count,
            RecipeCount = payload.Recipes.Count,
            ShoppingListItemCount = payload.ShoppingListItems.Count,
            ImageCount = imageFiles.Length,
            WeeklyMenuCount = payload.WeeklyMenus.Count,
            CalendarEventCount = payload.CalendarEvents.Count,
            TodoListCount = payload.TodoLists.Count,
            TodoItemCount = payload.TodoLists.Sum(l => l.Items.Count),
            FamilyMemberCount = payload.FamilyMembers.Count
        };

        using var memoryStream = new MemoryStream();
        using (var archive = new ZipArchive(memoryStream, ZipArchiveMode.Create, leaveOpen: true))
        {
            var manifestEntry = archive.CreateEntry("manifest.json", CompressionLevel.Optimal);
            await using (var entryStream = manifestEntry.Open())
            {
                await JsonSerializer.SerializeAsync(entryStream, manifest, JsonOptions, cancellationToken);
            }

            var dataEntry = archive.CreateEntry("data.json", CompressionLevel.Optimal);
            await using (var entryStream = dataEntry.Open())
            {
                await JsonSerializer.SerializeAsync(entryStream, payload, JsonOptions, cancellationToken);
            }

            foreach (var filePath in imageFiles)
            {
                var fileName = Path.GetFileName(filePath);
                var zipEntryPath = $"images/recipes/{fileName}";
                var imgEntry = archive.CreateEntry(zipEntryPath, CompressionLevel.Optimal);
                await using var entryStream = imgEntry.Open();
                await using var fileStream = File.OpenRead(filePath);
                await fileStream.CopyToAsync(entryStream, cancellationToken);
            }
        }

        return memoryStream.ToArray();
    }

    public async Task<BackupRestoreResult> RestoreFromArchiveAsync(
        Stream archiveStream,
        bool replaceExisting = true,
        CancellationToken cancellationToken = default)
    {
        if (archiveStream == null)
        {
            return Fail("Ingen säkerhetskopia angavs.");
        }

        // 1. Buffer and enforce compressed size limit
        using var compressedBuffer = new MemoryStream();
        var copyBuf = new byte[81920];
        long compressedRead = 0;
        int read;
        while ((read = await archiveStream.ReadAsync(copyBuf, cancellationToken)) > 0)
        {
            compressedRead += read;
            if (compressedRead > _limits.MaxCompressedBytes)
            {
                return Fail($"ZIP-filen överskrider maxgränsen ({_limits.MaxCompressedBytes / (1024 * 1024)} MB).");
            }
            compressedBuffer.Write(copyBuf, 0, read);
        }

        if (compressedRead == 0)
        {
            return Fail("ZIP-filen är tom.");
        }

        compressedBuffer.Position = 0;

        string stagingRoot = Path.Combine(Path.GetTempPath(), $"phew_stage_{Guid.NewGuid():N}");
        string shadowImagesDir = Path.Combine(Path.GetTempPath(), $"phew_shadow_{Guid.NewGuid():N}");
        Directory.CreateDirectory(stagingRoot);
        string canonicalStagingRoot = Path.GetFullPath(stagingRoot) + Path.DirectorySeparatorChar;

        try
        {
            // 2. Inspect & extract archive safely with Zip-Slip and Zip-Bomb guards
            using var archive = new ZipArchive(compressedBuffer, ZipArchiveMode.Read, leaveOpen: true);

            if (archive.Entries.Count > _limits.MaxEntryCount)
            {
                return Fail($"ZIP-arkivet innehåller för många filer ({archive.Entries.Count}). Max {_limits.MaxEntryCount} tillåts.");
            }

            long totalUncompressed = 0;
            int extractedImageCount = 0;

            foreach (var entry in archive.Entries)
            {
                var normalizedEntryName = entry.FullName.Replace('\\', '/');

                // Reject Zip-Slip traversal attempts
                if (normalizedEntryName.Contains("..") ||
                    Path.IsPathRooted(normalizedEntryName) ||
                    normalizedEntryName.StartsWith('/'))
                {
                    return Fail($"Säkerhetsavvisning (Zip-Slip): Otillåten filsökväg i arkivet ('{entry.FullName}').");
                }

                // Skip directory entries
                if (string.IsNullOrEmpty(entry.Name))
                    continue;

                var destinationPath = Path.GetFullPath(Path.Combine(stagingRoot, normalizedEntryName));
                if (!destinationPath.StartsWith(canonicalStagingRoot, StringComparison.Ordinal))
                {
                    return Fail($"Säkerhetsavvisning (Zip-Slip): Filsökvägen pekar utanför målmappen ('{entry.FullName}').");
                }

                // Whitelist allowed entries inside archive
                bool isAllowedMetadata = normalizedEntryName is "manifest.json" or "data.json";
                bool isAllowedImage = normalizedEntryName.StartsWith("images/recipes/", StringComparison.Ordinal) &&
                                      normalizedEntryName.Count(c => c == '/') == 2 &&
                                      IsAllowedImageExtension(Path.GetExtension(normalizedEntryName));

                if (!isAllowedMetadata && !isAllowedImage)
                {
                    return Fail($"Otillåten fil i säkerhetskopian: '{normalizedEntryName}'.");
                }

                Directory.CreateDirectory(Path.GetDirectoryName(destinationPath)!);

                await using var entryStream = entry.Open();
                await using var outputFile = File.Create(destinationPath);

                long entryBytes = 0;
                int bytesRead;
                while ((bytesRead = await entryStream.ReadAsync(copyBuf, cancellationToken)) > 0)
                {
                    entryBytes += bytesRead;
                    totalUncompressed += bytesRead;

                    if (entryBytes > _limits.MaxSingleEntryBytes)
                    {
                        return Fail($"Filen '{entry.FullName}' överskrider maxstorleken per fil i säkerhetskopian.");
                    }

                    if (totalUncompressed > _limits.MaxUncompressedTotalBytes)
                    {
                        return Fail("Den uppackade datamängden överskrider säkerhetsgränsen (Zip-Bomb-skydd).");
                    }

                    await outputFile.WriteAsync(copyBuf.AsMemory(0, bytesRead), cancellationToken);
                }

                if (isAllowedImage)
                {
                    extractedImageCount++;
                }
            }

            // 3. Validate manifest.json and data.json
            var manifestPath = Path.Combine(stagingRoot, "manifest.json");
            var dataPath = Path.Combine(stagingRoot, "data.json");

            if (!File.Exists(manifestPath) || !File.Exists(dataPath))
            {
                return Fail("Säkerhetskopian saknar manifest.json eller data.json.");
            }

            BackupManifest? manifest;
            BackupDataPayload? payload;

            await using (var ms = File.OpenRead(manifestPath))
            {
                manifest = await JsonSerializer.DeserializeAsync<BackupManifest>(ms, JsonOptions, cancellationToken);
            }
            await using (var ds = File.OpenRead(dataPath))
            {
                payload = await JsonSerializer.DeserializeAsync<BackupDataPayload>(ds, JsonOptions, cancellationToken);
            }

            if (manifest == null || manifest.Application != BackupManifest.CanonicalApplicationName || payload == null)
            {
                return Fail("Ogiltigt format i säkerhetskopians manifest eller datafil.");
            }

            // 4. Prepare shadow backup of existing live images folder for atomic rollback
            var liveImagesDir = Path.Combine(
                _storageOptions.BaseDataPath,
                _storageOptions.ImageFolderName.Replace('/', Path.DirectorySeparatorChar));
            Directory.CreateDirectory(liveImagesDir);
            Directory.CreateDirectory(shadowImagesDir);

            foreach (var existingImg in Directory.GetFiles(liveImagesDir))
            {
                File.Copy(existingImg, Path.Combine(shadowImagesDir, Path.GetFileName(existingImg)), overwrite: true);
            }

            // 5. Execute Database + Filesystem changes inside an atomic transaction with rollback recovery.
            // Coordinate with TodoService.WriteLock so concurrent To-Do mutations cannot interleave
            // with table replacement or read/write partially replaced IDs.
            await TodoService.AcquireWriteLockAsync(cancellationToken);
            try
            {
            await using var db = await _dbFactory.CreateDbContextAsync(cancellationToken);
            await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
            var committed = false;
            BackupRestoreResult? restoreResult = null;

            try
            {
                // Always clear reminder delivery history on content restore so restored events
                // do not inherit stale delivery rows or trigger retroactively.
                db.CalendarReminderDeliveries.RemoveRange(await db.CalendarReminderDeliveries.ToListAsync(cancellationToken));

                if (replaceExisting)
                {
                    db.RecipeRatings.RemoveRange(await db.RecipeRatings.ToListAsync(cancellationToken));
                    db.CalendarEventExceptionParticipants.RemoveRange(await db.CalendarEventExceptionParticipants.ToListAsync(cancellationToken));
                    db.CalendarEventParticipants.RemoveRange(await db.CalendarEventParticipants.ToListAsync(cancellationToken));
                    db.FamilyMembers.RemoveRange(await db.FamilyMembers.ToListAsync(cancellationToken));
                    db.TodoItems.RemoveRange(await db.TodoItems.ToListAsync(cancellationToken));
                    db.TodoLists.RemoveRange(await db.TodoLists.ToListAsync(cancellationToken));
                    db.CalendarEventExceptions.RemoveRange(await db.CalendarEventExceptions.ToListAsync(cancellationToken));
                    db.CalendarEvents.RemoveRange(await db.CalendarEvents.ToListAsync(cancellationToken));
                    db.WeeklyMenuShoppingContributions.RemoveRange(await db.WeeklyMenuShoppingContributions.ToListAsync(cancellationToken));
                    db.WeeklyMenuDayCategories.RemoveRange(await db.WeeklyMenuDayCategories.ToListAsync(cancellationToken));
                    db.WeeklyMenuPantryItems.RemoveRange(await db.WeeklyMenuPantryItems.ToListAsync(cancellationToken));
                    db.WeeklyMenuDays.RemoveRange(await db.WeeklyMenuDays.ToListAsync(cancellationToken));
                    db.WeeklyMenus.RemoveRange(await db.WeeklyMenus.ToListAsync(cancellationToken));
                    db.ShoppingListItems.RemoveRange(await db.ShoppingListItems.ToListAsync(cancellationToken));
                    db.RecipeCategories.RemoveRange(await db.RecipeCategories.ToListAsync(cancellationToken));
                    db.Ingredients.RemoveRange(await db.Ingredients.ToListAsync(cancellationToken));
                    db.Instructions.RemoveRange(await db.Instructions.ToListAsync(cancellationToken));
                    db.Recipes.RemoveRange(await db.Recipes.ToListAsync(cancellationToken));
                    db.Categories.RemoveRange(await db.Categories.ToListAsync(cancellationToken));
                    await db.SaveChangesAsync(cancellationToken);
                }

                // Restore Categories
                var existingCategories = await db.Categories.ToDictionaryAsync(c => c.Name, StringComparer.OrdinalIgnoreCase, cancellationToken);
                foreach (var catDto in payload.Categories)
                {
                    if (!existingCategories.TryGetValue(catDto.Name, out var category))
                    {
                        category = new Category
                        {
                            Name = catDto.Name,
                            ColorHex = catDto.ColorHex
                        };
                        db.Categories.Add(category);
                        existingCategories[catDto.Name] = category;
                    }
                }
                await db.SaveChangesAsync(cancellationToken);

                // Restore Recipes
                var restoredRecipesByOldId = new Dictionary<int, Recipe>();
                foreach (var recDto in payload.Recipes)
                {
                    var recipe = new Recipe
                    {
                        Title = recDto.Title,
                        Description = recDto.Description,
                        Notes = recDto.Notes,
                        PrepTimeMinutes = recDto.PrepTimeMinutes,
                        CookTimeMinutes = recDto.CookTimeMinutes,
                        Servings = recDto.Servings,
                        ServingsUnit = recDto.ServingsUnit,
                        ImagePath = recDto.ImagePath,
                        SourceUrl = recDto.SourceUrl,
                        SourceHost = recDto.SourceHost,
                        IsFavorite = recDto.IsFavorite,
                        CreatedAt = recDto.CreatedAt,
                        UpdatedAt = recDto.UpdatedAt,
                        Ingredients = recDto.Ingredients.Select(i => new Ingredient
                        {
                            OrderIndex = i.OrderIndex,
                            RawText = i.RawText,
                            Quantity = i.Quantity,
                            QuantityMax = i.QuantityMax,
                            Unit = i.Unit,
                            Name = i.Name,
                            Comment = i.Comment,
                            Preparation = i.Preparation,
                            GroupHeader = i.GroupHeader
                        }).ToList(),
                        Instructions = recDto.Instructions.Select(s => new InstructionStep
                        {
                            StepNumber = s.StepNumber,
                            InstructionText = s.InstructionText,
                            GroupHeader = s.GroupHeader
                        }).ToList()
                    };

                    foreach (var catName in recDto.CategoryNames.Distinct(StringComparer.OrdinalIgnoreCase))
                    {
                        if (existingCategories.TryGetValue(catName, out var cat))
                        {
                            recipe.RecipeCategories.Add(new RecipeCategory { Category = cat });
                        }
                    }

                    db.Recipes.Add(recipe);
                    if (recDto.Id > 0)
                    {
                        restoredRecipesByOldId[recDto.Id] = recipe;
                    }
                }

                // Restore Shopping List Items
                int fallbackSortOrder = 0;
                foreach (var shopDto in payload.ShoppingListItems)
                {
                    fallbackSortOrder++;
                    db.ShoppingListItems.Add(new ShoppingListItem
                    {
                        RawText = shopDto.RawText,
                        Quantity = shopDto.Quantity,
                        QuantityMax = shopDto.QuantityMax,
                        Unit = shopDto.Unit,
                        Name = shopDto.Name,
                        Comment = shopDto.Comment,
                        IsChecked = shopDto.IsChecked,
                        SortOrder = shopDto.SortOrder > 0 ? shopDto.SortOrder : fallbackSortOrder,
                        Department = shopDto.Department,
                        CreatedAt = shopDto.CreatedAt
                    });
                }

                await db.SaveChangesAsync(cancellationToken);

                // Restore Weekly Menus and their Shopping Contributions when present in backup
                var restoredWeeklyMenusCount = 0;
                if (payload.WeeklyMenus is { Count: > 0 })
                {
                    var restoredRecipesByTitle = await db.Recipes
                        .GroupBy(r => r.Title)
                        .ToDictionaryAsync(g => g.Key, g => g.First().Id, StringComparer.OrdinalIgnoreCase, cancellationToken);

                    foreach (var menuDto in payload.WeeklyMenus)
                    {
                        var existingMenu = await db.WeeklyMenus
                            .FirstOrDefaultAsync(m => m.WeekStartDate == menuDto.WeekStartDate, cancellationToken);
                        if (existingMenu != null)
                            continue;

                        var restoredMenu = new WeeklyMenu
                        {
                            WeekStartDate = menuDto.WeekStartDate,
                            IsoYear = menuDto.IsoYear,
                            IsoWeek = menuDto.IsoWeek,
                            Status = menuDto.Status,
                            ConfirmedAt = menuDto.ConfirmedAt,
                            CreatedAt = menuDto.CreatedAt,
                            UpdatedAt = menuDto.UpdatedAt,
                            PantryItems = (menuDto.PantryIngredients ?? [])
                                .Where(s => !string.IsNullOrWhiteSpace(s))
                                .Select((name, idx) => new WeeklyMenuPantryItem
                                {
                                    OrderIndex = idx + 1,
                                    IngredientName = name.Trim()
                                })
                                .ToList()
                        };

                        foreach (var dayDto in menuDto.Days ?? [])
                        {
                            int? matchedRecipeId = !string.IsNullOrWhiteSpace(dayDto.RecipeTitle) &&
                                                   restoredRecipesByTitle.TryGetValue(dayDto.RecipeTitle, out var rid)
                                ? rid
                                : null;

                            var restoredDay = new WeeklyMenuDay
                            {
                                DayIndex = dayDto.DayIndex,
                                Date = dayDto.Date,
                                RecipeId = matchedRecipeId,
                                Servings = matchedRecipeId.HasValue ? dayDto.Servings : null
                            };

                            foreach (var catName in (dayDto.CategoryNames ?? []).Distinct(StringComparer.OrdinalIgnoreCase))
                            {
                                if (existingCategories.TryGetValue(catName, out var cat))
                                {
                                    restoredDay.SelectedCategories.Add(new WeeklyMenuDayCategory { Category = cat });
                                }
                            }

                            restoredMenu.Days.Add(restoredDay);
                        }

                        foreach (var contribDto in menuDto.ShoppingContributions ?? [])
                        {
                            if (!string.IsNullOrWhiteSpace(contribDto.RecipeTitle) &&
                                !string.IsNullOrWhiteSpace(contribDto.ContributionKey) &&
                                restoredRecipesByTitle.TryGetValue(contribDto.RecipeTitle, out var contribRecipeId))
                            {
                                restoredMenu.ShoppingContributions.Add(new WeeklyMenuShoppingContribution
                                {
                                    WeekStartDate = menuDto.WeekStartDate,
                                    DayIndex = contribDto.DayIndex,
                                    RecipeId = contribRecipeId,
                                    ContributionKey = contribDto.ContributionKey,
                                    TargetServings = contribDto.TargetServings,
                                    AddedQuantity = contribDto.AddedQuantity,
                                    AddedQuantityMax = contribDto.AddedQuantityMax,
                                    Unit = contribDto.Unit,
                                    UpdatedAt = contribDto.UpdatedAt
                                });
                            }
                        }

                        db.WeeklyMenus.Add(restoredMenu);
                        restoredWeeklyMenusCount++;
                    }

                    await db.SaveChangesAsync(cancellationToken);
                }

                // Restore FamilyMembers before CalendarEvents so participant associations can resolve by name
                var familyMembersToRestore = payload.FamilyMembers ?? [];
                var restoredFamilyMembersCount = 0;
                var restoredMembersByOldId = new Dictionary<int, FamilyMember>();
                if (familyMembersToRestore.Count > 0)
                {
                    var seenMemberNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    var usedColorKeys = new List<string?>();
                    if (!replaceExisting)
                    {
                        var existingMembers = await db.FamilyMembers
                            .AsNoTracking()
                            .Select(m => new { m.Name, m.ColorKey })
                            .ToListAsync(cancellationToken);
                        foreach (var existing in existingMembers)
                        {
                            seenMemberNames.Add(existing.Name);
                            usedColorKeys.Add(existing.ColorKey);
                        }
                    }

                    // Reserve valid explicit colors from the backup first so legacy/missing
                    // members do not unnecessarily duplicate explicit colors.
                    foreach (var dto in familyMembersToRestore)
                    {
                        if (FamilyMemberColorPalette.TryNormalizeKey(dto.ColorKey, out var explicitColorKey))
                        {
                            usedColorKeys.Add(explicitColorKey);
                        }
                    }

                    var legacyFallbackIndex = usedColorKeys.Count;
                    foreach (var memberDto in familyMembersToRestore)
                    {
                        var trimmedName = (memberDto.Name ?? string.Empty).Trim();
                        if (string.IsNullOrWhiteSpace(trimmedName))
                        {
                            throw new InvalidOperationException("Ogiltig familjemedlem i säkerhetskopian: namn saknas.");
                        }

                        if (trimmedName.Length > FamilyMember.MaxNameLength)
                        {
                            throw new InvalidOperationException(
                                $"Ogiltig familjemedlem i säkerhetskopian: namnet \"{trimmedName}\" överskrider {FamilyMember.MaxNameLength} tecken.");
                        }

                        if (!seenMemberNames.Add(trimmedName))
                        {
                            throw new InvalidOperationException(
                                $"Ogiltig säkerhetskopia: duplicerad familjemedlem \"{trimmedName}\".");
                        }

                        string resolvedColorKey;
                        if (FamilyMemberColorPalette.TryNormalizeKey(memberDto.ColorKey, out var validColorKey))
                        {
                            resolvedColorKey = validColorKey;
                        }
                        else
                        {
                            resolvedColorKey = FamilyMemberColorPalette.SelectNextColorKey(usedColorKeys, legacyFallbackIndex++);
                            usedColorKeys.Add(resolvedColorKey);
                        }

                        var member = new FamilyMember
                        {
                            Name = trimmedName,
                            ColorKey = resolvedColorKey,
                            IsActive = memberDto.IsActive,
                            SortOrder = memberDto.SortOrder,
                            CreatedAt = memberDto.CreatedAt,
                            UpdatedAt = memberDto.UpdatedAt
                        };
                        db.FamilyMembers.Add(member);
                        if (memberDto.Id > 0)
                        {
                            restoredMembersByOldId[memberDto.Id] = member;
                        }
                        restoredFamilyMembersCount++;
                    }

                    await db.SaveChangesAsync(cancellationToken);
                }

                // Restore RecipeRatings when present in backup (empty in legacy backups)
                var recipeRatingsToRestore = payload.RecipeRatings ?? [];
                if (recipeRatingsToRestore.Count > 0)
                {
                    await db.SaveChangesAsync(cancellationToken);

                    var allRecipesList = await db.Recipes
                        .AsNoTracking()
                        .Select(r => new { r.Id, r.Title })
                        .ToListAsync(cancellationToken);

                    var allRecipesByTitle = allRecipesList
                        .GroupBy(r => r.Title, StringComparer.OrdinalIgnoreCase)
                        .ToDictionary(g => g.Key, g => g.First().Id, StringComparer.OrdinalIgnoreCase);

                    var allMemberIdByName = await db.FamilyMembers
                        .AsNoTracking()
                        .ToDictionaryAsync(m => m.Name, m => m.Id, StringComparer.OrdinalIgnoreCase, cancellationToken);

                    var existingRatings = replaceExisting
                        ? new Dictionary<(int RecipeId, int FamilyMemberId), RecipeRating>()
                        : await db.RecipeRatings.ToDictionaryAsync(
                            r => (r.RecipeId, r.FamilyMemberId),
                            cancellationToken);

                    var seenRatingKeys = new HashSet<(int RecipeId, int FamilyMemberId)>();

                    foreach (var ratingDto in recipeRatingsToRestore)
                    {
                        if (ratingDto.Stars < RecipeRating.MinStars || ratingDto.Stars > RecipeRating.MaxStars)
                        {
                            throw new InvalidOperationException(
                                $"Ogiltigt receptbetyg i säkerhetskopian: stjärnvärde {ratingDto.Stars} måste vara mellan {RecipeRating.MinStars} och {RecipeRating.MaxStars}.");
                        }

                        int resolvedRecipeId;
                        if (ratingDto.RecipeId > 0 && restoredRecipesByOldId.TryGetValue(ratingDto.RecipeId, out var mappedRecipe))
                        {
                            resolvedRecipeId = mappedRecipe.Id;
                        }
                        else if (ratingDto.RecipeId <= 0 &&
                                 !string.IsNullOrWhiteSpace(ratingDto.RecipeTitle) &&
                                 allRecipesByTitle.TryGetValue(ratingDto.RecipeTitle.Trim(), out var titleRecipeId))
                        {
                            resolvedRecipeId = titleRecipeId;
                        }
                        else
                        {
                            throw new InvalidOperationException(
                                $"Ogiltigt receptbetyg i säkerhetskopian: receptet (ID {ratingDto.RecipeId}) kunde inte hittas.");
                        }

                        int resolvedMemberId;
                        if (ratingDto.FamilyMemberId > 0 && restoredMembersByOldId.TryGetValue(ratingDto.FamilyMemberId, out var mappedMember))
                        {
                            resolvedMemberId = mappedMember.Id;
                        }
                        else if (ratingDto.FamilyMemberId <= 0 &&
                                 !string.IsNullOrWhiteSpace(ratingDto.FamilyMemberName) &&
                                 allMemberIdByName.TryGetValue(ratingDto.FamilyMemberName.Trim(), out var nameMemberId))
                        {
                            resolvedMemberId = nameMemberId;
                        }
                        else
                        {
                            throw new InvalidOperationException(
                                $"Ogiltigt receptbetyg i säkerhetskopian: familjemedlemmen (ID {ratingDto.FamilyMemberId}) kunde inte hittas.");
                        }

                        var key = (resolvedRecipeId, resolvedMemberId);
                        if (!seenRatingKeys.Add(key))
                        {
                            throw new InvalidOperationException(
                                "Ogiltig säkerhetskopia: duplicerat receptbetyg för samma recept och familjemedlem.");
                        }

                        if (existingRatings.TryGetValue(key, out var existingRating))
                        {
                            existingRating.Stars = ratingDto.Stars;
                            existingRating.UpdatedAt = ratingDto.UpdatedAt;
                        }
                        else
                        {
                            db.RecipeRatings.Add(new RecipeRating
                            {
                                RecipeId = resolvedRecipeId,
                                FamilyMemberId = resolvedMemberId,
                                Stars = ratingDto.Stars,
                                CreatedAt = ratingDto.CreatedAt,
                                UpdatedAt = ratingDto.UpdatedAt
                            });
                        }
                    }

                    await db.SaveChangesAsync(cancellationToken);
                }

                // Restore Calendar Events and Exceptions when present in backup (empty in legacy backups)
                var calendarEventsToRestore = payload.CalendarEvents ?? [];
                if (calendarEventsToRestore.Count > 0)
                {
                    var memberIdByName = await db.FamilyMembers
                        .AsNoTracking()
                        .ToDictionaryAsync(m => m.Name, m => m.Id, StringComparer.OrdinalIgnoreCase, cancellationToken);

                    foreach (var calDto in calendarEventsToRestore)
                    {
                        var restoredEvent = new CalendarEvent
                        {
                            Title = calDto.Title,
                            StartDate = calDto.StartDate,
                            IsAllDay = calDto.IsAllDay,
                            StartTime = calDto.IsAllDay ? null : calDto.StartTime,
                            EndTime = calDto.IsAllDay ? null : calDto.EndTime,
                            Location = calDto.Location,
                            Notes = calDto.Notes,
                            FamilyMembersCsv = CalendarFamilyMemberHelper.FormatCsv(
                                CalendarFamilyMemberHelper.ParseCsv(calDto.FamilyMembersCsv)),
                            ReminderMinutesBefore = calDto.ReminderMinutesBefore,
                            RecurrenceIntervalWeeks = calDto.RecurrenceIntervalWeeks,
                            RecurrenceDaysOfWeekMask = calDto.RecurrenceDaysOfWeekMask,
                            RecurrenceEndDate = calDto.RecurrenceEndDate,
                            CreatedAt = calDto.CreatedAt,
                            UpdatedAt = calDto.UpdatedAt
                        };

                        foreach (var participantName in (calDto.ParticipantNames ?? [])
                            .Where(n => !string.IsNullOrWhiteSpace(n))
                            .Select(n => n.Trim())
                            .Distinct(StringComparer.OrdinalIgnoreCase))
                        {
                            if (!memberIdByName.TryGetValue(participantName, out var memberId))
                            {
                                throw new InvalidOperationException(
                                    $"Ogiltig säkerhetskopia: kalenderhändelsen \"{calDto.Title}\" refererar till okänd familjemedlem \"{participantName}\".");
                            }

                            restoredEvent.Participants.Add(new CalendarEventParticipant
                            {
                                FamilyMemberId = memberId
                            });
                        }

                        foreach (var exDto in calDto.Exceptions ?? [])
                        {
                            var restoredException = new CalendarEventException
                            {
                                OriginalDate = exDto.OriginalDate,
                                IsCancelled = exDto.IsCancelled,
                                OverrideDate = exDto.OverrideDate,
                                OverrideTitle = exDto.OverrideTitle,
                                OverrideIsAllDay = exDto.OverrideIsAllDay,
                                OverrideStartTime = exDto.OverrideStartTime,
                                OverrideEndTime = exDto.OverrideEndTime,
                                OverrideLocation = exDto.OverrideLocation,
                                OverrideNotes = exDto.OverrideNotes,
                                OverrideFamilyMembersCsv = exDto.OverrideFamilyMembersCsv == null
                                    ? null
                                    : (CalendarFamilyMemberHelper.FormatCsv(
                                           CalendarFamilyMemberHelper.ParseCsv(exDto.OverrideFamilyMembersCsv)) ?? string.Empty),
                                OverrideParticipants = exDto.OverrideParticipants,
                                OverrideReminderMinutesBefore = exDto.OverrideReminderMinutesBefore,
                                OverrideReminderCleared = exDto.OverrideReminderCleared,
                                CreatedAt = exDto.CreatedAt,
                                UpdatedAt = exDto.UpdatedAt
                            };

                            if (exDto.OverrideParticipants)
                            {
                                foreach (var participantName in (exDto.ParticipantNames ?? [])
                                    .Where(n => !string.IsNullOrWhiteSpace(n))
                                    .Select(n => n.Trim())
                                    .Distinct(StringComparer.OrdinalIgnoreCase))
                                {
                                    if (!memberIdByName.TryGetValue(participantName, out var memberId))
                                    {
                                        throw new InvalidOperationException(
                                            $"Ogiltig säkerhetskopia: kalenderundantag för \"{calDto.Title}\" ({exDto.OriginalDate:yyyy-MM-dd}) refererar till okänd familjemedlem \"{participantName}\".");
                                    }

                                    restoredException.Participants.Add(new CalendarEventExceptionParticipant
                                    {
                                        FamilyMemberId = memberId
                                    });
                                }
                            }

                            restoredEvent.Exceptions.Add(restoredException);
                        }

                        db.CalendarEvents.Add(restoredEvent);
                    }

                    await db.SaveChangesAsync(cancellationToken);
                }

                // Restore TodoLists and TodoItems when present in backup (empty in legacy backups)
                var todoListsToRestore = payload.TodoLists ?? [];
                var restoredTodoItemsCount = 0;
                if (todoListsToRestore.Count > 0)
                {
                    // Preserve legacy duplicate list names during backup restoration so previously valid
                    // user data remains recoverable while still rejecting blank or oversized fields.
                    var restoredTodoListPairs = new List<(TodoList List, int RawSortOrder, int OriginalIndex)>(todoListsToRestore.Count);

                    for (var listIdx = 0; listIdx < todoListsToRestore.Count; listIdx++)
                    {
                        var listDto = todoListsToRestore[listIdx];
                        var trimmedListName = (listDto.Name ?? string.Empty).Trim();
                        if (string.IsNullOrWhiteSpace(trimmedListName))
                        {
                            throw new InvalidOperationException("Ogiltig att göra-lista i säkerhetskopian: listnamn saknas.");
                        }

                        if (trimmedListName.Length > TodoList.MaxNameLength)
                        {
                            throw new InvalidOperationException(
                                $"Ogiltig att göra-lista i säkerhetskopian: listnamnet \"{trimmedListName}\" överskrider {TodoList.MaxNameLength} tecken.");
                        }

                        var rawItems = listDto.Items ?? [];
                        var restoredItemPairs = new List<(TodoItem Item, int RawSortOrder, int OriginalIndex)>(rawItems.Count);

                        for (var itemIdx = 0; itemIdx < rawItems.Count; itemIdx++)
                        {
                            var itemDto = rawItems[itemIdx];
                            var trimmedTitle = (itemDto.Title ?? string.Empty).Trim();
                            if (string.IsNullOrWhiteSpace(trimmedTitle))
                            {
                                throw new InvalidOperationException(
                                    $"Ogiltig uppgift i att göra-listan \"{trimmedListName}\": titel saknas.");
                            }

                            if (trimmedTitle.Length > TodoItem.MaxTitleLength)
                            {
                                throw new InvalidOperationException(
                                    $"Ogiltig uppgift i att göra-listan \"{trimmedListName}\": titeln överskrider {TodoItem.MaxTitleLength} tecken.");
                            }

                            var trimmedNotes = string.IsNullOrWhiteSpace(itemDto.Notes) ? null : itemDto.Notes.Trim();
                            if (trimmedNotes != null && trimmedNotes.Length > TodoItem.MaxNotesLength)
                            {
                                throw new InvalidOperationException(
                                    $"Ogiltig uppgift \"{trimmedTitle}\" i att göra-listan \"{trimmedListName}\": anteckningen överskrider {TodoItem.MaxNotesLength} tecken.");
                            }

                            var restoredItem = new TodoItem
                            {
                                Title = trimmedTitle,
                                Notes = trimmedNotes,
                                IsCompleted = itemDto.IsCompleted,
                                CompletedAt = itemDto.IsCompleted ? itemDto.CompletedAt : null,
                                CreatedAt = itemDto.CreatedAt,
                                UpdatedAt = itemDto.UpdatedAt
                            };

                            restoredItemPairs.Add((restoredItem, itemDto.SortOrder, itemIdx));
                        }

                        var orderedItems = restoredItemPairs
                            .OrderBy(p => p.RawSortOrder > 0 ? p.RawSortOrder : int.MaxValue)
                            .ThenBy(p => p.OriginalIndex)
                            .Select((p, idx) =>
                            {
                                p.Item.SortOrder = idx + 1;
                                return p.Item;
                            })
                            .ToList();

                        var restoredList = new TodoList
                        {
                            Name = trimmedListName,
                            SortOrder = listDto.IsArchived ? 0 : listDto.SortOrder,
                            IsArchived = listDto.IsArchived,
                            ArchivedAt = listDto.IsArchived ? listDto.ArchivedAt : null,
                            CreatedAt = listDto.CreatedAt,
                            UpdatedAt = listDto.UpdatedAt,
                            Items = orderedItems
                        };

                        restoredTodoItemsCount += restoredList.Items.Count;
                        restoredTodoListPairs.Add((restoredList, listDto.SortOrder, listIdx));
                    }

                    var orderedActiveLists = restoredTodoListPairs
                        .Where(p => !p.List.IsArchived)
                        .OrderBy(p => p.RawSortOrder > 0 ? p.RawSortOrder : int.MaxValue)
                        .ThenBy(p => p.OriginalIndex)
                        .Select(p => p.List)
                        .ToList();

                    for (var i = 0; i < orderedActiveLists.Count; i++)
                    {
                        orderedActiveLists[i].SortOrder = i + 1;
                    }

                    foreach (var pair in restoredTodoListPairs)
                    {
                        if (pair.List.IsArchived)
                        {
                            pair.List.SortOrder = 0;
                        }
                        db.TodoLists.Add(pair.List);
                    }

                    await db.SaveChangesAsync(cancellationToken);
                }

                // Persist the restore barrier atomically within the restore transaction so
                // reminders scheduled prior to this restore cannot fire retroactively even after restart.
                var restoredAtUtc = _timeProvider.GetUtcNow();
                var systemState = await db.CalendarReminderSystemStates
                    .FirstOrDefaultAsync(s => s.Id == CalendarReminderSystemState.SingletonId, cancellationToken);
                if (systemState == null)
                {
                    systemState = new CalendarReminderSystemState
                    {
                        Id = CalendarReminderSystemState.SingletonId,
                        LastContentRestoredAtUtc = restoredAtUtc,
                        UpdatedAt = restoredAtUtc
                    };
                    db.CalendarReminderSystemStates.Add(systemState);
                }
                else
                {
                    systemState.LastContentRestoredAtUtc = restoredAtUtc;
                    systemState.UpdatedAt = restoredAtUtc;
                }
                await db.SaveChangesAsync(cancellationToken);

                // Swap filesystem images
                if (replaceExisting)
                {
                    foreach (var oldFile in Directory.GetFiles(liveImagesDir))
                    {
                        File.Delete(oldFile);
                    }
                }

                var stagedImagesDir = Path.Combine(stagingRoot, "images", "recipes");
                if (Directory.Exists(stagedImagesDir))
                {
                    foreach (var stagedFile in Directory.GetFiles(stagedImagesDir))
                    {
                        var destFile = Path.Combine(liveImagesDir, Path.GetFileName(stagedFile));
                        File.Copy(stagedFile, destFile, overwrite: true);
                    }
                }

                // Invoke optional test hook before committing transaction
                BeforeCommitTestHook?.Invoke();

                await transaction.CommitAsync(cancellationToken);
                committed = true;
                restoreResult = new BackupRestoreResult
                {
                    Success = true,
                    RestoredCategories = payload.Categories.Count,
                    RestoredRecipes = payload.Recipes.Count,
                    RestoredImages = extractedImageCount,
                    RestoredWeeklyMenus = restoredWeeklyMenusCount,
                    RestoredCalendarEvents = calendarEventsToRestore.Count,
                    RestoredTodoLists = todoListsToRestore.Count,
                    RestoredTodoItems = restoredTodoItemsCount,
                    RestoredFamilyMembers = restoredFamilyMembersCount
                };
            }
            catch (Exception innerEx) when (!committed)
            {
                _logger.LogError(innerEx, "Fel under återställning av säkerhetskopia; rullar tillbaka databas och bildfiler.");

                await transaction.RollbackAsync(CancellationToken.None);

                // Rollback filesystem images from shadow copy
                try
                {
                    foreach (var currentFile in Directory.GetFiles(liveImagesDir))
                    {
                        File.Delete(currentFile);
                    }
                    foreach (var shadowFile in Directory.GetFiles(shadowImagesDir))
                    {
                        File.Copy(shadowFile, Path.Combine(liveImagesDir, Path.GetFileName(shadowFile)), overwrite: true);
                    }
                }
                catch (Exception fsEx)
                {
                    _logger.LogCritical(fsEx, "Kunde inte återställa skuggkopia av bildmappen vid rollback.");
                }

                return Fail($"Återställningen avbröts och rullades tillbaka: {innerEx.Message}");
            }

            // Publish notifications only after CommitAsync succeeds and while TodoService.WriteLock
            // is still held so RestoreGeneration increments before queued To-Do mutations can proceed.
            // Isolate each notifier and subscriber failure so a throwing subscriber never rolls back
            // or masks a committed restore.
            PublishPostRestoreNotifications();

            return restoreResult!;
            }
            finally
            {
                TodoService.ReleaseWriteLock();
            }
        }
        catch (InvalidDataException)
        {
            return Fail("Filen är inte ett giltigt ZIP-arkiv.");
        }
        finally
        {
            TryDeleteDirectory(stagingRoot);
            TryDeleteDirectory(shadowImagesDir);
        }
    }

    private void PublishPostRestoreNotifications()
    {
        void NotifySafe(string domain, Action action)
        {
            try
            {
                action();
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Notifieringsfel efter genomförd backup-återställning ({Domain}).", domain);
            }
        }

        // Increment To-Do RestoreGeneration first while WriteLock is still held.
        NotifySafe("Todo", () => _todoNotifier?.NotifyRestored(
            ex => _logger.LogWarning(ex, "Prenumerantfel vid TodoNotifier.NotifyRestored efter backup-återställning.")));
        NotifySafe("ShoppingList", () =>
        {
            _shoppingListNotifier?.ClearDeletedItems();
            _shoppingListNotifier?.NotifyOrderingChanged();
        });
        NotifySafe("Calendar", () => _calendarNotifier?.NotifyChanged(
            ex => _logger.LogWarning(ex, "Prenumerantfel vid CalendarNotifier.NotifyChanged efter backup-återställning.")));
        NotifySafe("FamilyMember", () => _familyMemberNotifier?.NotifyChanged());
        NotifySafe("RecipeRating", () => _recipeRatingNotifier?.NotifyChanged());
    }

    private static bool IsAllowedImageExtension(string ext) =>
        ext.Equals(".webp", StringComparison.OrdinalIgnoreCase) ||
        ext.Equals(".jpg", StringComparison.OrdinalIgnoreCase) ||
        ext.Equals(".jpeg", StringComparison.OrdinalIgnoreCase) ||
        ext.Equals(".png", StringComparison.OrdinalIgnoreCase);

    private static BackupRestoreResult Fail(string message) =>
        new() { Success = false, ErrorMessage = message };

    private static void TryDeleteDirectory(string path)
    {
        try
        {
            if (Directory.Exists(path))
                Directory.Delete(path, recursive: true);
        }
        catch
        {
            // Ignore cleanup errors in temp directory
        }
    }

    private sealed class BackupDataPayload
    {
        public List<BackupCategoryDto> Categories { get; set; } = new();
        public List<BackupRecipeDto> Recipes { get; set; } = new();
        public List<BackupShoppingItemDto> ShoppingListItems { get; set; } = new();
        public List<BackupWeeklyMenuDto> WeeklyMenus { get; set; } = new();
        public List<BackupCalendarEventDto> CalendarEvents { get; set; } = new();
        public List<BackupTodoListDto> TodoLists { get; set; } = new();
        public List<BackupFamilyMemberDto> FamilyMembers { get; set; } = new();
        public List<BackupRecipeRatingDto> RecipeRatings { get; set; } = new();
    }

    private sealed class BackupCategoryDto
    {
        public string Name { get; set; } = string.Empty;
        public string ColorHex { get; set; } = "#e07a5f";
    }

    private sealed class BackupRecipeDto
    {
        public int Id { get; set; }
        public string Title { get; set; } = string.Empty;
        public string? Description { get; set; }
        public string? Notes { get; set; }
        public int? PrepTimeMinutes { get; set; }
        public int? CookTimeMinutes { get; set; }
        public int Servings { get; set; } = 4;
        public string ServingsUnit { get; set; } = "portioner";
        public string? ImagePath { get; set; }
        public string? SourceUrl { get; set; }
        public string? SourceHost { get; set; }
        public bool IsFavorite { get; set; }
        public DateTimeOffset CreatedAt { get; set; }
        public DateTimeOffset UpdatedAt { get; set; }
        public List<string> CategoryNames { get; set; } = new();
        public List<BackupIngredientDto> Ingredients { get; set; } = new();
        public List<BackupInstructionDto> Instructions { get; set; } = new();
    }

    private sealed class BackupIngredientDto
    {
        public int OrderIndex { get; set; }
        public string RawText { get; set; } = string.Empty;
        public decimal? Quantity { get; set; }
        public decimal? QuantityMax { get; set; }
        public string? Unit { get; set; }
        public string Name { get; set; } = string.Empty;
        public string? Comment { get; set; }
        public string? Preparation { get; set; }
        public string? GroupHeader { get; set; }
    }

    private sealed class BackupInstructionDto
    {
        public int StepNumber { get; set; }
        public string InstructionText { get; set; } = string.Empty;
        public string? GroupHeader { get; set; }
    }

    private sealed class BackupShoppingItemDto
    {
        public string RawText { get; set; } = string.Empty;
        public decimal? Quantity { get; set; }
        public decimal? QuantityMax { get; set; }
        public string? Unit { get; set; }
        public string Name { get; set; } = string.Empty;
        public string? Comment { get; set; }
        public bool IsChecked { get; set; }
        public int SortOrder { get; set; }
        public string? Department { get; set; }
        public DateTimeOffset CreatedAt { get; set; }
    }

    private sealed class BackupWeeklyMenuDto
    {
        public DateOnly WeekStartDate { get; set; }
        public int IsoYear { get; set; }
        public int IsoWeek { get; set; }
        public WeeklyMenuStatus Status { get; set; }
        public DateTimeOffset? ConfirmedAt { get; set; }
        public DateTimeOffset CreatedAt { get; set; }
        public DateTimeOffset UpdatedAt { get; set; }
        public List<string> PantryIngredients { get; set; } = new();
        public List<BackupWeeklyMenuDayDto> Days { get; set; } = new();
        public List<BackupWeeklyMenuContributionDto> ShoppingContributions { get; set; } = new();
    }

    private sealed class BackupWeeklyMenuDayDto
    {
        public int DayIndex { get; set; }
        public DateOnly Date { get; set; }
        public string? RecipeTitle { get; set; }
        public int? Servings { get; set; }
        public List<string> CategoryNames { get; set; } = new();
    }

    private sealed class BackupWeeklyMenuContributionDto
    {
        public int DayIndex { get; set; }
        public string RecipeTitle { get; set; } = string.Empty;
        public string ContributionKey { get; set; } = string.Empty;
        public int TargetServings { get; set; }
        public decimal? AddedQuantity { get; set; }
        public decimal? AddedQuantityMax { get; set; }
        public string? Unit { get; set; }
        public DateTimeOffset UpdatedAt { get; set; }
    }

    private sealed class BackupCalendarEventDto
    {
        public string Title { get; set; } = string.Empty;
        public DateOnly StartDate { get; set; }
        public bool IsAllDay { get; set; }
        public TimeOnly? StartTime { get; set; }
        public TimeOnly? EndTime { get; set; }
        public string? Location { get; set; }
        public string? Notes { get; set; }
        public string? FamilyMembersCsv { get; set; }
        public List<string> ParticipantNames { get; set; } = new();
        public int? ReminderMinutesBefore { get; set; }
        public int RecurrenceIntervalWeeks { get; set; }
        public int RecurrenceDaysOfWeekMask { get; set; }
        public DateOnly? RecurrenceEndDate { get; set; }
        public DateTimeOffset CreatedAt { get; set; }
        public DateTimeOffset UpdatedAt { get; set; }
        public List<BackupCalendarEventExceptionDto> Exceptions { get; set; } = new();
    }

    private sealed class BackupCalendarEventExceptionDto
    {
        public DateOnly OriginalDate { get; set; }
        public bool IsCancelled { get; set; }
        public DateOnly? OverrideDate { get; set; }
        public string? OverrideTitle { get; set; }
        public bool? OverrideIsAllDay { get; set; }
        public TimeOnly? OverrideStartTime { get; set; }
        public TimeOnly? OverrideEndTime { get; set; }
        public string? OverrideLocation { get; set; }
        public string? OverrideNotes { get; set; }
        public string? OverrideFamilyMembersCsv { get; set; }
        public bool OverrideParticipants { get; set; }
        public List<string> ParticipantNames { get; set; } = new();
        public int? OverrideReminderMinutesBefore { get; set; }
        public bool OverrideReminderCleared { get; set; }
        public DateTimeOffset CreatedAt { get; set; }
        public DateTimeOffset UpdatedAt { get; set; }
    }

    private sealed class BackupTodoListDto
    {
        public string Name { get; set; } = string.Empty;
        public int SortOrder { get; set; }
        public bool IsArchived { get; set; }
        public DateTimeOffset? ArchivedAt { get; set; }
        public DateTimeOffset CreatedAt { get; set; }
        public DateTimeOffset UpdatedAt { get; set; }
        public List<BackupTodoItemDto> Items { get; set; } = new();
    }

    private sealed class BackupTodoItemDto
    {
        public string Title { get; set; } = string.Empty;
        public string? Notes { get; set; }
        public bool IsCompleted { get; set; }
        public DateTimeOffset? CompletedAt { get; set; }
        public int SortOrder { get; set; }
        public DateTimeOffset CreatedAt { get; set; }
        public DateTimeOffset UpdatedAt { get; set; }
    }

    private sealed class BackupFamilyMemberDto
    {
        public int Id { get; set; }
        public string Name { get; set; } = string.Empty;
        public string? ColorKey { get; set; }
        public bool IsActive { get; set; } = true;
        public int SortOrder { get; set; }
        public DateTimeOffset CreatedAt { get; set; }
        public DateTimeOffset UpdatedAt { get; set; }
    }

    private sealed class BackupRecipeRatingDto
    {
        public int RecipeId { get; set; }
        public string? RecipeTitle { get; set; }
        public int FamilyMemberId { get; set; }
        public string? FamilyMemberName { get; set; }
        public int Stars { get; set; }
        public DateTimeOffset CreatedAt { get; set; }
        public DateTimeOffset UpdatedAt { get; set; }
    }
}

