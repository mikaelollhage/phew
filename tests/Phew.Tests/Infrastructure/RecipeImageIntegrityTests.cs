using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Phew.Core.Interfaces;
using Phew.Core.Models;
using Phew.Infrastructure.Backup;
using Phew.Infrastructure.Data;
using Phew.Infrastructure.Services;
using Phew.Infrastructure.Storage;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;

namespace Phew.Tests.Infrastructure;

public class RecipeImageIntegrityTests : IDisposable
{
    private readonly string _tempDir;
    private readonly TestDbContextFactory _dbFactory;
    private readonly LocalImageStorageService _imageStorage;
    private readonly RecipeImageLock _imageLock;
    private readonly RecipeService _service;

    public RecipeImageIntegrityTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"phew_img_integrity_{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempDir);

        _dbFactory = new TestDbContextFactory();
        _imageStorage = new LocalImageStorageService(
            Options.Create(new ImageStorageOptions
            {
                BaseDataPath = _tempDir,
                ImageFolderName = "images/recipes",
                MaxImageDimension = 800
            }),
            NullLogger<LocalImageStorageService>.Instance);
        _imageLock = new RecipeImageLock();
        _service = new RecipeService(_dbFactory, _imageStorage, NullLogger<RecipeService>.Instance, _imageLock);
    }

    public void Dispose()
    {
        _dbFactory.Dispose();
        try
        {
            if (Directory.Exists(_tempDir))
            {
                Directory.Delete(_tempDir, recursive: true);
            }
        }
        catch { }
    }

    private async Task<string> CreateTestImageAsync()
    {
        using var ms = new MemoryStream();
        using (var img = new Image<Rgba32>(64, 64))
        {
            await img.SaveAsPngAsync(ms);
        }
        ms.Position = 0;
        return await _imageStorage.SaveImageAsync(ms, "test.png");
    }

    private string FullImagePath(string relativePath) =>
        Path.Combine(_tempDir, relativePath.Replace('/', Path.DirectorySeparatorChar));

    private static Recipe BuildRecipe(string title, string? imagePath) => new()
    {
        Title = title,
        Servings = 4,
        ServingsUnit = "portioner",
        ImagePath = imagePath,
        Ingredients = [new Ingredient { Name = "mjöl", RawText = "2 dl mjöl" }],
        Instructions = [new InstructionStep { InstructionText = "Blanda." }]
    };

    [Fact]
    public async Task DuplicateRecipe_ShouldShareImage_AndDeletingDuplicateShouldPreserveOriginalImage()
    {
        var imagePath = await CreateTestImageAsync();
        var original = await _service.CreateRecipeAsync(BuildRecipe("Pannkakor", imagePath));

        var duplicate = await _service.DuplicateRecipeAsync(original.Id);

        duplicate.ImagePath.Should().Be(imagePath);
        File.Exists(FullImagePath(imagePath)).Should().BeTrue();

        await _service.DeleteRecipeAsync(duplicate.Id);

        File.Exists(FullImagePath(imagePath)).Should().BeTrue();
        var fetchedOriginal = await _service.GetRecipeByIdAsync(original.Id);
        fetchedOriginal.Should().NotBeNull();
        fetchedOriginal!.ImagePath.Should().Be(imagePath);
    }

    [Fact]
    public async Task DuplicateRecipe_DeletingOriginalShouldPreserveDuplicateImage()
    {
        var imagePath = await CreateTestImageAsync();
        var original = await _service.CreateRecipeAsync(BuildRecipe("Våfflor", imagePath));
        var duplicate = await _service.DuplicateRecipeAsync(original.Id);

        await _service.DeleteRecipeAsync(original.Id);

        File.Exists(FullImagePath(imagePath)).Should().BeTrue();
        var fetchedDuplicate = await _service.GetRecipeByIdAsync(duplicate.Id);
        fetchedDuplicate.Should().NotBeNull();
        fetchedDuplicate!.ImagePath.Should().Be(imagePath);
    }

    [Fact]
    public async Task ReplaceDuplicateImage_ShouldPreserveOriginalImage()
    {
        var originalImage = await CreateTestImageAsync();
        var newImage = await CreateTestImageAsync();

        var original = await _service.CreateRecipeAsync(BuildRecipe("Lasagne", originalImage));
        var duplicate = await _service.DuplicateRecipeAsync(original.Id);

        duplicate.ImagePath = newImage;
        await _service.UpdateRecipeAsync(duplicate);

        File.Exists(FullImagePath(originalImage)).Should().BeTrue();
        File.Exists(FullImagePath(newImage)).Should().BeTrue();

        var fetchedOriginal = await _service.GetRecipeByIdAsync(original.Id);
        fetchedOriginal!.ImagePath.Should().Be(originalImage);
    }

    [Fact]
    public async Task ReplaceOriginalImage_ShouldPreserveDuplicateImage()
    {
        var originalImage = await CreateTestImageAsync();
        var newImage = await CreateTestImageAsync();

        var original = await _service.CreateRecipeAsync(BuildRecipe("Köttbullar", originalImage));
        var duplicate = await _service.DuplicateRecipeAsync(original.Id);

        original.ImagePath = newImage;
        await _service.UpdateRecipeAsync(original);

        File.Exists(FullImagePath(originalImage)).Should().BeTrue();
        File.Exists(FullImagePath(newImage)).Should().BeTrue();

        var fetchedDuplicate = await _service.GetRecipeByIdAsync(duplicate.Id);
        fetchedDuplicate!.ImagePath.Should().Be(originalImage);
    }

    [Fact]
    public async Task RemovingFinalReference_ViaDeleteOrReplace_ShouldDeletePhysicalImage()
    {
        var sharedImage = await CreateTestImageAsync();
        var replacementImage = await CreateTestImageAsync();

        var r1 = await _service.CreateRecipeAsync(BuildRecipe("R1", sharedImage));
        var r2 = await _service.DuplicateRecipeAsync(r1.Id);

        // Remove first reference via image replacement -> image must remain
        r1.ImagePath = replacementImage;
        await _service.UpdateRecipeAsync(r1);
        File.Exists(FullImagePath(sharedImage)).Should().BeTrue();

        // Remove final reference via deletion -> sharedImage must be deleted
        await _service.DeleteRecipeAsync(r2.Id);
        File.Exists(FullImagePath(sharedImage)).Should().BeFalse();
        File.Exists(FullImagePath(replacementImage)).Should().BeTrue();

        // Remove replacementImage via explicit null replacement -> replacementImage must be deleted
        r1.ImagePath = null;
        await _service.UpdateRecipeAsync(r1);
        File.Exists(FullImagePath(replacementImage)).Should().BeFalse();
    }

    [Fact]
    public async Task PreExistingSharedImagePath_ShouldBeProtectedWithoutMigration()
    {
        var sharedImage = await CreateTestImageAsync();

        // Simulate pre-BUG-2 persisted rows sharing the same ImagePath directly in DB
        int id1;
        int id2;
        await using (var db = _dbFactory.CreateDbContext())
        {
            var rec1 = BuildRecipe("Legacy 1", sharedImage);
            var rec2 = BuildRecipe("Legacy 2", $"/{sharedImage}");
            db.Recipes.AddRange(rec1, rec2);
            await db.SaveChangesAsync();
            id1 = rec1.Id;
            id2 = rec2.Id;
        }

        await _service.DeleteRecipeAsync(id1);

        File.Exists(FullImagePath(sharedImage)).Should().BeTrue();

        await _service.DeleteRecipeAsync(id2);
        File.Exists(FullImagePath(sharedImage)).Should().BeFalse();
    }

    [Fact]
    public async Task ThreeOrMoreRecipesSharingImage_ShouldKeepFileUntilLastReferenceRemoved()
    {
        var sharedImage = await CreateTestImageAsync();
        var r1 = await _service.CreateRecipeAsync(BuildRecipe("R1", sharedImage));
        var r2 = await _service.DuplicateRecipeAsync(r1.Id);
        var r3 = await _service.DuplicateRecipeAsync(r2.Id);

        await _service.DeleteRecipeAsync(r1.Id);
        File.Exists(FullImagePath(sharedImage)).Should().BeTrue();

        r2.ImagePath = null;
        await _service.UpdateRecipeAsync(r2);
        File.Exists(FullImagePath(sharedImage)).Should().BeTrue();

        await _service.DeleteRecipeAsync(r3.Id);
        File.Exists(FullImagePath(sharedImage)).Should().BeFalse();
    }

    [Fact]
    public async Task FailedRecipeUpdate_ShouldPreserveExistingImageOnDiskAndInDb()
    {
        var existingImage = await CreateTestImageAsync();
        var newImage = await CreateTestImageAsync();
        var recipe = await _service.CreateRecipeAsync(BuildRecipe("Soppa", existingImage));

        // Force DB failure (invalid Servings or missing recipe ID / cancelled token)
        recipe.ImagePath = newImage;
        recipe.Servings = 0; // triggers validation error before DB write

        var actInvalid = async () => await _service.UpdateRecipeAsync(recipe);
        await actInvalid.Should().ThrowAsync<InvalidOperationException>();
        File.Exists(FullImagePath(existingImage)).Should().BeTrue();

        // Also test DB failure during SaveChangesAsync (e.g. cancelled token)
        recipe.Servings = 4;
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        var actCancelled = async () => await _service.UpdateRecipeAsync(recipe, cancellationToken: cts.Token);
        await actCancelled.Should().ThrowAsync<OperationCanceledException>();

        File.Exists(FullImagePath(existingImage)).Should().BeTrue();
        var persisted = await _service.GetRecipeByIdAsync(recipe.Id);
        persisted!.ImagePath.Should().Be(existingImage);
    }

    [Fact]
    public async Task FailedRecipeDeletion_ShouldPreserveExistingImage()
    {
        var existingImage = await CreateTestImageAsync();
        var recipe = await _service.CreateRecipeAsync(BuildRecipe("Gryta", existingImage));

        using var cts = new CancellationTokenSource();
        cts.Cancel();

        var act = async () => await _service.DeleteRecipeAsync(recipe.Id, cts.Token);
        await act.Should().ThrowAsync<OperationCanceledException>();

        File.Exists(FullImagePath(existingImage)).Should().BeTrue();
        var persisted = await _service.GetRecipeByIdAsync(recipe.Id);
        persisted.Should().NotBeNull();
        persisted!.ImagePath.Should().Be(existingImage);
    }

    [Fact]
    public async Task FailedImageCreationOrProcessing_ShouldPreserveExistingRecipeImage()
    {
        var existingImage = await CreateTestImageAsync();
        var recipe = await _service.CreateRecipeAsync(BuildRecipe("Paj", existingImage));

        using var invalidStream = new MemoryStream(System.Text.Encoding.UTF8.GetBytes("not an image"));
        var act = async () => await _imageStorage.SaveImageAsync(invalidStream, "bad.jpg");
        await act.Should().ThrowAsync<InvalidOperationException>();

        File.Exists(FullImagePath(existingImage)).Should().BeTrue();
        var persisted = await _service.GetRecipeByIdAsync(recipe.Id);
        persisted!.ImagePath.Should().Be(existingImage);
    }

    [Fact]
    public async Task PhysicalCleanupFailure_ShouldNotFailSuccessfulDatabaseCommit()
    {
        var oldImage = "images/recipes/old-locked.webp";
        var throwingStorage = new ThrowingDeleteImageStorageService();
        var service = new RecipeService(_dbFactory, throwingStorage, NullLogger<RecipeService>.Instance, new RecipeImageLock());

        var recipe = await service.CreateRecipeAsync(BuildRecipe("Fisk", oldImage));
        recipe.ImagePath = null;

        // Update succeeds even though physical DeleteImageAsync throws
        var updated = await service.UpdateRecipeAsync(recipe);
        updated.ImagePath.Should().BeNull();

        var persisted = await service.GetRecipeByIdAsync(recipe.Id);
        persisted!.ImagePath.Should().BeNull();

        // Delete succeeds even though physical DeleteImageAsync throws
        var r2 = await service.CreateRecipeAsync(BuildRecipe("Fisk 2", oldImage));
        await service.DeleteRecipeAsync(r2.Id);
        (await service.GetRecipeByIdAsync(r2.Id)).Should().BeNull();
    }

    [Fact]
    public async Task MissingImageFile_ShouldNotCauseFailuresOnUpdateOrDelete()
    {
        var missingImage = "images/recipes/does-not-exist.webp";
        var recipe = await _service.CreateRecipeAsync(BuildRecipe("Spökbild", missingImage));

        recipe.ImagePath = null;
        var updated = await _service.UpdateRecipeAsync(recipe);
        updated.ImagePath.Should().BeNull();

        var r2 = await _service.CreateRecipeAsync(BuildRecipe("Spökbild 2", missingImage));
        await _service.DeleteRecipeAsync(r2.Id);
        (await _service.GetRecipeByIdAsync(r2.Id)).Should().BeNull();
    }

    [Fact]
    public async Task ConcurrentDeletionOfSharedRecipes_ShouldPreserveUntilLastAndCleanUpSafely()
    {
        var sharedImage = await CreateTestImageAsync();
        var r1 = await _service.CreateRecipeAsync(BuildRecipe("Concurrent 1", sharedImage));
        var r2 = await _service.DuplicateRecipeAsync(r1.Id);
        var r3 = await _service.DuplicateRecipeAsync(r1.Id);

        // Use separate scoped RecipeService instances sharing _imageLock (simulating separate Blazor circuits)
        var s1 = new RecipeService(_dbFactory, _imageStorage, NullLogger<RecipeService>.Instance, _imageLock);
        var s2 = new RecipeService(_dbFactory, _imageStorage, NullLogger<RecipeService>.Instance, _imageLock);

        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        var t1 = Task.Run(async () => { await gate.Task; await s1.DeleteRecipeAsync(r1.Id); });
        var t2 = Task.Run(async () => { await gate.Task; await s2.DeleteRecipeAsync(r2.Id); });

        gate.SetResult();
        await Task.WhenAll(t1, t2);

        // r3 still references sharedImage
        File.Exists(FullImagePath(sharedImage)).Should().BeTrue();

        // Deleting final recipe removes it
        await s1.DeleteRecipeAsync(r3.Id);
        File.Exists(FullImagePath(sharedImage)).Should().BeFalse();
    }

    [Fact]
    public async Task ConcurrentDuplicationAndImageReplacement_ShouldNeverLeaveDanglingReference()
    {
        var originalImage = await CreateTestImageAsync();
        var newImage = await CreateTestImageAsync();
        var original = await _service.CreateRecipeAsync(BuildRecipe("Race Recipe", originalImage));

        // Deterministic synchronization: hold the image lock until both tasks are queued
        var sDup = new RecipeService(_dbFactory, _imageStorage, NullLogger<RecipeService>.Instance, _imageLock);
        var sUpdate = new RecipeService(_dbFactory, _imageStorage, NullLogger<RecipeService>.Instance, _imageLock);

        Recipe? duplicated = null;
        var updatedInput = (await _service.GetRecipeByIdAsync(original.Id))!;
        updatedInput.ImagePath = newImage;

        Task dupTask;
        Task updateTask;
        using (await _imageLock.AcquireAsync(originalImage))
        {
            dupTask = Task.Run(async () => duplicated = await sDup.DuplicateRecipeAsync(original.Id));
            updateTask = Task.Run(async () => await sUpdate.UpdateRecipeAsync(updatedInput));
            await Task.Delay(50);
        }

        await Task.WhenAll(dupTask, updateTask);
        duplicated.Should().NotBeNull();

        var allRecipes = await _service.GetRecipesAsync();
        allRecipes.Should().Contain(r => r.Id == original.Id);
        allRecipes.Should().Contain(r => r.Id == duplicated!.Id);
        foreach (var r in allRecipes.Where(r => !string.IsNullOrWhiteSpace(r.ImagePath)))
        {
            File.Exists(FullImagePath(r.ImagePath!)).Should().BeTrue(
                $"recipe {r.Id} ('{r.Title}') must never reference a deleted image '{r.ImagePath}'");
        }
    }

    [Fact]
    public async Task ConcurrentDuplicationAndReplacement_DeterministicInterleaving_ShouldPreserveValidReferences()
    {
        for (int iteration = 0; iteration < 5; iteration++)
        {
            var originalImage = await CreateTestImageAsync();
            var newImage = await CreateTestImageAsync();
            var original = await _service.CreateRecipeAsync(BuildRecipe($"Iter {iteration}", originalImage));

            var sDup = new RecipeService(_dbFactory, _imageStorage, NullLogger<RecipeService>.Instance, _imageLock);
            var sUpdate = new RecipeService(_dbFactory, _imageStorage, NullLogger<RecipeService>.Instance, _imageLock);

            var updatedInput = (await _service.GetRecipeByIdAsync(original.Id))!;
            updatedInput.ImagePath = newImage;

            var startGate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            Recipe? copy = null;

            var dupTask = Task.Run(async () =>
            {
                await startGate.Task;
                copy = await sDup.DuplicateRecipeAsync(original.Id);
            });

            var updateTask = Task.Run(async () =>
            {
                await startGate.Task;
                await sUpdate.UpdateRecipeAsync(updatedInput);
            });

            startGate.SetResult();
            await Task.WhenAll(dupTask, updateTask);

            copy.Should().NotBeNull();
            var persistedOriginal = await _service.GetRecipeByIdAsync(original.Id);
            var persistedCopy = await _service.GetRecipeByIdAsync(copy!.Id);

            persistedOriginal!.ImagePath.Should().Be(newImage);
            File.Exists(FullImagePath(persistedOriginal.ImagePath!)).Should().BeTrue();
            File.Exists(FullImagePath(persistedCopy!.ImagePath!)).Should().BeTrue();
        }
    }

    [Fact]
    public async Task RecipesWithoutImages_ShouldDuplicateEditAndDeleteNormally()
    {
        var recipe = await _service.CreateRecipeAsync(BuildRecipe("Bildlös", null));
        var copy = await _service.DuplicateRecipeAsync(recipe.Id);

        copy.ImagePath.Should().BeNull();

        copy.Title = "Bildlös Redigerad";
        await _service.UpdateRecipeAsync(copy);

        await _service.DeleteRecipeAsync(copy.Id);
        await _service.DeleteRecipeAsync(recipe.Id);

        (await _service.GetRecipeByIdAsync(recipe.Id)).Should().BeNull();
        (await _service.GetRecipeByIdAsync(copy.Id)).Should().BeNull();
    }

    [Fact]
    public async Task BackupExportAndRestore_ShouldPreserveSharedImageReferences()
    {
        var sharedImage = await CreateTestImageAsync();
        var r1 = await _service.CreateRecipeAsync(BuildRecipe("Backup Original", sharedImage));
        var r2 = await _service.DuplicateRecipeAsync(r1.Id);

        var sourceBackup = new ZipBackupService(
            _dbFactory,
            Options.Create(new ImageStorageOptions { BaseDataPath = _tempDir, ImageFolderName = "images/recipes" }),
            NullLogger<ZipBackupService>.Instance);

        var zipBytes = await sourceBackup.CreateBackupArchiveAsync();
        using var zipStream = new MemoryStream(zipBytes);

        var targetTempDir = Path.Combine(Path.GetTempPath(), $"phew_img_restore_{Guid.NewGuid():N}");
        Directory.CreateDirectory(targetTempDir);
        using var targetDbFactory = new TestDbContextFactory();
        try
        {
            var targetBackup = new ZipBackupService(
                targetDbFactory,
                Options.Create(new ImageStorageOptions { BaseDataPath = targetTempDir, ImageFolderName = "images/recipes" }),
                NullLogger<ZipBackupService>.Instance);

            var result = await targetBackup.RestoreFromArchiveAsync(zipStream, replaceExisting: true);
            result.Success.Should().BeTrue();
            result.RestoredRecipes.Should().Be(2);
            result.RestoredImages.Should().Be(1);

            var restoredImageStorage = new LocalImageStorageService(
                Options.Create(new ImageStorageOptions { BaseDataPath = targetTempDir, ImageFolderName = "images/recipes" }),
                NullLogger<LocalImageStorageService>.Instance);
            var targetRecipeService = new RecipeService(
                targetDbFactory,
                restoredImageStorage,
                NullLogger<RecipeService>.Instance,
                new RecipeImageLock());

            var restoredRecipes = await targetRecipeService.GetRecipesAsync();
            restoredRecipes.Should().HaveCount(2);
            restoredRecipes.Should().OnlyContain(r => r.ImagePath == sharedImage);

            var restoredFullPath = Path.Combine(targetTempDir, sharedImage.Replace('/', Path.DirectorySeparatorChar));
            File.Exists(restoredFullPath).Should().BeTrue();

            // Deleting one restored recipe must preserve the image for the other
            await targetRecipeService.DeleteRecipeAsync(restoredRecipes[0].Id);
            File.Exists(restoredFullPath).Should().BeTrue();

            await targetRecipeService.DeleteRecipeAsync(restoredRecipes[1].Id);
            File.Exists(restoredFullPath).Should().BeFalse();
        }
        finally
        {
            try { if (Directory.Exists(targetTempDir)) Directory.Delete(targetTempDir, recursive: true); } catch { }
        }
    }

    private sealed class ThrowingDeleteImageStorageService : IImageStorageService
    {
        public Task<string> SaveImageAsync(Stream stream, string originalFileName, CancellationToken cancellationToken = default) =>
            Task.FromResult($"images/recipes/{Guid.NewGuid():N}.webp");

        public Task DeleteImageAsync(string? imagePath, CancellationToken cancellationToken = default) =>
            throw new IOException("Simulated disk error during cleanup");

        public bool IsValidImageExtension(string fileName) => true;
        public bool ValidateImageBytes(ReadOnlySpan<byte> headerBytes) => true;
    }
}
