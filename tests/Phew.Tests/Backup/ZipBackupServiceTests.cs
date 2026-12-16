using System.IO.Compression;
using System.Text;
using System.Text.Json;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Phew.Core.Interfaces;
using Phew.Core.Models;
using Phew.Core.Services;
using Phew.Infrastructure.Backup;
using Phew.Infrastructure.Data;
using Phew.Infrastructure.Services;
using Phew.Infrastructure.Storage;
using Phew.Tests.Infrastructure;

namespace Phew.Tests.Backup;

public class ZipBackupServiceTests : IDisposable
{
    private readonly string _tempDataDir;
    private readonly TestDbContextFactory _sourceDbFactory;
    private readonly TestDbContextFactory _targetDbFactory;

    public ZipBackupServiceTests()
    {
        _tempDataDir = Path.Combine(Path.GetTempPath(), $"rb_backup_test_{Guid.NewGuid():N}");
        Directory.CreateDirectory(Path.Combine(_tempDataDir, "source", "images", "recipes"));
        Directory.CreateDirectory(Path.Combine(_tempDataDir, "target", "images", "recipes"));

        _sourceDbFactory = new TestDbContextFactory();
        _targetDbFactory = new TestDbContextFactory();
    }

    private ZipBackupService CreateBackupService(
        TestDbContextFactory dbFactory,
        string subFolder,
        BackupLimitsOptions? limits = null,
        ShoppingListNotifier? shoppingListNotifier = null,
        CalendarNotifier? calendarNotifier = null,
        TodoNotifier? todoNotifier = null,
        FamilyMemberNotifier? familyMemberNotifier = null)
    {
        var opts = Options.Create(new ImageStorageOptions
        {
            BaseDataPath = Path.Combine(_tempDataDir, subFolder),
            ImageFolderName = "images/recipes"
        });
        return new ZipBackupService(
            dbFactory,
            opts,
            NullLogger<ZipBackupService>.Instance,
            limits,
            shoppingListNotifier,
            calendarNotifier,
            todoNotifier: todoNotifier,
            familyMemberNotifier: familyMemberNotifier);
    }

    private static ShoppingListService CreateShoppingListService(
        TestDbContextFactory dbFactory,
        ShoppingListNotifier? notifier = null) =>
        new(dbFactory, new ShoppingListAggregator(new ServingCalculator()), new SwedishIngredientParser(), notifier);

    private static Task<Recipe> CreateSingleIngredientRecipeAsync(
        TestDbContextFactory dbFactory,
        string title,
        decimal quantity,
        string unit,
        string ingredientName)
    {
        var recipeService = new RecipeService(dbFactory, new MockImageStorageService(), NullLogger<RecipeService>.Instance);
        return recipeService.CreateRecipeAsync(
            new Recipe
            {
                Title = title,
                Servings = 4,
                Ingredients =
                [
                    new Ingredient
                    {
                        OrderIndex = 1,
                        Quantity = quantity,
                        Unit = unit,
                        Name = ingredientName,
                        RawText = $"{quantity} {unit} {ingredientName}"
                    }
                ]
            },
            []);
    }

    private static async Task<byte[]> CreateLegacyZipBytesAsync(string manifestJson, string dataJson)
    {
        using var ms = new MemoryStream();
        using (var archive = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
        {
            var mEntry = archive.CreateEntry("manifest.json");
            await using (var s = mEntry.Open())
                await s.WriteAsync(Encoding.UTF8.GetBytes(manifestJson));

            var dEntry = archive.CreateEntry("data.json");
            await using (var s = dEntry.Open())
                await s.WriteAsync(Encoding.UTF8.GetBytes(dataJson));
        }

        return ms.ToArray();
    }

    [Fact]
    public async Task ExportAndRestore_RoundTrip_ShouldRestoreRecipesCategoriesShoppingListAndImages()
    {
        var catService = new CategoryService(_sourceDbFactory, NullLogger<CategoryService>.Instance);
        var cat = await catService.CreateCategoryAsync(new Category { Name = "Husmanskost", ColorHex = "#e07a5f" });

        var recipeService = new RecipeService(_sourceDbFactory, new MockImageStorageService(), NullLogger<RecipeService>.Instance);
        await recipeService.CreateRecipeAsync(
            new Recipe
            {
                Title = "Kåldolmar",
                Description = "Klassiska kåldolmar med gräddsås.",
                Servings = 4,
                ImagePath = "images/recipes/kaldolmar.webp",
                IsFavorite = true,
                Ingredients =
                [
                    new Ingredient { OrderIndex = 1, Quantity = 500m, Unit = "g", Name = "blandfärs", RawText = "500 g blandfärs" }
                ],
                Instructions =
                [
                    new InstructionStep { StepNumber = 1, InstructionText = "Förväll vitkålsbladen." }
                ]
            },
            [cat.Id]);

        var sourceImgPath = Path.Combine(_tempDataDir, "source", "images", "recipes", "kaldolmar.webp");
        await File.WriteAllBytesAsync(sourceImgPath, [1, 2, 3, 4, 5]);

        var exporter = CreateBackupService(_sourceDbFactory, "source");
        var zipBytes = await exporter.CreateBackupArchiveAsync();
        zipBytes.Should().NotBeEmpty();

        var restorer = CreateBackupService(_targetDbFactory, "target");
        using var zipStream = new MemoryStream(zipBytes);
        var restoreResult = await restorer.RestoreFromArchiveAsync(zipStream, replaceExisting: true);

        restoreResult.Success.Should().BeTrue();
        restoreResult.RestoredRecipes.Should().Be(1);
        restoreResult.RestoredImages.Should().Be(1);

        var targetRecipeService = new RecipeService(_targetDbFactory, new MockImageStorageService(), NullLogger<RecipeService>.Instance);
        var restoredRecipes = await targetRecipeService.GetRecipesAsync();
        restoredRecipes.Should().ContainSingle(r => r.Title == "Kåldolmar" && r.IsFavorite);

        var targetImgPath = Path.Combine(_tempDataDir, "target", "images", "recipes", "kaldolmar.webp");
        File.Exists(targetImgPath).Should().BeTrue();
        (await File.ReadAllBytesAsync(targetImgPath)).Should().Equal([1, 2, 3, 4, 5]);
    }

    [Fact]
    public async Task RestoreFromArchiveAsync_WhenZipContainsPathTraversal_ShouldRejectWithZipSlipError()
    {
        using var ms = new MemoryStream();
        using (var archive = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
        {
            var traversalEntry = archive.CreateEntry("../../outside.txt");
            await using var s = traversalEntry.Open();
            await s.WriteAsync("malicious"u8.ToArray());
        }
        ms.Position = 0;

        var restorer = CreateBackupService(_targetDbFactory, "target");
        var result = await restorer.RestoreFromArchiveAsync(ms);

        result.Success.Should().BeFalse();
        result.ErrorMessage.Should().Contain("Zip-Slip");
    }

    [Fact]
    public async Task RestoreFromArchiveAsync_WhenEntryCountExceedsLimit_ShouldRejectArchive()
    {
        using var ms = new MemoryStream();
        using (var archive = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
        {
            for (int i = 0; i < 6; i++)
            {
                var entry = archive.CreateEntry($"images/recipes/img{i}.webp");
                await using var s = entry.Open();
                await s.WriteAsync(new byte[] { 1, 2 });
            }
        }
        ms.Position = 0;

        var limits = new BackupLimitsOptions { MaxEntryCount = 5 };
        var restorer = CreateBackupService(_targetDbFactory, "target", limits);
        var result = await restorer.RestoreFromArchiveAsync(ms);

        result.Success.Should().BeFalse();
        result.ErrorMessage.Should().Contain("för många filer");
    }

    [Fact]
    public async Task RestoreFromArchiveAsync_WhenUncompressedSizeExceedsLimit_ShouldRejectZipBomb()
    {
        using var ms = new MemoryStream();
        using (var archive = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
        {
            var entry = archive.CreateEntry("manifest.json");
            await using var s = entry.Open();
            await s.WriteAsync(new byte[2048]);
        }
        ms.Position = 0;

        var limits = new BackupLimitsOptions { MaxUncompressedTotalBytes = 1024 };
        var restorer = CreateBackupService(_targetDbFactory, "target", limits);
        var result = await restorer.RestoreFromArchiveAsync(ms);

        result.Success.Should().BeFalse();
        result.ErrorMessage.Should().Contain("Zip-Bomb");
    }

    [Fact]
    public async Task RestoreFromArchiveAsync_WhenFailureOccursMidRestore_ShouldRollbackDatabaseAndImages()
    {
        // 1. Seed existing target database and target image file
        var targetRecipeService = new RecipeService(_targetDbFactory, new MockImageStorageService(), NullLogger<RecipeService>.Instance);
        await targetRecipeService.CreateRecipeAsync(
            new Recipe { Title = "Ursprungligt Recept", Servings = 2 },
            []);

        var existingImageFile = Path.Combine(_tempDataDir, "target", "images", "recipes", "original.webp");
        await File.WriteAllBytesAsync(existingImageFile, [9, 9, 9]);

        // 2. Create a valid backup from source containing a different recipe
        var sourceRecipeService = new RecipeService(_sourceDbFactory, new MockImageStorageService(), NullLogger<RecipeService>.Instance);
        await sourceRecipeService.CreateRecipeAsync(
            new Recipe { Title = "Nytt Recept Från Backup", Servings = 4 },
            []);

        var exporter = CreateBackupService(_sourceDbFactory, "source");
        var zipBytes = await exporter.CreateBackupArchiveAsync();

        // 3. Configure restorer to throw right before commit
        var restorer = CreateBackupService(_targetDbFactory, "target");
        restorer.BeforeCommitTestHook = () => throw new IOException("Simulerat diskfel före commit");

        using var stream = new MemoryStream(zipBytes);
        var result = await restorer.RestoreFromArchiveAsync(stream, replaceExisting: true);

        result.Success.Should().BeFalse();
        result.ErrorMessage.Should().Contain("rullades tillbaka");

        // 4. Verify database rolled back and still contains "Ursprungligt Recept"
        var remainingRecipes = await targetRecipeService.GetRecipesAsync();
        remainingRecipes.Should().ContainSingle(r => r.Title == "Ursprungligt Recept");

        // 5. Verify filesystem shadow rollback restored "original.webp"
        File.Exists(existingImageFile).Should().BeTrue();
        (await File.ReadAllBytesAsync(existingImageFile)).Should().Equal([9, 9, 9]);
    }

    [Fact]
    public async Task ExportAndRestore_I3_24_ShouldExcludeShoppingListFromExport_PreserveCurrentShoppingList_AndIgnoreLegacyShoppingItems()
    {
        await using (var sourceDb = _sourceDbFactory.CreateDbContext())
        {
            sourceDb.ShoppingListItems.AddRange(
                new ShoppingListItem
                {
                    Name = "grädde",
                    Quantity = 3m,
                    Unit = "dl",
                    Comment = "Extra vispad grädde till garnering, mängd ej angiven",
                    RawText = "3 dl grädde",
                    SortOrder = 1,
                    IsChecked = false
                },
                new ShoppingListItem
                {
                    Name = "spiskummin",
                    Quantity = 2m,
                    QuantityMax = 4m,
                    Unit = "tsk",
                    Comment = "malen",
                    RawText = "2–4 tsk spiskummin",
                    SortOrder = 2,
                    IsChecked = true
                });
            await sourceDb.SaveChangesAsync();
        }

        var exporter = CreateBackupService(_sourceDbFactory, "source");
        var zipBytes = await exporter.CreateBackupArchiveAsync();

        // Export must be read-only and exclude shopping list items
        await using (var sourceDbCheck = _sourceDbFactory.CreateDbContext())
        {
            sourceDbCheck.ShoppingListItems.Count().Should().Be(2);
        }

        await using (var targetDbSeed = _targetDbFactory.CreateDbContext())
        {
            targetDbSeed.ShoppingListItems.Add(new ShoppingListItem
            {
                Name = "smör",
                Quantity = 500m,
                Unit = "g",
                Comment = "normalsaltat",
                RawText = "500 g smör",
                SortOrder = 7,
                IsChecked = false
            });
            await targetDbSeed.SaveChangesAsync();
        }

        var restorer = CreateBackupService(_targetDbFactory, "target");
        using (var zipStream = new MemoryStream(zipBytes))
        {
            var restoreResult = await restorer.RestoreFromArchiveAsync(zipStream, replaceExisting: true);
            restoreResult.Success.Should().BeTrue();
        }

        await using (var targetDb = _targetDbFactory.CreateDbContext())
        {
            var items = targetDb.ShoppingListItems.OrderBy(x => x.SortOrder).ToList();
            items.Should().ContainSingle();
            items[0].Name.Should().Be("smör");
            items[0].Quantity.Should().Be(500m);
            items[0].Comment.Should().Be("normalsaltat");
            items[0].SortOrder.Should().Be(7);
        }

        // Also verify that an older legacy backup archive without "comment" or "quantityMax" on shoppingListItems
        // is accepted cleanly while ignoring the archived shopping items
        using var legacyZipMs = new MemoryStream();
        using (var archive = new ZipArchive(legacyZipMs, ZipArchiveMode.Create, leaveOpen: true))
        {
            var manifestEntry = archive.CreateEntry("manifest.json");
            await using (var s = manifestEntry.Open())
            {
                await s.WriteAsync(Encoding.UTF8.GetBytes("""
                    {
                      "formatVersion": 1,
                      "application": "Phew",
                      "exportedAtUtc": "2026-11-01T12:00:00Z",
                      "categoryCount": 0,
                      "recipeCount": 0,
                      "shoppingListItemCount": 1,
                      "imageCount": 0
                    }
                    """));
            }

            var dataEntry = archive.CreateEntry("data.json");
            await using (var s = dataEntry.Open())
            {
                await s.WriteAsync(Encoding.UTF8.GetBytes("""
                    {
                      "categories": [],
                      "recipes": [],
                      "shoppingListItems": [
                        {
                          "rawText": "2 dl mjölk",
                          "quantity": 2.0,
                          "unit": "dl",
                          "name": "mjölk",
                          "isChecked": false,
                          "sortOrder": 1,
                          "department": null,
                          "createdAt": "2026-11-01T12:00:00Z"
                        }
                      ]
                    }
                    """));
            }
        }
        legacyZipMs.Position = 0;

        var legacyRestoreResult = await restorer.RestoreFromArchiveAsync(legacyZipMs, replaceExisting: true);
        legacyRestoreResult.Success.Should().BeTrue();

        await using (var targetDbAfterLegacy = _targetDbFactory.CreateDbContext())
        {
            var legacyItems = targetDbAfterLegacy.ShoppingListItems.ToList();
            legacyItems.Should().ContainSingle();
            legacyItems[0].Name.Should().Be("smör");
            legacyItems[0].Quantity.Should().Be(500m);
            legacyItems[0].Comment.Should().Be("normalsaltat");
        }
    }

    [Fact]
    public async Task RestoreFromArchiveAsync_WhenSuccessful_ShouldPreserveDeletedItemHistoryAndOrderingVersion_AndIncrementSourceRestoreGeneration()
    {
        var sourceShopping = new ShoppingListService(_sourceDbFactory, new ShoppingListAggregator(new ServingCalculator()), new SwedishIngredientParser());
        await sourceShopping.AddManualItemAsync("2 dl mjölk");

        var exporter = CreateBackupService(_sourceDbFactory, "source");
        var zipBytes = await exporter.CreateBackupArchiveAsync();

        var targetNotifier = new ShoppingListNotifier();
        targetNotifier.RecordDeletedItem(42);
        targetNotifier.RecordDeletedItem(99);
        var initialOrderingVersion = targetNotifier.OrderingVersion;
        var initialVersion = targetNotifier.Version;
        var initialSourceGen = targetNotifier.SourceRestoreGeneration;

        var restorer = CreateBackupService(_targetDbFactory, "target", shoppingListNotifier: targetNotifier);
        using var zipStream = new MemoryStream(zipBytes);
        var result = await restorer.RestoreFromArchiveAsync(zipStream, replaceExisting: true);

        result.Success.Should().BeTrue();
        targetNotifier.WasItemDeleted(42).Should().BeTrue();
        targetNotifier.WasItemDeleted(99).Should().BeTrue();
        targetNotifier.OrderingVersion.Should().Be(initialOrderingVersion);
        targetNotifier.Version.Should().Be(initialVersion);
        targetNotifier.SourceRestoreGeneration.Should().Be(initialSourceGen + 1);
    }

    [Fact]
    public async Task RestoreFromArchiveAsync_WhenCommitFails_ShouldPreserveDeletedItemHistoryAndOrderingVersion()
    {
        var sourceShopping = new ShoppingListService(_sourceDbFactory, new ShoppingListAggregator(new ServingCalculator()), new SwedishIngredientParser());
        await sourceShopping.AddManualItemAsync("2 dl mjölk");

        var exporter = CreateBackupService(_sourceDbFactory, "source");
        var zipBytes = await exporter.CreateBackupArchiveAsync();

        var targetNotifier = new ShoppingListNotifier();
        targetNotifier.RecordDeletedItem(42);
        targetNotifier.RecordDeletedItem(99);
        var initialOrderingVersion = targetNotifier.OrderingVersion;
        var initialVersion = targetNotifier.Version;
        var initialSourceGen = targetNotifier.SourceRestoreGeneration;

        var restorer = CreateBackupService(_targetDbFactory, "target", shoppingListNotifier: targetNotifier);
        restorer.BeforeCommitTestHook = () => throw new InvalidOperationException("Simulated commit failure");

        using var zipStream = new MemoryStream(zipBytes);
        var result = await restorer.RestoreFromArchiveAsync(zipStream, replaceExisting: true);

        result.Success.Should().BeFalse();
        targetNotifier.WasItemDeleted(42).Should().BeTrue();
        targetNotifier.WasItemDeleted(99).Should().BeTrue();
        targetNotifier.OrderingVersion.Should().Be(initialOrderingVersion);
        targetNotifier.Version.Should().Be(initialVersion);
        targetNotifier.SourceRestoreGeneration.Should().Be(initialSourceGen);
    }

    [Fact]
    public async Task ExportAndRestore_WithCalendarEventsAndExceptions_ShouldRoundTripAndNotifyCalendarNotifier()
    {
        var sourceMemberService = new FamilyMemberService(_sourceDbFactory);
        var anna = await sourceMemberService.CreateAsync("Anna");
        var erik = await sourceMemberService.CreateAsync("Erik");
        var mikael = await sourceMemberService.CreateAsync("Mikael");

        var sourceCalNotifier = new CalendarNotifier();
        var sourceCalService = new CalendarService(_sourceDbFactory, sourceCalNotifier, NullLogger<CalendarService>.Instance);

        var oneTime = await sourceCalService.CreateEventAsync(new CalendarEventInput
        {
            Title = "Tandläkare",
            StartDate = new DateOnly(2026, 11, 18),
            IsAllDay = false,
            StartTime = new TimeOnly(10, 0),
            EndTime = new TimeOnly(11, 0),
            Location = "Folktandvården",
            ParticipantMemberIds = [anna.Id],
            ReminderMinutesBefore = CalendarReminderOptions.Hour1
        });

        var series = await sourceCalService.CreateEventAsync(new CalendarEventInput
        {
            Title = "Fotboll",
            StartDate = new DateOnly(2026, 11, 9),
            IsAllDay = false,
            StartTime = new TimeOnly(18, 0),
            ParticipantMemberIds = [erik.Id],
            ReminderMinutesBefore = CalendarReminderOptions.Minutes30,
            RecurrenceIntervalWeeks = 1,
            RecurrenceDaysOfWeekMask = IsoWeekdayMask.Monday
        });

        await sourceCalService.DeleteSingleOccurrenceAsync(series.Id, new DateOnly(2026, 11, 16));
        await sourceCalService.UpdateSingleOccurrenceAsync(
            series.Id,
            new DateOnly(2026, 11, 23),
            new CalendarOccurrenceOverrideInput
            {
                Title = "Match",
                Date = new DateOnly(2026, 11, 24),
                IsAllDay = false,
                StartTime = new TimeOnly(17, 30),
                ParticipantMemberIds = [erik.Id, mikael.Id],
                ReminderMinutesBefore = null
            });

        var exporter = CreateBackupService(_sourceDbFactory, "source");
        var zipBytes = await exporter.CreateBackupArchiveAsync();

        var targetCalNotifier = new CalendarNotifier();
        long? notifiedVersion = null;
        targetCalNotifier.OnChanged += v => notifiedVersion = v;

        var restorer = CreateBackupService(_targetDbFactory, "target", calendarNotifier: targetCalNotifier);
        using var zipStream = new MemoryStream(zipBytes);
        var result = await restorer.RestoreFromArchiveAsync(zipStream, replaceExisting: true);

        result.Success.Should().BeTrue();
        result.RestoredCalendarEvents.Should().Be(2);
        notifiedVersion.Should().Be(1);

        var targetCalService = new CalendarService(_targetDbFactory, targetCalNotifier, NullLogger<CalendarService>.Instance);
        var occurrences = await targetCalService.GetOccurrencesAsync(new DateOnly(2026, 11, 9), new DateOnly(2026, 11, 30));

        occurrences.Select(o => (o.Date, o.Title)).Should().Equal(
            (new DateOnly(2026, 11, 9), "Fotboll"),
            (new DateOnly(2026, 11, 18), "Tandläkare"),
            (new DateOnly(2026, 11, 24), "Match"),
            (new DateOnly(2026, 11, 30), "Fotboll"));

        occurrences.Single(o => o.Title == "Tandläkare").CalendarEventId.Should().BeGreaterThan(0);
        occurrences.Single(o => o.Title == "Tandläkare").FamilyMembers.Should().Equal("Anna");
        occurrences.Single(o => o.Title == "Match").ReminderMinutesBefore.Should().BeNull();
        occurrences.Single(o => o.Title == "Match").FamilyMembers.Should().Equal("Erik", "Mikael");
        occurrences.First(o => o.Title == "Fotboll").FamilyMembers.Should().Equal("Erik");
    }

    [Fact]
    public async Task RestoreFromArchive_WithUnresolvedCalendarParticipantName_ShouldRollbackAndFail()
    {
        var targetCalService = new CalendarService(_targetDbFactory, new CalendarNotifier(), NullLogger<CalendarService>.Instance);
        await targetCalService.CreateEventAsync(new CalendarEventInput
        {
            Title = "Befintlig händelse",
            StartDate = new DateOnly(2026, 11, 10),
            IsAllDay = true
        });

        using var ms = new MemoryStream();
        using (var archive = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
        {
            var manifestEntry = archive.CreateEntry("manifest.json");
            await using (var mw = new StreamWriter(manifestEntry.Open()))
            {
                await mw.WriteAsync("""{"formatVersion":1,"application":"Phew","calendarEventCount":1,"familyMemberCount":1}""");
            }

            var dataEntry = archive.CreateEntry("data.json");
            await using (var dw = new StreamWriter(dataEntry.Open()))
            {
                await dw.WriteAsync("""
                    {
                      "categories": [],
                      "recipes": [],
                      "shoppingListItems": [],
                      "weeklyMenus": [],
                      "familyMembers": [
                        { "name": "Anna", "isActive": true, "sortOrder": 1 }
                      ],
                      "calendarEvents": [
                        {
                          "title": "Trasig händelse",
                          "startDate": "2026-11-12",
                          "isAllDay": true,
                          "participantNames": ["OkändPerson"]
                        }
                      ]
                    }
                    """);
            }
        }
        ms.Position = 0;

        var restorer = CreateBackupService(_targetDbFactory, "target");
        var result = await restorer.RestoreFromArchiveAsync(ms, replaceExisting: true);

        result.Success.Should().BeFalse();
        result.ErrorMessage.Should().Contain("OkändPerson");

        // Rollback must preserve existing target event
        var remaining = await targetCalService.GetWeekOccurrencesAsync(new DateOnly(2026, 11, 10));
        remaining.Should().ContainSingle(o => o.Title == "Befintlig händelse");
    }

    [Fact]
    public async Task RestoreFromArchive_LegacyBackupWithoutParticipantNames_ShouldRestoreCleanly()
    {
        using var ms = new MemoryStream();
        using (var archive = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
        {
            var manifestEntry = archive.CreateEntry("manifest.json");
            await using (var mw = new StreamWriter(manifestEntry.Open()))
            {
                await mw.WriteAsync("""{"formatVersion":1,"application":"Phew","calendarEventCount":1}""");
            }

            var dataEntry = archive.CreateEntry("data.json");
            await using (var dw = new StreamWriter(dataEntry.Open()))
            {
                await dw.WriteAsync("""
                    {
                      "categories": [],
                      "recipes": [],
                      "shoppingListItems": [],
                      "weeklyMenus": [],
                      "calendarEvents": [
                        {
                          "title": "Äldre händelse",
                          "startDate": "2026-11-12",
                          "isAllDay": true
                        }
                      ]
                    }
                    """);
            }
        }
        ms.Position = 0;

        var restorer = CreateBackupService(_targetDbFactory, "target");
        var result = await restorer.RestoreFromArchiveAsync(ms, replaceExisting: true);

        result.Success.Should().BeTrue();
        result.RestoredCalendarEvents.Should().Be(1);

        var targetCalService = new CalendarService(_targetDbFactory, new CalendarNotifier(), NullLogger<CalendarService>.Instance);
        var restored = await targetCalService.GetWeekOccurrencesAsync(new DateOnly(2026, 11, 12));
        restored.Should().ContainSingle(o => o.Title == "Äldre händelse" && o.FamilyMembers.Count == 0);
    }

    [Fact]
    public async Task RestoreFromArchiveAsync_LegacyBackupWithoutCalendarEvents_ShouldRestoreCleanly()
    {
        using var ms = new MemoryStream();
        using (var archive = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
        {
            var manifestEntry = archive.CreateEntry("manifest.json");
            await using (var s = manifestEntry.Open())
            {
                await s.WriteAsync("""
                    {
                      "formatVersion": 1,
                      "application": "Phew",
                      "exportedAtUtc": "2026-10-01T12:00:00Z",
                      "categoryCount": 1,
                      "recipeCount": 0,
                      "shoppingListItemCount": 0,
                      "imageCount": 0
                    }
                    """u8.ToArray());
            }

            var dataEntry = archive.CreateEntry("data.json");
            await using (var s = dataEntry.Open())
            {
                await s.WriteAsync("""
                    {
                      "categories": [{ "name": "Vardagsmat", "colorHex": "#e07a5f" }],
                      "recipes": [],
                      "shoppingListItems": []
                    }
                    """u8.ToArray());
            }
        }
        ms.Position = 0;

        var targetCalService = new CalendarService(_targetDbFactory, new CalendarNotifier(), NullLogger<CalendarService>.Instance);
        await targetCalService.CreateEventAsync(new CalendarEventInput
        {
            Title = "Gammal händelse",
            StartDate = new DateOnly(2026, 11, 10),
            IsAllDay = true
        });

        var restorer = CreateBackupService(_targetDbFactory, "target");
        var result = await restorer.RestoreFromArchiveAsync(ms, replaceExisting: true);

        result.Success.Should().BeTrue();
        result.RestoredCategories.Should().Be(1);
        result.RestoredWeeklyMenus.Should().Be(0);
        result.RestoredCalendarEvents.Should().Be(0);

        var remaining = await targetCalService.GetOccurrencesAsync(new DateOnly(2026, 11, 1), new DateOnly(2026, 11, 30));
        remaining.Should().BeEmpty();
    }

    [Fact]
    public async Task RestoreFromArchiveAsync_WhenCommitFails_ShouldRollbackCalendarEventsAndNotNotify()
    {
        var sourceCalService = new CalendarService(_sourceDbFactory, new CalendarNotifier(), NullLogger<CalendarService>.Instance);
        await sourceCalService.CreateEventAsync(new CalendarEventInput
        {
            Title = "Ny händelse från backup",
            StartDate = new DateOnly(2026, 11, 20),
            IsAllDay = true
        });

        var exporter = CreateBackupService(_sourceDbFactory, "source");
        var zipBytes = await exporter.CreateBackupArchiveAsync();

        var targetCalNotifier = new CalendarNotifier();
        var targetCalService = new CalendarService(_targetDbFactory, targetCalNotifier, NullLogger<CalendarService>.Instance);
        await targetCalService.CreateEventAsync(new CalendarEventInput
        {
            Title = "Befintlig händelse",
            StartDate = new DateOnly(2026, 11, 10),
            IsAllDay = true
        });

        var versionBefore = targetCalNotifier.Version;
        var restorer = CreateBackupService(_targetDbFactory, "target", calendarNotifier: targetCalNotifier);
        restorer.BeforeCommitTestHook = () => throw new InvalidOperationException("Simulated commit failure");

        using var zipStream = new MemoryStream(zipBytes);
        var result = await restorer.RestoreFromArchiveAsync(zipStream, replaceExisting: true);

        result.Success.Should().BeFalse();
        targetCalNotifier.Version.Should().Be(versionBefore);

        var targetEvents = await targetCalService.GetOccurrencesAsync(new DateOnly(2026, 11, 1), new DateOnly(2026, 11, 30));
        targetEvents.Should().ContainSingle(o => o.Title == "Befintlig händelse");
    }

    [Fact]
    public async Task ExportAndRestore_RoundTrip_ShouldRestoreTodoListsAndTasksIncludingArchivedAndNotify()
    {
        var sourceTodoService = new TodoService(_sourceDbFactory);
        var activeList = await sourceTodoService.CreateListAsync("Helgfix");
        var t1 = await sourceTodoService.AddItemAsync(activeList.Id, "Klippa gräset", "Framsidan också");
        await sourceTodoService.AddItemAsync(activeList.Id, "Panta burkar");
        await sourceTodoService.SetItemCompletedAsync(t1.Id, true);

        var archivedList = await sourceTodoService.CreateListAsync("Sommarstugan");
        await sourceTodoService.AddItemAsync(archivedList.Id, "Stäng av vattnet");
        await sourceTodoService.ArchiveListAsync(archivedList.Id);

        var exporter = CreateBackupService(_sourceDbFactory, "source");
        var zipBytes = await exporter.CreateBackupArchiveAsync();

        var targetTodoNotifier = new TodoNotifier();
        var versionBefore = targetTodoNotifier.Version;
        var restorer = CreateBackupService(_targetDbFactory, "target", todoNotifier: targetTodoNotifier);

        using var zipStream = new MemoryStream(zipBytes);
        var result = await restorer.RestoreFromArchiveAsync(zipStream, replaceExisting: true);

        result.Success.Should().BeTrue();
        result.RestoredTodoLists.Should().Be(2);
        result.RestoredTodoItems.Should().Be(3);
        targetTodoNotifier.Version.Should().BeGreaterThan(versionBefore);

        var targetTodoService = new TodoService(_targetDbFactory, targetTodoNotifier);
        var restoredLists = await targetTodoService.GetAllListsAsync(includeArchived: true);
        restoredLists.Should().HaveCount(2);

        var restoredActive = restoredLists.Single(l => !l.IsArchived);
        restoredActive.Name.Should().Be("Helgfix");
        restoredActive.Items.Should().HaveCount(2);
        restoredActive.Items.Should().ContainSingle(i => i.Title == "Klippa gräset" && i.IsCompleted && i.Notes == "Framsidan också");
        restoredActive.Items.Should().ContainSingle(i => i.Title == "Panta burkar" && !i.IsCompleted);

        var restoredArchived = restoredLists.Single(l => l.IsArchived);
        restoredArchived.Name.Should().Be("Sommarstugan");
        restoredArchived.ArchivedAt.Should().NotBeNull();
        restoredArchived.Items.Should().ContainSingle(i => i.Title == "Stäng av vattnet");
    }

    [Fact]
    public async Task RestoreFromLegacyBackupWithoutTodoLists_ShouldClearExistingTodoData()
    {
        // Create a legacy-style ZIP without todoLists in data.json
        using var legacyStream = new MemoryStream();
        using (var archive = new ZipArchive(legacyStream, ZipArchiveMode.Create, leaveOpen: true))
        {
            var manifestEntry = archive.CreateEntry("manifest.json");
            await using (var mw = new StreamWriter(manifestEntry.Open(), Encoding.UTF8))
            {
                await mw.WriteAsync("""{"formatVersion":1,"application":"Phew","categoryCount":0,"recipeCount":0}""");
            }

            var dataEntry = archive.CreateEntry("data.json");
            await using (var dw = new StreamWriter(dataEntry.Open(), Encoding.UTF8))
            {
                await dw.WriteAsync("""{"categories":[],"recipes":[],"shoppingListItems":[],"weeklyMenus":[]}""");
            }
        }
        legacyStream.Position = 0;

        var targetTodoNotifier = new TodoNotifier();
        var targetTodoService = new TodoService(_targetDbFactory, targetTodoNotifier);
        var existingList = await targetTodoService.CreateListAsync("Befintlig lista");
        await targetTodoService.AddItemAsync(existingList.Id, "Befintlig uppgift");

        var restorer = CreateBackupService(_targetDbFactory, "target", todoNotifier: targetTodoNotifier);
        var result = await restorer.RestoreFromArchiveAsync(legacyStream, replaceExisting: true);

        result.Success.Should().BeTrue();
        result.RestoredTodoLists.Should().Be(0);
        result.RestoredTodoItems.Should().Be(0);

        var remainingLists = await targetTodoService.GetAllListsAsync(includeArchived: true);
        remainingLists.Should().BeEmpty();
    }

    [Fact]
    public async Task ExportAndRestore_FamilyMembers_ShouldPreserveActiveInactiveStateOrderingAndNotifyAfterCommit()
    {
        var sourceService = new FamilyMemberService(_sourceDbFactory);
        var anna = await sourceService.CreateAsync("Anna");
        var erik = await sourceService.CreateAsync("Erik");
        var ebba = await sourceService.CreateAsync("Ebba");
        await sourceService.MoveAsync(ebba.Id, -1); // Active order: Anna, Ebba, Erik
        await sourceService.DeactivateAsync(erik.Id);

        var exporter = CreateBackupService(_sourceDbFactory, "source");
        var zipBytes = await exporter.CreateBackupArchiveAsync();

        var targetNotifier = new FamilyMemberNotifier();
        var notifyCount = 0;
        targetNotifier.OnChanged += _ => notifyCount++;

        var restorer = CreateBackupService(_targetDbFactory, "target", familyMemberNotifier: targetNotifier);
        using var zipStream = new MemoryStream(zipBytes);
        var result = await restorer.RestoreFromArchiveAsync(zipStream, replaceExisting: true);

        result.Success.Should().BeTrue();
        result.RestoredFamilyMembers.Should().Be(3);
        notifyCount.Should().Be(1);

        var targetService = new FamilyMemberService(_targetDbFactory, targetNotifier);
        var restored = await targetService.GetAllAsync(includeInactive: true);
        restored.Should().HaveCount(3);
        restored.Where(m => m.IsActive).Select(m => m.Name).Should().Equal("Anna", "Ebba");
        restored.Where(m => !m.IsActive).Select(m => m.Name).Should().Equal("Erik");
    }

    [Fact]
    public async Task RestoreFromLegacyBackupWithoutFamilyMembers_ShouldClearExistingFamilyMembers()
    {
        using var legacyStream = new MemoryStream();
        using (var archive = new ZipArchive(legacyStream, ZipArchiveMode.Create, leaveOpen: true))
        {
            var manifestEntry = archive.CreateEntry("manifest.json");
            await using (var mw = new StreamWriter(manifestEntry.Open(), Encoding.UTF8))
            {
                await mw.WriteAsync("""{"formatVersion":1,"application":"Phew","categoryCount":0,"recipeCount":0}""");
            }

            var dataEntry = archive.CreateEntry("data.json");
            await using (var dw = new StreamWriter(dataEntry.Open(), Encoding.UTF8))
            {
                await dw.WriteAsync("""{"categories":[],"recipes":[],"shoppingListItems":[],"weeklyMenus":[]}""");
            }
        }
        legacyStream.Position = 0;

        var targetNotifier = new FamilyMemberNotifier();
        var targetService = new FamilyMemberService(_targetDbFactory, targetNotifier);
        await targetService.CreateAsync("Befintlig");

        var notifyCount = 0;
        targetNotifier.OnChanged += _ => notifyCount++;

        var restorer = CreateBackupService(_targetDbFactory, "target", familyMemberNotifier: targetNotifier);
        var result = await restorer.RestoreFromArchiveAsync(legacyStream, replaceExisting: true);

        result.Success.Should().BeTrue();
        result.RestoredFamilyMembers.Should().Be(0);
        notifyCount.Should().Be(1);

        var remaining = await targetService.GetAllAsync(includeInactive: true);
        remaining.Should().BeEmpty();
    }

    [Fact]
    public async Task RestoreFromArchive_WithDuplicateCaseInsensitiveFamilyMembers_ShouldRollbackAndNotNotify()
    {
        using var badStream = new MemoryStream();
        using (var archive = new ZipArchive(badStream, ZipArchiveMode.Create, leaveOpen: true))
        {
            var manifestEntry = archive.CreateEntry("manifest.json");
            await using (var mw = new StreamWriter(manifestEntry.Open(), Encoding.UTF8))
            {
                await mw.WriteAsync("""{"formatVersion":1,"application":"Phew","familyMemberCount":2}""");
            }

            var dataEntry = archive.CreateEntry("data.json");
            await using (var dw = new StreamWriter(dataEntry.Open(), Encoding.UTF8))
            {
                await dw.WriteAsync("""
                    {
                      "categories": [],
                      "recipes": [],
                      "shoppingListItems": [],
                      "weeklyMenus": [],
                      "familyMembers": [
                        { "name": "Ebba", "isActive": true, "sortOrder": 1 },
                        { "name": "ebba", "isActive": false, "sortOrder": 2 }
                      ]
                    }
                    """);
            }
        }
        badStream.Position = 0;

        var targetNotifier = new FamilyMemberNotifier();
        var targetService = new FamilyMemberService(_targetDbFactory, targetNotifier);
        await targetService.CreateAsync("Original");

        var notifyCount = 0;
        targetNotifier.OnChanged += _ => notifyCount++;

        var restorer = CreateBackupService(_targetDbFactory, "target", familyMemberNotifier: targetNotifier);
        var result = await restorer.RestoreFromArchiveAsync(badStream, replaceExisting: true);

        result.Success.Should().BeFalse();
        result.ErrorMessage.Should().Contain("duplicerad");
        notifyCount.Should().Be(0);

        var existing = await targetService.GetAllAsync(includeInactive: true);
        existing.Should().ContainSingle(m => m.Name == "Original");
    }

    [Fact]
    public async Task ExportAndRestore_AfterPermanentFamilyMemberDeletion_ShouldExcludeDeletedMembers()
    {
        var sourceService = new FamilyMemberService(_sourceDbFactory);
        var anna = await sourceService.CreateAsync("Anna");
        var erik = await sourceService.CreateAsync("Erik");
        var ebba = await sourceService.CreateAsync("Ebba");
        await sourceService.DeactivateAsync(ebba.Id);

        await sourceService.DeleteAsync(erik.Id);
        await sourceService.DeleteAsync(ebba.Id);

        var exporter = CreateBackupService(_sourceDbFactory, "source");
        var zipBytes = await exporter.CreateBackupArchiveAsync();

        var restorer = CreateBackupService(_targetDbFactory, "target");
        using var zipStream = new MemoryStream(zipBytes);
        var result = await restorer.RestoreFromArchiveAsync(zipStream, replaceExisting: true);

        result.Success.Should().BeTrue();
        result.RestoredFamilyMembers.Should().Be(1);

        var targetService = new FamilyMemberService(_targetDbFactory);
        var restored = await targetService.GetAllAsync(includeInactive: true);
        restored.Should().ContainSingle(m => m.Name == "Anna" && m.IsActive);
    }

    [Fact]
    public async Task ExportAndRestore_WithRecipeRatings_ShouldRemapIdsReliably()
    {
        var sourceMemberService = new FamilyMemberService(_sourceDbFactory);
        var sourceRecipeService = new RecipeService(_sourceDbFactory, new MockImageStorageService(), NullLogger<RecipeService>.Instance);
        var sourceRatingService = new RecipeRatingService(_sourceDbFactory);

        // Create extra records so source IDs differ from target IDs
        var deletedMember = await sourceMemberService.CreateAsync("Temp");
        await sourceMemberService.DeleteAsync(deletedMember.Id);
        var anna = await sourceMemberService.CreateAsync("Anna");
        var erik = await sourceMemberService.CreateAsync("Erik");

        var deletedRecipe = await sourceRecipeService.CreateRecipeAsync(new Recipe { Title = "TempRecept", Servings = 4 });
        await sourceRecipeService.DeleteRecipeAsync(deletedRecipe.Id);
        var pasta = await sourceRecipeService.CreateRecipeAsync(new Recipe { Title = "Pasta", Servings = 4 });

        await sourceRatingService.SetRatingAsync(pasta.Id, anna.Id, 5);
        await sourceRatingService.SetRatingAsync(pasta.Id, erik.Id, 3);

        var exporter = CreateBackupService(_sourceDbFactory, "source");
        var zipBytes = await exporter.CreateBackupArchiveAsync();

        var restorer = CreateBackupService(_targetDbFactory, "target");
        using var zipStream = new MemoryStream(zipBytes);
        var result = await restorer.RestoreFromArchiveAsync(zipStream, replaceExisting: true);

        result.Success.Should().BeTrue();
        result.RestoredRecipes.Should().Be(1);
        result.RestoredFamilyMembers.Should().Be(2);

        await using var targetDb = _targetDbFactory.CreateDbContext();
        var restoredPasta = await targetDb.Recipes.SingleAsync(r => r.Title == "Pasta");
        var restoredRatings = await targetDb.RecipeRatings
            .Include(r => r.FamilyMember)
            .Where(r => r.RecipeId == restoredPasta.Id)
            .ToListAsync();

        restoredRatings.Should().HaveCount(2);
        restoredRatings.Single(r => r.FamilyMember.Name == "Anna").Stars.Should().Be(5);
        restoredRatings.Single(r => r.FamilyMember.Name == "Erik").Stars.Should().Be(3);
    }

    [Fact]
    public async Task Restore_LegacyBackupWithoutRecipeRatings_ShouldSucceedWithZeroRatings()
    {
        using var ms = new MemoryStream();
        using (var archive = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
        {
            var manifestEntry = archive.CreateEntry("manifest.json");
            await using (var s = manifestEntry.Open())
            await using (var w = new StreamWriter(s))
            {
                await w.WriteAsync("""{"formatVersion":1,"application":"Phew","recipeCount":1,"familyMemberCount":1}""");
            }

            var dataEntry = archive.CreateEntry("data.json");
            await using (var s = dataEntry.Open())
            await using (var w = new StreamWriter(s))
            {
                await w.WriteAsync("""
                {
                  "categories": [],
                  "recipes": [{"title":"LegacyPasta","servings":4,"servingsUnit":"portioner","ingredients":[],"instructions":[],"categoryNames":[]}],
                  "shoppingListItems": [],
                  "weeklyMenus": [],
                  "familyMembers": [{"name":"Anna","isActive":true,"sortOrder":1}]
                }
                """);
            }
        }

        ms.Position = 0;
        var restorer = CreateBackupService(_targetDbFactory, "target");
        var result = await restorer.RestoreFromArchiveAsync(ms, replaceExisting: true);

        result.Success.Should().BeTrue();
        result.RestoredRecipes.Should().Be(1);
        result.RestoredFamilyMembers.Should().Be(1);

        await using var targetDb = _targetDbFactory.CreateDbContext();
        (await targetDb.RecipeRatings.CountAsync()).Should().Be(0);
    }

    [Fact]
    public async Task Restore_BackupWithUnresolvedRecipeRating_ShouldFailAndNotSilentlyDiscard()
    {
        using var ms = new MemoryStream();
        using (var archive = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
        {
            var manifestEntry = archive.CreateEntry("manifest.json");
            await using (var s = manifestEntry.Open())
            await using (var w = new StreamWriter(s))
            {
                await w.WriteAsync("""{"formatVersion":1,"application":"Phew","recipeCount":1,"familyMemberCount":1}""");
            }

            var dataEntry = archive.CreateEntry("data.json");
            await using (var s = dataEntry.Open())
            await using (var w = new StreamWriter(s))
            {
                await w.WriteAsync("""
                {
                  "categories": [],
                  "recipes": [{"id":10,"title":"Pasta","servings":4,"servingsUnit":"portioner","ingredients":[],"instructions":[],"categoryNames":[]}],
                  "shoppingListItems": [],
                  "weeklyMenus": [],
                  "familyMembers": [{"id":5,"name":"Anna","isActive":true,"sortOrder":1}],
                  "recipeRatings": [{"recipeId":999,"familyMemberId":5,"stars":4}]
                }
                """);
            }
        }

        ms.Position = 0;
        var restorer = CreateBackupService(_targetDbFactory, "target");
        var result = await restorer.RestoreFromArchiveAsync(ms, replaceExisting: true);

        result.Success.Should().BeFalse();
        result.ErrorMessage.Should().Contain("receptbetyg");
    }

    [Fact]
    public async Task Export_ShouldEmitCanonicalPhewApplicationAndFormatVersion1()
    {
        var exporter = CreateBackupService(_sourceDbFactory, "source");
        var zipBytes = await exporter.CreateBackupArchiveAsync();

        using var ms = new MemoryStream(zipBytes);
        using var archive = new ZipArchive(ms, ZipArchiveMode.Read);
        var manifestEntry = archive.GetEntry("manifest.json");
        manifestEntry.Should().NotBeNull();

        using var reader = new StreamReader(manifestEntry!.Open(), Encoding.UTF8);
        var json = await reader.ReadToEndAsync();
        using var doc = System.Text.Json.JsonDocument.Parse(json);

        doc.RootElement.GetProperty("formatVersion").GetInt32().Should().Be(1);
        doc.RootElement.GetProperty("application").GetString().Should().Be("Phew");
    }

    [Theory]
    [InlineData("Receptbanken")]
    [InlineData("OtherApp")]
    [InlineData("")]
    public async Task Restore_WithNonPhewManifestApplication_ShouldRejectArchive(string applicationName)
    {
        using var ms = new MemoryStream();
        using (var archive = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
        {
            var manifestEntry = archive.CreateEntry("manifest.json");
            await using (var s = manifestEntry.Open())
            await using (var w = new StreamWriter(s, Encoding.UTF8))
            {
                await w.WriteAsync($$"""{"formatVersion":1,"application":"{{applicationName}}"}""");
            }

            var dataEntry = archive.CreateEntry("data.json");
            await using (var s = dataEntry.Open())
            await using (var w = new StreamWriter(s, Encoding.UTF8))
            {
                await w.WriteAsync("""{"categories":[],"recipes":[],"shoppingListItems":[],"weeklyMenus":[]}""");
            }
        }

        ms.Position = 0;
        var restorer = CreateBackupService(_targetDbFactory, "target");
        var result = await restorer.RestoreFromArchiveAsync(ms, replaceExisting: true);

        result.Success.Should().BeFalse();
        result.ErrorMessage.Should().Contain("Ogiltigt format");
    }

    [Theory]
    [InlineData("empty_list_name")]
    [InlineData("oversized_list_name")]
    [InlineData("empty_task_title")]
    [InlineData("oversized_task_title")]
    [InlineData("oversized_task_notes")]
    public async Task Restore_WithInvalidTodoData_ShouldRejectRollbackAndNotNotify(string scenario)
    {
        var targetTodoNotifier = new TodoNotifier();
        var targetTodoService = new TodoService(_targetDbFactory, targetTodoNotifier);
        var existingList = await targetTodoService.CreateListAsync("Befintlig lista");
        await targetTodoService.AddItemAsync(existingList.Id, "Befintlig uppgift", "Befintlig notis");

        var versionBefore = targetTodoNotifier.Version;
        var restoreGenBefore = targetTodoNotifier.RestoreGeneration;
        var notifications = 0;
        targetTodoNotifier.OnChanged += _ => notifications++;

        var oversizedListName = new string('L', TodoList.MaxNameLength + 1);
        var oversizedTaskTitle = new string('T', TodoItem.MaxTitleLength + 1);
        var oversizedTaskNotes = new string('N', TodoItem.MaxNotesLength + 1);

        var todoListsJson = scenario switch
        {
            "empty_list_name" => """[{ "name": "   ", "sortOrder": 1, "isArchived": false, "items": [] }]""",
            "oversized_list_name" => $$"""[{ "name": "{{oversizedListName}}", "sortOrder": 1, "isArchived": false, "items": [] }]""",
            "empty_task_title" => """
                [
                  {
                    "name": "Helgfix",
                    "sortOrder": 1,
                    "isArchived": false,
                    "items": [{ "title": "   ", "isCompleted": false, "sortOrder": 1 }]
                  }
                ]
                """,
            "oversized_task_title" => $$"""
                [
                  {
                    "name": "Helgfix",
                    "sortOrder": 1,
                    "isArchived": false,
                    "items": [{ "title": "{{oversizedTaskTitle}}", "isCompleted": false, "sortOrder": 1 }]
                  }
                ]
                """,
            "oversized_task_notes" => $$"""
                [
                  {
                    "name": "Helgfix",
                    "sortOrder": 1,
                    "isArchived": false,
                    "items": [{ "title": "Giltig titel", "notes": "{{oversizedTaskNotes}}", "isCompleted": false, "sortOrder": 1 }]
                  }
                ]
                """,
            _ => throw new ArgumentOutOfRangeException(nameof(scenario))
        };

        using var ms = new MemoryStream();
        using (var archive = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
        {
            var manifestEntry = archive.CreateEntry("manifest.json");
            await using (var s = manifestEntry.Open())
            await using (var w = new StreamWriter(s, Encoding.UTF8))
            {
                await w.WriteAsync("""{"formatVersion":1,"application":"Phew","todoListCount":1,"todoItemCount":1}""");
            }

            var dataEntry = archive.CreateEntry("data.json");
            await using (var s = dataEntry.Open())
            await using (var w = new StreamWriter(s, Encoding.UTF8))
            {
                await w.WriteAsync($$"""
                    {
                      "categories": [],
                      "recipes": [],
                      "shoppingListItems": [],
                      "weeklyMenus": [],
                      "todoLists": {{todoListsJson}}
                    }
                    """);
            }
        }

        ms.Position = 0;
        var restorer = CreateBackupService(_targetDbFactory, "target", todoNotifier: targetTodoNotifier);
        var result = await restorer.RestoreFromArchiveAsync(ms, replaceExisting: true);

        result.Success.Should().BeFalse();
        notifications.Should().Be(0);
        targetTodoNotifier.Version.Should().Be(versionBefore);
        targetTodoNotifier.RestoreGeneration.Should().Be(restoreGenBefore);

        var remainingLists = await targetTodoService.GetAllListsAsync(includeArchived: true);
        remainingLists.Should().ContainSingle(l => l.Name == "Befintlig lista");
        remainingLists[0].Items.Should().ContainSingle(i => i.Title == "Befintlig uppgift" && i.Notes == "Befintlig notis");
    }

    [Fact]
    public async Task Restore_WithNonDenseTodoSortOrders_ShouldNormalizeDeterministically_AndIncrementRestoreGeneration()
    {
        using var ms = new MemoryStream();
        using (var archive = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
        {
            var manifestEntry = archive.CreateEntry("manifest.json");
            await using (var s = manifestEntry.Open())
            await using (var w = new StreamWriter(s, Encoding.UTF8))
            {
                await w.WriteAsync("""{"formatVersion":1,"application":"Phew","todoListCount":3,"todoItemCount":3}""");
            }

            var dataEntry = archive.CreateEntry("data.json");
            await using (var s = dataEntry.Open())
            await using (var w = new StreamWriter(s, Encoding.UTF8))
            {
                await w.WriteAsync("""
                    {
                      "categories": [],
                      "recipes": [],
                      "shoppingListItems": [],
                      "weeklyMenus": [],
                      "todoLists": [
                        {
                          "name": "Lista Två",
                          "sortOrder": 10,
                          "isArchived": false,
                          "items": [
                            { "title": "Sista", "isCompleted": false, "sortOrder": 0 },
                            { "title": "Första", "isCompleted": false, "sortOrder": 5 },
                            { "title": "Andra", "isCompleted": true, "sortOrder": 5 }
                          ]
                        },
                        {
                          "name": "Arkiverad",
                          "sortOrder": 99,
                          "isArchived": true,
                          "items": []
                        },
                        {
                          "name": "Lista Ett",
                          "sortOrder": 2,
                          "isArchived": false,
                          "items": []
                        }
                      ]
                    }
                    """);
            }
        }

        ms.Position = 0;
        var targetTodoNotifier = new TodoNotifier();
        var restoreGenBefore = targetTodoNotifier.RestoreGeneration;
        var restorer = CreateBackupService(_targetDbFactory, "target", todoNotifier: targetTodoNotifier);
        var result = await restorer.RestoreFromArchiveAsync(ms, replaceExisting: true);

        result.Success.Should().BeTrue();
        targetTodoNotifier.RestoreGeneration.Should().Be(restoreGenBefore + 1);

        var targetTodoService = new TodoService(_targetDbFactory, targetTodoNotifier);
        var lists = await targetTodoService.GetAllListsAsync(includeArchived: true);

        var active = lists.Where(l => !l.IsArchived).ToList();
        active.Select(l => (l.Name, l.SortOrder)).Should().Equal(
            ("Lista Ett", 1),
            ("Lista Två", 2));

        var archived = lists.Single(l => l.IsArchived);
        archived.Name.Should().Be("Arkiverad");
        archived.SortOrder.Should().Be(0);

        active[1].Items.Select(i => (i.Title, i.SortOrder)).Should().Equal(
            ("Första", 1),
            ("Andra", 2),
            ("Sista", 3));
    }

    [Fact]
    public async Task ExportAndRestore_WithLegacyDuplicateListNames_ShouldPreserveAllListsTasksStatusAndOrdering()
    {
        var now = new DateTimeOffset(2026, 11, 20, 10, 0, 0, TimeSpan.Zero);
        await using (var db = _sourceDbFactory.CreateDbContext())
        {
            var l1 = new TodoList
            {
                Name = "Helgfix",
                SortOrder = 1,
                IsArchived = false,
                CreatedAt = now,
                UpdatedAt = now,
                Items = [new TodoItem { Title = "Uppgift A1", SortOrder = 1, CreatedAt = now, UpdatedAt = now }]
            };
            var l2 = new TodoList
            {
                Name = "helgfix",
                SortOrder = 2,
                IsArchived = false,
                CreatedAt = now.AddMinutes(1),
                UpdatedAt = now.AddMinutes(1),
                Items = [new TodoItem { Title = "Uppgift A2", SortOrder = 1, IsCompleted = true, CompletedAt = now, CreatedAt = now, UpdatedAt = now }]
            };
            var l3 = new TodoList
            {
                Name = "Återvinning",
                SortOrder = 3,
                IsArchived = false,
                CreatedAt = now.AddMinutes(2),
                UpdatedAt = now.AddMinutes(2),
                Items = [new TodoItem { Title = "Glas", SortOrder = 1, CreatedAt = now, UpdatedAt = now }]
            };
            var l4 = new TodoList
            {
                Name = "återvinning",
                SortOrder = 0,
                IsArchived = true,
                ArchivedAt = now.AddMinutes(3),
                CreatedAt = now.AddMinutes(2),
                UpdatedAt = now.AddMinutes(3),
                Items = [new TodoItem { Title = "Papp", SortOrder = 1, CreatedAt = now, UpdatedAt = now }]
            };
            var l5 = new TodoList
            {
                Name = "Arkiv",
                SortOrder = 0,
                IsArchived = true,
                ArchivedAt = now.AddMinutes(4),
                CreatedAt = now.AddMinutes(3),
                UpdatedAt = now.AddMinutes(4),
                Items = [new TodoItem { Title = "Arkiv 1", SortOrder = 1, CreatedAt = now, UpdatedAt = now }]
            };
            var l6 = new TodoList
            {
                Name = "arkiv",
                SortOrder = 0,
                IsArchived = true,
                ArchivedAt = now.AddMinutes(5),
                CreatedAt = now.AddMinutes(4),
                UpdatedAt = now.AddMinutes(5),
                Items = [new TodoItem { Title = "Arkiv 2", SortOrder = 1, CreatedAt = now, UpdatedAt = now }]
            };
            db.TodoLists.AddRange(l1, l2, l3, l4, l5, l6);
            await db.SaveChangesAsync();
        }

        var exporter = CreateBackupService(_sourceDbFactory, "source");
        var zipBytes = await exporter.CreateBackupArchiveAsync();

        var targetTodoNotifier = new TodoNotifier();
        var restorer = CreateBackupService(_targetDbFactory, "target", todoNotifier: targetTodoNotifier);
        await using var ms = new MemoryStream(zipBytes);
        var result = await restorer.RestoreFromArchiveAsync(ms, replaceExisting: true);

        result.Success.Should().BeTrue();
        result.RestoredTodoLists.Should().Be(6);
        result.RestoredTodoItems.Should().Be(6);

        var targetTodoService = new TodoService(_targetDbFactory, targetTodoNotifier);
        var restored = await targetTodoService.GetAllListsAsync(includeArchived: true);
        restored.Should().HaveCount(6);
        restored.Where(l => !l.IsArchived).Select(l => (l.Name, l.SortOrder, l.Items.Single().Title)).Should().Equal(
            ("Helgfix", 1, "Uppgift A1"),
            ("helgfix", 2, "Uppgift A2"),
            ("Återvinning", 3, "Glas"));
        restored.Where(l => l.IsArchived).Select(l => (l.Name, l.SortOrder, l.Items.Single().Title)).Should().BeEquivalentTo(new[]
        {
            ("återvinning", 0, "Papp"),
            ("Arkiv", 0, "Arkiv 1"),
            ("arkiv", 0, "Arkiv 2")
        });
    }

    [Fact]
    public async Task RestoreFromArchiveAsync_WhenCalendarAndTodoSubscribersThrowPostCommit_ShouldKeepCommittedDataIncrementGenerationAndNotifyHealthySubscribers()
    {
        var sourceTodoService = new TodoService(_sourceDbFactory, new TodoNotifier());
        var srcList = await sourceTodoService.CreateListAsync("Återställd lista");
        await sourceTodoService.AddItemAsync(srcList.Id, "Återställd uppgift");

        var exporter = CreateBackupService(_sourceDbFactory, "source");
        var zipBytes = await exporter.CreateBackupArchiveAsync();

        var targetTodoNotifier = new TodoNotifier();
        var targetCalendarNotifier = new CalendarNotifier();
        var targetTodoService = new TodoService(_targetDbFactory, targetTodoNotifier);
        await targetTodoService.CreateListAsync("Före återställning");

        var healthyCalendarNotified = false;
        var healthyTodoNotified = false;
        targetCalendarNotifier.OnChanged += _ => throw new InvalidOperationException("Simulated calendar subscriber failure");
        targetCalendarNotifier.OnChanged += _ => healthyCalendarNotified = true;
        targetTodoNotifier.OnChanged += _ => throw new InvalidOperationException("Simulated todo subscriber failure");
        targetTodoNotifier.OnChanged += _ => healthyTodoNotified = true;

        var restoreGenBefore = targetTodoNotifier.RestoreGeneration;
        var restorer = CreateBackupService(
            _targetDbFactory,
            "target",
            calendarNotifier: targetCalendarNotifier,
            todoNotifier: targetTodoNotifier);

        await using var ms = new MemoryStream(zipBytes);
        var result = await restorer.RestoreFromArchiveAsync(ms, replaceExisting: true);

        result.Success.Should().BeTrue();
        targetTodoNotifier.RestoreGeneration.Should().Be(restoreGenBefore + 1);
        healthyCalendarNotified.Should().BeTrue();
        healthyTodoNotified.Should().BeTrue();

        var lists = await targetTodoService.GetAllListsAsync();
        lists.Should().ContainSingle(l => l.Name == "Återställd lista");
        lists[0].Items.Should().ContainSingle(i => i.Title == "Återställd uppgift");
    }

    [Fact]
    public async Task ExportAndRestore_ShouldPreserveFamilyMemberColors_AndRelationships()
    {
        var memberService = new FamilyMemberService(_sourceDbFactory);
        var anna = await memberService.CreateAsync("Anna");
        var erik = await memberService.CreateAsync("Erik");
        await memberService.UpdateColorAsync(anna.Id, "turquoise");
        await memberService.UpdateColorAsync(erik.Id, "raspberry");

        await using (var sourceDb = _sourceDbFactory.CreateDbContext())
        {
            var recipe = new Recipe
            {
                Title = "Lasagne",
                Servings = 4,
                ServingsUnit = "portioner",
                CreatedAt = DateTimeOffset.UtcNow,
                UpdatedAt = DateTimeOffset.UtcNow
            };
            sourceDb.Recipes.Add(recipe);
            await sourceDb.SaveChangesAsync();

            sourceDb.RecipeRatings.Add(new RecipeRating
            {
                RecipeId = recipe.Id,
                FamilyMemberId = anna.Id,
                Stars = 5,
                CreatedAt = DateTimeOffset.UtcNow,
                UpdatedAt = DateTimeOffset.UtcNow
            });

            var calEvent = new CalendarEvent
            {
                Title = "Simning",
                StartDate = new DateOnly(2026, 12, 5),
                IsAllDay = true,
                CreatedAt = DateTimeOffset.UtcNow,
                UpdatedAt = DateTimeOffset.UtcNow,
                Participants = [new CalendarEventParticipant { FamilyMemberId = erik.Id }]
            };
            sourceDb.CalendarEvents.Add(calEvent);
            await sourceDb.SaveChangesAsync();
        }

        var exporter = CreateBackupService(_sourceDbFactory, "source");
        var zipBytes = await exporter.CreateBackupArchiveAsync();

        var restorer = CreateBackupService(_targetDbFactory, "target");
        await using var ms = new MemoryStream(zipBytes);
        var result = await restorer.RestoreFromArchiveAsync(ms, replaceExisting: true);

        result.Success.Should().BeTrue();

        await using var targetDb = _targetDbFactory.CreateDbContext();
        var restoredMembers = await targetDb.FamilyMembers.AsNoTracking().ToListAsync();
        restoredMembers.Single(m => m.Name == "Anna").ColorKey.Should().Be("turquoise");
        restoredMembers.Single(m => m.Name == "Erik").ColorKey.Should().Be("raspberry");

        var restoredRating = await targetDb.RecipeRatings.Include(r => r.FamilyMember).SingleAsync();
        restoredRating.FamilyMember.Name.Should().Be("Anna");
        restoredRating.Stars.Should().Be(5);

        var restoredParticipant = await targetDb.CalendarEventParticipants.Include(p => p.FamilyMember).SingleAsync();
        restoredParticipant.FamilyMember!.Name.Should().Be("Erik");
    }

    [Theory]
    [InlineData("#ff0000", "#ff0000", "dusty-blue")]
    [InlineData("#ff000g", "dusty-blue", "terracotta")]
    public async Task Restore_LegacyMixedAndUnknownColorKeys_ShouldAssignDeterministicValidColorsWithoutStealingExplicitOnes(
        string lisaColor, string expectedLisaColor, string expectedOlleColor)
    {
        using var ms = new MemoryStream();
        using (var archive = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
        {
            var manifestEntry = archive.CreateEntry("manifest.json");
            await using (var s = manifestEntry.Open())
            await using (var w = new StreamWriter(s))
            {
                await w.WriteAsync("""{"formatVersion":1,"application":"Phew","recipeCount":0,"familyMemberCount":4}""");
            }

            var dataEntry = archive.CreateEntry("data.json");
            await using (var s = dataEntry.Open())
            await using (var w = new StreamWriter(s))
            {
                await w.WriteAsync($$"""
                {
                  "categories": [],
                  "recipes": [],
                  "shoppingListItems": [],
                  "weeklyMenus": [],
                  "familyMembers": [
                    {"id":1,"name":"Anna","isActive":true,"sortOrder":1},
                    {"id":2,"name":"Erik","colorKey":"sage","isActive":true,"sortOrder":2},
                    {"id":3,"name":"Lisa","colorKey":"{{lisaColor}}","isActive":true,"sortOrder":3},
                    {"id":4,"name":"Olle","colorKey":"copper","isActive":true,"sortOrder":4}
                  ]
                }
                """);
            }
        }

        ms.Position = 0;
        var restorer = CreateBackupService(_targetDbFactory, "target");
        var result = await restorer.RestoreFromArchiveAsync(ms, replaceExisting: true);

        result.Success.Should().BeTrue();

        await using var targetDb = _targetDbFactory.CreateDbContext();
        var members = await targetDb.FamilyMembers.AsNoTracking().ToListAsync();

        // Reserve sage before assigning fallbacks. Only malformed hex consumes a fallback slot.
        members.Single(m => m.Name == "Erik").ColorKey.Should().Be("sage");
        members.Single(m => m.Name == "Anna").ColorKey.Should().Be("lavender");
        members.Single(m => m.Name == "Lisa").ColorKey.Should().Be(expectedLisaColor);
        members.Single(m => m.Name == "Olle").ColorKey.Should().Be(expectedOlleColor);
        members.All(m => FamilyMemberColorPalette.IsValidKey(m.ColorKey)).Should().BeTrue();
    }

    private static WeeklyMenuService CreateWeeklyMenuService(TestDbContextFactory dbFactory)
    {
        var pantryMatcher = new PantryIngredientMatcher();
        var generator = new WeeklyMenuGenerator(new SeededRandomProvider(42), pantryMatcher);
        return new WeeklyMenuService(dbFactory, generator, pantryMatcher, NullLogger<WeeklyMenuService>.Instance);
    }

    [Fact]
    public async Task Export_BACKUP2B_ShouldSetShoppingListItemCountZero_ExcludeShoppingItemsAndContributions_AndNotModifyDb()
    {
        var catService = new CategoryService(_sourceDbFactory, NullLogger<CategoryService>.Instance);
        var cat = await catService.CreateCategoryAsync(new Category { Name = "Middag", ColorHex = "#e07a5f" });

        var recipeService = new RecipeService(_sourceDbFactory, new MockImageStorageService(), NullLogger<RecipeService>.Instance);
        var recipe = await recipeService.CreateRecipeAsync(
            new Recipe
            {
                Title = "Pannkakor",
                Servings = 4,
                Ingredients = [new Ingredient { OrderIndex = 1, Quantity = 6m, Unit = "dl", Name = "mjölk", RawText = "6 dl mjölk" }]
            },
            [cat.Id]);

        var weekDate = new DateOnly(2026, 11, 2);
        var weeklyMenuService = CreateWeeklyMenuService(_sourceDbFactory);
        var menu = await weeklyMenuService.GetOrCreateWeekMenuAsync(weekDate);
        menu.Days[0].RecipeId = recipe.Id;
        menu.Days[0].Servings = 4;
        await weeklyMenuService.ConfirmMenuAsync(menu);

        var shoppingService = new ShoppingListService(_sourceDbFactory, new ShoppingListAggregator(new ServingCalculator()), new SwedishIngredientParser());
        var preview = await shoppingService.BuildWeeklyMenuPreviewAsync(weekDate);
        await shoppingService.ConfirmWeeklyMenuAdditionsAsync(weekDate, preview.PreviewStamp, [preview.Items[0].PreviewItemKey]);

        var exporter = CreateBackupService(_sourceDbFactory, "source");
        var zipBytes = await exporter.CreateBackupArchiveAsync();

        // Source DB must remain completely unmodified
        await using (var sourceDb = _sourceDbFactory.CreateDbContext())
        {
            (await sourceDb.ShoppingListItems.CountAsync()).Should().Be(1);
            (await sourceDb.WeeklyMenuShoppingContributions.CountAsync()).Should().Be(1);
        }

        // Verify ZIP manifest.json and data.json
        using var zipMs = new MemoryStream(zipBytes);
        using var archive = new ZipArchive(zipMs, ZipArchiveMode.Read);

        var manifestEntry = archive.GetEntry("manifest.json")!;
        await using (var ms = manifestEntry.Open())
        {
            var manifest = await JsonSerializer.DeserializeAsync<BackupManifest>(ms, new JsonSerializerOptions { PropertyNameCaseInsensitive = true });
            manifest.Should().NotBeNull();
            manifest!.FormatVersion.Should().Be(1);
            manifest.Application.Should().Be(BackupManifest.CanonicalApplicationName);
            manifest.ShoppingListItemCount.Should().Be(0);
            manifest.RecipeCount.Should().Be(1);
            manifest.WeeklyMenuCount.Should().Be(1);
        }

        var dataEntry = archive.GetEntry("data.json")!;
        await using (var ds = dataEntry.Open())
        using (var doc = await JsonDocument.ParseAsync(ds))
        {
            var root = doc.RootElement;
            root.GetProperty("shoppingListItems").GetArrayLength().Should().Be(0);
            root.GetProperty("recipes").GetArrayLength().Should().Be(1);
            var menusJson = root.GetProperty("weeklyMenus");
            menusJson.GetArrayLength().Should().Be(1);
            menusJson[0].GetProperty("shoppingContributions").GetArrayLength().Should().Be(0);
        }
    }

    [Fact]
    public async Task Restore_BACKUP2B_ReplaceExisting_ShouldPreservePopulatedAndEmptyShoppingLists_DetachRecipeId_AndPreventAliasing()
    {
        // Source has a different recipe that will get Id = 1 when restored
        var sourceRecipeSvc = new RecipeService(_sourceDbFactory, new MockImageStorageService(), NullLogger<RecipeService>.Instance);
        await sourceRecipeSvc.CreateRecipeAsync(
            new Recipe { Title = "Nytt Bakat Bröd", Servings = 4 },
            []);

        var exporter = CreateBackupService(_sourceDbFactory, "source");
        var zipBytes = await exporter.CreateBackupArchiveAsync();

        // Target has a recipe with Id = 1 and populated shopping items (including one linked to RecipeId = 1)
        var targetRecipeSvc = new RecipeService(_targetDbFactory, new MockImageStorageService(), NullLogger<RecipeService>.Instance);
        var originalTargetRecipe = await targetRecipeSvc.CreateRecipeAsync(
            new Recipe { Title = "Gammal Soppa", Servings = 2 },
            []);

        var createdAt = new DateTimeOffset(2026, 12, 1, 10, 0, 0, TimeSpan.Zero);
        int linkedId;
        int checkedId;
        await using (var targetDb = _targetDbFactory.CreateDbContext())
        {
            var linked = new ShoppingListItem
            {
                RecipeId = originalTargetRecipe.Id,
                Name = "morötter",
                RawText = "2–3 st morötter",
                Quantity = 2m,
                QuantityMax = 3m,
                Unit = "st",
                Comment = "ekologiska",
                Department = "Frukt & grönt",
                IsChecked = false,
                SortOrder = 5,
                CreatedAt = createdAt
            };
            var checkedItem = new ShoppingListItem
            {
                RecipeId = null,
                Name = "salt",
                RawText = "salt",
                Quantity = null,
                Unit = null,
                IsChecked = true,
                SortOrder = 10,
                CreatedAt = createdAt.AddMinutes(5)
            };
            targetDb.ShoppingListItems.AddRange(linked, checkedItem);
            await targetDb.SaveChangesAsync();
            linkedId = linked.Id;
            checkedId = checkedItem.Id;
        }

        var restorer = CreateBackupService(_targetDbFactory, "target");
        using var zipStream = new MemoryStream(zipBytes);
        var result = await restorer.RestoreFromArchiveAsync(zipStream, replaceExisting: true);
        result.Success.Should().BeTrue();

        await using (var targetDbAfter = _targetDbFactory.CreateDbContext())
        {
            var restoredRecipe = await targetDbAfter.Recipes.SingleAsync();
            restoredRecipe.Title.Should().Be("Nytt Bakat Bröd");

            var items = await targetDbAfter.ShoppingListItems.OrderBy(x => x.SortOrder).ToListAsync();
            items.Should().HaveCount(2);

            var preservedLinked = items.Single(x => x.Id == linkedId);
            preservedLinked.RecipeId.Should().BeNull("obsolete RecipeId must be detached so it cannot alias the new restored recipe");
            preservedLinked.Name.Should().Be("morötter");
            preservedLinked.RawText.Should().Be("2–3 st morötter");
            preservedLinked.Quantity.Should().Be(2m);
            preservedLinked.QuantityMax.Should().Be(3m);
            preservedLinked.Unit.Should().Be("st");
            preservedLinked.Comment.Should().Be("ekologiska");
            preservedLinked.Department.Should().Be("Frukt & grönt");
            preservedLinked.IsChecked.Should().BeFalse();
            preservedLinked.SortOrder.Should().Be(5);
            preservedLinked.CreatedAt.Should().Be(createdAt);

            var preservedChecked = items.Single(x => x.Id == checkedId);
            preservedChecked.IsChecked.Should().BeTrue();
            preservedChecked.SortOrder.Should().Be(10);
            preservedChecked.CreatedAt.Should().Be(createdAt.AddMinutes(5));
        }

        // Also verify: restoring a legacy archive containing shoppingListItems into an EMPTY shopping list leaves it empty
        using var emptyTargetDbFactory = new TestDbContextFactory();
        await using (var initDb = emptyTargetDbFactory.CreateDbContext())
        {
            await DbInitializer.InitializeAsync(initDb, NullLogger.Instance);
        }

        var legacyBytes = await CreateLegacyZipBytesAsync(
            """{"formatVersion":1,"application":"Phew","shoppingListItemCount":1}""",
            """{"categories":[],"recipes":[],"shoppingListItems":[{"rawText":"1 l mjölk","name":"mjölk","sortOrder":1}]}""");

        using var legacyMs = new MemoryStream(legacyBytes);
        var emptyRestorer = CreateBackupService(emptyTargetDbFactory, "target");
        var emptyResult = await emptyRestorer.RestoreFromArchiveAsync(legacyMs, replaceExisting: true);
        emptyResult.Success.Should().BeTrue();

        await using var emptyDbAfter = emptyTargetDbFactory.CreateDbContext();
        (await emptyDbAfter.ShoppingListItems.CountAsync()).Should().Be(0);
    }

    [Fact]
    public async Task Restore_BACKUP2B_NonReplacement_ShouldPreserveShoppingItemsValidRecipeIdsAndExistingMenuContributions()
    {
        var week1 = new DateOnly(2026, 11, 2);
        var week2 = new DateOnly(2026, 11, 9);

        // Target has Recipe A, Week 1 with contribution, and shopping item linked to Recipe A
        var targetRecipe = await CreateSingleIngredientRecipeAsync(_targetDbFactory, "Befintligt Recept", 2m, "dl", "grädde");
        var targetMenuSvc = CreateWeeklyMenuService(_targetDbFactory);
        var targetMenu = await targetMenuSvc.GetOrCreateWeekMenuAsync(week1);
        targetMenu.Days[0].RecipeId = targetRecipe.Id;
        targetMenu.Days[0].Servings = 4;
        await targetMenuSvc.ConfirmMenuAsync(targetMenu);

        var targetShoppingSvc = CreateShoppingListService(_targetDbFactory);
        var preview = await targetShoppingSvc.BuildWeeklyMenuPreviewAsync(week1);
        await targetShoppingSvc.ConfirmWeeklyMenuAdditionsAsync(week1, preview.PreviewStamp, [preview.Items[0].PreviewItemKey]);

        await targetShoppingSvc.AddRecipeIngredientsAsync(targetRecipe.Id);

        // Legacy archive has Week 1 (should be skipped) + Week 2 (should be added without contributions) + shoppingListItems (ignored)
        var legacyBytes = await CreateLegacyZipBytesAsync(
            """{"formatVersion":1,"application":"Phew","recipeCount":1,"weeklyMenuCount":2,"shoppingListItemCount":1}""",
            $$"""
                {
                  "categories": [],
                  "recipes": [{"id":99,"title":"Arkivrecept","servings":4,"servingsUnit":"portioner","ingredients":[]}],
                  "shoppingListItems": [{"rawText":"99 st äpple","name":"äpple","sortOrder":1}],
                  "weeklyMenus": [
                    {
                      "weekStartDate": "{{week1:yyyy-MM-dd}}",
                      "isoYear": 2026,
                      "isoWeek": 45,
                      "status": 1,
                      "days": [{"dayIndex":0,"date":"{{week1:yyyy-MM-dd}}","recipeTitle":"Arkivrecept","servings":4}],
                      "shoppingContributions": [{"dayIndex":0,"recipeTitle":"Arkivrecept","contributionKey":"test","targetServings":4}]
                    },
                    {
                      "weekStartDate": "{{week2:yyyy-MM-dd}}",
                      "isoYear": 2026,
                      "isoWeek": 46,
                      "status": 1,
                      "days": [{"dayIndex":0,"date":"{{week2:yyyy-MM-dd}}","recipeTitle":"Arkivrecept","servings":4}],
                      "shoppingContributions": [{"dayIndex":0,"recipeTitle":"Arkivrecept","contributionKey":"test2","targetServings":4}]
                    }
                  ]
                }
                """);

        using var ms = new MemoryStream(legacyBytes);
        var restorer = CreateBackupService(_targetDbFactory, "target");
        var result = await restorer.RestoreFromArchiveAsync(ms, replaceExisting: false);
        result.Success.Should().BeTrue();

        await using var targetDb = _targetDbFactory.CreateDbContext();
        var shoppingItems = await targetDb.ShoppingListItems.ToListAsync();
        shoppingItems.Should().ContainSingle(x => x.Name == "grädde" && x.RecipeId == targetRecipe.Id);
        shoppingItems.Should().NotContain(x => x.Name == "äpple");

        var week1Db = await targetDb.WeeklyMenus.Include(m => m.ShoppingContributions).SingleAsync(m => m.WeekStartDate == week1);
        week1Db.ShoppingContributions.Should().ContainSingle();

        var week2Db = await targetDb.WeeklyMenus.Include(m => m.ShoppingContributions).SingleAsync(m => m.WeekStartDate == week2);
        week2Db.ShoppingContributions.Should().BeEmpty();
    }

    [Fact]
    public async Task Restore_BACKUP2B_WhenCommitFails_ShouldPreserveShoppingItemsRecipeIdsAndContributions()
    {
        var recipe = await CreateSingleIngredientRecipeAsync(_targetDbFactory, "Gulasch", 500m, "g", "nötkött");

        var week = new DateOnly(2026, 11, 2);
        var menuSvc = CreateWeeklyMenuService(_targetDbFactory);
        var menu = await menuSvc.GetOrCreateWeekMenuAsync(week);
        menu.Days[0].RecipeId = recipe.Id;
        menu.Days[0].Servings = 4;
        await menuSvc.ConfirmMenuAsync(menu);

        var shoppingSvc = CreateShoppingListService(_targetDbFactory);
        var preview = await shoppingSvc.BuildWeeklyMenuPreviewAsync(week);
        await shoppingSvc.ConfirmWeeklyMenuAdditionsAsync(week, preview.PreviewStamp, [preview.Items[0].PreviewItemKey]);
        await shoppingSvc.AddRecipeIngredientsAsync(recipe.Id);

        var exporter = CreateBackupService(_sourceDbFactory, "source");
        var zipBytes = await exporter.CreateBackupArchiveAsync();

        var shoppingNotifier = new ShoppingListNotifier();
        var todoNotifier = new TodoNotifier();
        var restorer = CreateBackupService(_targetDbFactory, "target", shoppingListNotifier: shoppingNotifier, todoNotifier: todoNotifier);
        restorer.BeforeCommitTestHook = () => throw new IOException("Simulerat fel före commit");

        using var ms = new MemoryStream(zipBytes);
        var result = await restorer.RestoreFromArchiveAsync(ms, replaceExisting: true);
        result.Success.Should().BeFalse();

        shoppingNotifier.SourceRestoreGeneration.Should().Be(0);
        todoNotifier.RestoreGeneration.Should().Be(0);

        await using var targetDb = _targetDbFactory.CreateDbContext();
        var item = await targetDb.ShoppingListItems.SingleAsync();
        item.RecipeId.Should().Be(recipe.Id);
        (await targetDb.WeeklyMenuShoppingContributions.CountAsync()).Should().Be(1);
    }

    [Fact]
    public async Task Restore_BACKUP2B_UndoAndStaleReferences_ShouldPreserveManualUndo_DetachObsoleteRecipeId_AndRejectStaleImports()
    {
        var targetNotifier = new ShoppingListNotifier();
        var oldRecipe = await CreateSingleIngredientRecipeAsync(_targetDbFactory, "Gammalt Recept", 1m, "st", "lök");
        var shoppingSvc = CreateShoppingListService(_targetDbFactory, targetNotifier);

        var manualItem = await shoppingSvc.AddManualItemAsync("1 l mjölk");
        await shoppingSvc.AddRecipeIngredientsAsync(oldRecipe.Id);
        var items = await shoppingSvc.GetItemsAsync();
        var recipeLinkedItem = items.Single(x => x.Name == "lök");
        recipeLinkedItem.RecipeId.Should().Be(oldRecipe.Id);

        // Capture Undo snapshots (like Blazor session does) and delete both items
        var manualSnapshot = new ShoppingListItem
        {
            Id = manualItem.Id,
            Name = manualItem.Name,
            RawText = manualItem.RawText,
            Quantity = manualItem.Quantity,
            Unit = manualItem.Unit,
            SortOrder = manualItem.SortOrder,
            CreatedAt = manualItem.CreatedAt
        };
        var recipeSnapshot = new ShoppingListItem
        {
            Id = recipeLinkedItem.Id,
            RecipeId = recipeLinkedItem.RecipeId,
            Name = recipeLinkedItem.Name,
            RawText = recipeLinkedItem.RawText,
            Quantity = recipeLinkedItem.Quantity,
            Unit = recipeLinkedItem.Unit,
            SortOrder = recipeLinkedItem.SortOrder,
            CreatedAt = recipeLinkedItem.CreatedAt
        };

        (await shoppingSvc.DeleteItemAsync(manualItem.Id)).Should().BeTrue();
        (await shoppingSvc.DeleteItemAsync(recipeLinkedItem.Id)).Should().BeTrue();

        // Open previews BEFORE restore
        var preRestoreRecipePreview = await shoppingSvc.BuildRecipeShoppingPreviewAsync(oldRecipe.Id);
        preRestoreRecipePreview.Should().NotBeNull();
        var preRestoreGen = shoppingSvc.CurrentSourceRestoreGeneration;

        // Source backup has a DIFFERENT recipe that will reuse Id = 1
        await CreateSingleIngredientRecipeAsync(_sourceDbFactory, "Helt Annat Recept", 500m, "g", "choklad");

        var exporter = CreateBackupService(_sourceDbFactory, "source");
        var zipBytes = await exporter.CreateBackupArchiveAsync();

        var restorer = CreateBackupService(_targetDbFactory, "target", shoppingListNotifier: targetNotifier);
        using var ms = new MemoryStream(zipBytes);
        var restoreResult = await restorer.RestoreFromArchiveAsync(ms, replaceExisting: true);
        restoreResult.Success.Should().BeTrue();

        // 1. Manual Undo still works
        (await shoppingSvc.RestoreDeletedItemAsync(manualSnapshot)).Should().BeTrue();

        // 2. Recipe-linked Undo restores the item, but detaches obsolete RecipeId (does NOT alias reused Id = 1)
        (await shoppingSvc.RestoreDeletedItemAsync(recipeSnapshot)).Should().BeTrue();
        var afterUndoItems = await shoppingSvc.GetItemsAsync();
        afterUndoItems.Single(x => x.Name == "mjölk").RecipeId.Should().BeNull();
        afterUndoItems.Single(x => x.Name == "lök").RecipeId.Should().BeNull();

        // 2b. Stale session snapshot without authoritative deleted-item generation (e.g., after restart) must also detach RecipeId
        var freshNotifierService = CreateShoppingListService(_targetDbFactory, new ShoppingListNotifier());
        var staleCrossSessionSnapshot = new ShoppingListItem
        {
            Id = recipeLinkedItem.Id + 100,
            RecipeId = oldRecipe.Id,
            Name = "vitlök",
            RawText = "1 st vitlök",
            Quantity = 1m,
            Unit = "st",
            SortOrder = 99
        };
        (await freshNotifierService.RestoreDeletedItemAsync(staleCrossSessionSnapshot)).Should().BeTrue();
        (await freshNotifierService.GetItemsAsync()).Single(x => x.Name == "vitlök").RecipeId.Should().BeNull();

        // 3. Stale recipe preview confirmation cannot succeed (RecipeNotFound if ID was not reused, Conflict if reused)
        var staleConfirm = await shoppingSvc.ConfirmRecipeShoppingAdditionsAsync(
            oldRecipe.Id,
            preRestoreRecipePreview!.TargetServings,
            preRestoreRecipePreview.PreviewStamp,
            [preRestoreRecipePreview.Items[0].PreviewItemKey]);
        staleConfirm.Status.Should().BeOneOf(RecipeShoppingConfirmStatus.Conflict, RecipeShoppingConfirmStatus.RecipeNotFound);

        // Also verify Conflict when a restored recipe has the target ID (reused-ID scenario)
        var targetRecipeSvc = new RecipeService(_targetDbFactory, new MockImageStorageService(), NullLogger<RecipeService>.Instance);
        var restoredRecipes = await targetRecipeSvc.GetRecipesAsync();
        var reusedIdConfirm = await shoppingSvc.ConfirmRecipeShoppingAdditionsAsync(
            restoredRecipes[0].Id,
            preRestoreRecipePreview.TargetServings,
            preRestoreRecipePreview.PreviewStamp,
            [preRestoreRecipePreview.Items[0].PreviewItemKey]);
        reusedIdConfirm.Status.Should().Be(RecipeShoppingConfirmStatus.Conflict);

        // 4. Stale direct AddRecipeIngredientsAsync with pre-restore generation throws
        var act = () => shoppingSvc.AddRecipeIngredientsAsync(oldRecipe.Id, 4, preRestoreGen);
        await act.Should().ThrowAsync<InvalidOperationException>();
    }

    [Fact]
    public async Task Restore_BACKUP2B_ConcurrencyAndNotifications_ShouldCoordinateLocks_ReleaseOnCancel_AndIsolateSubscriberErrors()
    {
        var exporter = CreateBackupService(_sourceDbFactory, "source");
        var zipBytes = await exporter.CreateBackupArchiveAsync();

        var shoppingNotifier = new ShoppingListNotifier();
        var todoNotifier = new TodoNotifier();
        var healthySubscriberCalled = false;
        todoNotifier.OnChanged += _ => throw new InvalidOperationException("Simulerat prenumerantfel");
        todoNotifier.OnChanged += _ => healthySubscriberCalled = true;

        var restorer = CreateBackupService(_targetDbFactory, "target", shoppingListNotifier: shoppingNotifier, todoNotifier: todoNotifier);

        // Hold ShoppingListService.WriteLock via BeforeRecipeShoppingCommitTestHook, cancel restore, and verify locks are released
        var recipe = await CreateSingleIngredientRecipeAsync(_targetDbFactory, "Snabbpasta", 400m, "g", "pasta");

        var shoppingSvc = CreateShoppingListService(_targetDbFactory, shoppingNotifier);
        var preview = await shoppingSvc.BuildRecipeShoppingPreviewAsync(recipe.Id);
        var lockEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseLock = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        shoppingSvc.BeforeRecipeShoppingCommitTestHook = () =>
        {
            lockEntered.TrySetResult();
            releaseLock.Task.GetAwaiter().GetResult();
        };

        var confirmTask = Task.Run(() => shoppingSvc.ConfirmRecipeShoppingAdditionsAsync(
            recipe.Id,
            preview!.TargetServings,
            preview.PreviewStamp,
            [preview.Items[0].PreviewItemKey]));

        await lockEntered.Task;

        using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(50));
        using var cancelMs = new MemoryStream(zipBytes);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => restorer.RestoreFromArchiveAsync(cancelMs, replaceExisting: true, cts.Token));

        releaseLock.TrySetResult();
        await confirmTask;

        // Both ShoppingListService and TodoService locks must be free after cancelled restore
        await shoppingSvc.AddManualItemAsync("1 st banan");
        var todoSvc = new TodoService(_targetDbFactory, new TodoNotifier());
        await todoSvc.GetAllListsAsync();

        // Test subscriber exception isolation after successful commit
        using var okMs = new MemoryStream(zipBytes);
        var result = await restorer.RestoreFromArchiveAsync(okMs, replaceExisting: true);
        result.Success.Should().BeTrue();
        healthySubscriberCalled.Should().BeTrue();
    }

    [Fact]
    public async Task WeeklyMenuImport_BACKUP2B_AfterRestore_ShouldEvaluateCurrentListOverlap_NotMutateOnPreview_AndFollowAggregation()
    {
        var week = new DateOnly(2026, 11, 2);
        var sourceRecipeSvc = new RecipeService(_sourceDbFactory, new MockImageStorageService(), NullLogger<RecipeService>.Instance);
        var recipe = await sourceRecipeSvc.CreateRecipeAsync(
            new Recipe
            {
                Title = "Pannkakor",
                Servings = 4,
                Ingredients =
                [
                    new Ingredient { OrderIndex = 1, Quantity = 2m, Unit = "l", Name = "mjölk", RawText = "2 l mjölk" },
                    new Ingredient { OrderIndex = 2, Quantity = 500m, Unit = "g", Name = "vetemjöl", RawText = "500 g vetemjöl" },
                    new Ingredient { OrderIndex = 3, Quantity = null, Unit = null, Name = "peppar", RawText = "peppar" }
                ]
            },
            []);

        var sourceMenuSvc = CreateWeeklyMenuService(_sourceDbFactory);
        var menu = await sourceMenuSvc.GetOrCreateWeekMenuAsync(week);
        menu.Days[0].RecipeId = recipe.Id;
        menu.Days[0].Servings = 4;
        await sourceMenuSvc.ConfirmMenuAsync(menu);

        var exporter = CreateBackupService(_sourceDbFactory, "source");
        var zipBytes = await exporter.CreateBackupArchiveAsync();

        // Target already has 2 l mjölk (unchecked) and 500 g vetemjöl (checked)
        await using (var targetDb = _targetDbFactory.CreateDbContext())
        {
            targetDb.ShoppingListItems.AddRange(
                new ShoppingListItem { Name = "mjölk", Quantity = 2m, Unit = "l", RawText = "2 l mjölk", IsChecked = false, SortOrder = 1 },
                new ShoppingListItem { Name = "vetemjöl", Quantity = 500m, Unit = "g", RawText = "500 g vetemjöl", IsChecked = true, SortOrder = 2 });
            await targetDb.SaveChangesAsync();
        }

        var restorer = CreateBackupService(_targetDbFactory, "target");
        using var ms = new MemoryStream(zipBytes);
        var restoreResult = await restorer.RestoreFromArchiveAsync(ms, replaceExisting: true);
        restoreResult.Success.Should().BeTrue();

        var targetShoppingSvc = new ShoppingListService(_targetDbFactory, new ShoppingListAggregator(new ServingCalculator()), new SwedishIngredientParser());
        var preview = await targetShoppingSvc.BuildWeeklyMenuPreviewAsync(week);

        // Opening preview must NOT mutate quantities
        var itemsAfterPreview = await targetShoppingSvc.GetItemsAsync();
        itemsAfterPreview.Single(x => x.Name == "mjölk").Quantity.Should().Be(2m);
        itemsAfterPreview.Single(x => x.Name == "vetemjöl").IsChecked.Should().BeTrue();

        // Overlap detection accurately identifies current items and does not suppress ingredients
        preview.AlreadyAddedCount.Should().Be(0);
        preview.NewItemsCount.Should().Be(3);
        var milkRow = preview.Items.Single(x => x.Item.Name == "mjölk");
        milkRow.ExistingInUncheckedText.Should().NotBeNullOrWhiteSpace();
        var flourRow = preview.Items.Single(x => x.Item.Name == "vetemjöl");
        flourRow.ExistingInCheckedText.Should().NotBeNullOrWhiteSpace();

        // Explicit user confirmation aggregates unchecked quantified item and leaves checked item untouched
        var confirmResult = await targetShoppingSvc.ConfirmWeeklyMenuAdditionsAsync(
            week,
            preview.PreviewStamp,
            preview.Items.Select(x => x.PreviewItemKey).ToList());
        confirmResult.Status.Should().Be(WeeklyMenuConfirmStatus.Success);

        var finalItems = await targetShoppingSvc.GetItemsAsync();
        finalItems.Single(x => x.Name == "mjölk" && !x.IsChecked).Quantity.Should().Be(4m);
        finalItems.Single(x => x.Name == "vetemjöl" && x.IsChecked).Quantity.Should().Be(500m);
        finalItems.Should().Contain(x => x.Name == "peppar" && !x.IsChecked);
    }

    public void Dispose()
    {
        _sourceDbFactory.Dispose();
        _targetDbFactory.Dispose();
        try
        {
            if (Directory.Exists(_tempDataDir))
                Directory.Delete(_tempDataDir, recursive: true);
        }
        catch
        {
            // Ignore temp cleanup errors
        }
    }
}

