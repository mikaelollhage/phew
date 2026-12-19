using System.IO.Compression;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Phew.Core.Models;
using Phew.Core.Services;
using Phew.Infrastructure.Backup;
using Phew.Infrastructure.Data;
using Phew.Infrastructure.Services;
using Phew.Infrastructure.Storage;

namespace Phew.Tests.Infrastructure;

public class ShoppingListSyncServiceTests : IDisposable
{
    private readonly TestDbContextFactory _dbFactory;
    private readonly ShoppingListNotifier _notifier;
    private readonly ShoppingListService _shoppingService;
    private readonly ShoppingListSyncService _syncService;
    private readonly RecipeService _recipeService;
    private readonly WeeklyMenuService _weeklyMenuService;
    private readonly ZipBackupService _backupService;

    public ShoppingListSyncServiceTests()
    {
        _dbFactory = new TestDbContextFactory();
        _notifier = new ShoppingListNotifier();
        var calc = new ServingCalculator();
        var aggregator = new ShoppingListAggregator(calc);
        var parser = new SwedishIngredientParser();

        _shoppingService = new ShoppingListService(_dbFactory, aggregator, parser, _notifier);
        _syncService = new ShoppingListSyncService(
            _dbFactory,
            aggregator,
            parser,
            _notifier,
            TimeProvider.System,
            NullLogger<ShoppingListSyncService>.Instance);
        _recipeService = new RecipeService(_dbFactory, new MockImageStorageService(), NullLogger<RecipeService>.Instance);
        var matcher = new PantryIngredientMatcher();
        var generator = new WeeklyMenuGenerator(new SystemRandomProvider(), matcher, new WeeklyMenuGenerationWeights());
        _weeklyMenuService = new WeeklyMenuService(_dbFactory, generator, matcher, NullLogger<WeeklyMenuService>.Instance);
        _backupService = new ZipBackupService(
            _dbFactory,
            Options.Create(new ImageStorageOptions { BaseDataPath = Path.GetTempPath(), ImageFolderName = "images/recipes" }),
            NullLogger<ZipBackupService>.Instance,
            shoppingListNotifier: _notifier);
    }

    [Fact]
    public async Task GetSnapshotAsync_ShouldInitializeIdentityAndReturnOrderedItems()
    {
        await _shoppingService.AddManualItemAsync("2 dl mjölk");
        var bread = await _shoppingService.AddManualItemAsync("bröd");
        await _shoppingService.SetCheckedAsync(bread.Id, true);

        var snapshot = await _syncService.GetSnapshotAsync();

        snapshot.ContractVersion.Should().Be(ShoppingListSyncProtocol.CurrentContractVersion);
        snapshot.DatasetId.Should().NotBeNullOrWhiteSpace();
        snapshot.SyncEpoch.Should().NotBeNullOrWhiteSpace();
        snapshot.ServerRevision.Should().Be(3);
        snapshot.Items.Should().HaveCount(2);
        snapshot.Items[0].Name.Should().Be("mjölk");
        snapshot.Items[0].IsChecked.Should().BeFalse();
        snapshot.Items[1].Name.Should().Be("bröd");
        snapshot.Items[1].IsChecked.Should().BeTrue();
    }

    [Fact]
    public async Task ApplyBatchAsync_AddCheckUncheckAndLocalMappingAcrossRequests_ShouldSucceed()
    {
        var initial = await _syncService.GetSnapshotAsync();

        var batch1 = await _syncService.ApplyBatchAsync(new ShoppingListSyncBatchRequest
        {
            ClientId = "phone-1",
            DatasetId = initial.DatasetId,
            SyncEpoch = initial.SyncEpoch,
            Operations =
            [
                new ShoppingListSyncOperationDto
                {
                    OpId = "op-1",
                    Seq = 1,
                    Type = ShoppingListSyncOperationTypes.AddItem,
                    LocalItemId = "local-milk",
                    RawText = "2 l mellanmjölk"
                },
                new ShoppingListSyncOperationDto
                {
                    OpId = "op-2",
                    Seq = 2,
                    Type = ShoppingListSyncOperationTypes.SetChecked,
                    TargetLocalItemId = "local-milk",
                    DesiredChecked = true
                }
            ]
        });

        batch1.Status.Should().Be(ShoppingListSyncBatchStatuses.Ok);
        batch1.LastAcceptedClientSeq.Should().Be(2);
        batch1.ServerRevision.Should().Be(initial.ServerRevision + 1);
        batch1.Results.Should().HaveCount(2);
        batch1.Results[0].Outcome.Should().Be(ShoppingListSyncOutcomes.Applied);
        batch1.Results[0].MergedIntoExisting.Should().BeFalse();
        var serverId = batch1.Results[0].ServerItemId!.Value;
        batch1.Results[1].Outcome.Should().Be(ShoppingListSyncOutcomes.Applied);
        batch1.Results[1].ServerItemId.Should().Be(serverId);
        batch1.Snapshot!.Items.Single(x => x.Id == serverId).IsChecked.Should().BeTrue();

        // Second request targets the same localItemId across requests
        var batch2 = await _syncService.ApplyBatchAsync(new ShoppingListSyncBatchRequest
        {
            ClientId = "phone-1",
            DatasetId = initial.DatasetId,
            SyncEpoch = initial.SyncEpoch,
            Operations =
            [
                new ShoppingListSyncOperationDto
                {
                    OpId = "op-3",
                    Seq = 3,
                    Type = ShoppingListSyncOperationTypes.SetChecked,
                    TargetLocalItemId = "local-milk",
                    DesiredChecked = false
                }
            ]
        });

        batch2.LastAcceptedClientSeq.Should().Be(3);
        batch2.ServerRevision.Should().Be(batch1.ServerRevision + 1);
        batch2.Results.Single().Outcome.Should().Be(ShoppingListSyncOutcomes.Applied);
        batch2.Snapshot!.Items.Single(x => x.Id == serverId).IsChecked.Should().BeFalse();
    }

    [Fact]
    public async Task ApplyBatchAsync_DuplicateRetryAfterLostResponse_ShouldNotDoubleAddQuantities()
    {
        var initial = await _syncService.GetSnapshotAsync();
        var request = new ShoppingListSyncBatchRequest
        {
            ClientId = "phone-1",
            DatasetId = initial.DatasetId,
            SyncEpoch = initial.SyncEpoch,
            Operations =
            [
                new ShoppingListSyncOperationDto
                {
                    OpId = "op-add-flour",
                    Seq = 1,
                    Type = ShoppingListSyncOperationTypes.AddItem,
                    LocalItemId = "local-flour",
                    RawText = "500 g vetemjöl"
                }
            ]
        };

        var first = await _syncService.ApplyBatchAsync(request);
        var retry = await _syncService.ApplyBatchAsync(request);

        first.Results.Single().Outcome.Should().Be(ShoppingListSyncOutcomes.Applied);
        retry.Results.Single().Outcome.Should().Be(ShoppingListSyncOutcomes.Duplicate);
        retry.Results.Single().ServerItemId.Should().Be(first.Results.Single().ServerItemId);
        retry.Results.Single().OriginalOutcome.Should().Be(ShoppingListSyncOutcomes.Applied);
        retry.ServerRevision.Should().Be(first.ServerRevision);

        var items = await _shoppingService.GetItemsAsync();
        items.Should().ContainSingle();
        items[0].Quantity.Should().Be(500m);
    }

    [Fact]
    public async Task ApplyBatchAsync_OpIdReuseAndSequenceGaps_ShouldBeRejectedSafely()
    {
        var initial = await _syncService.GetSnapshotAsync();

        var first = await _syncService.ApplyBatchAsync(new ShoppingListSyncBatchRequest
        {
            ClientId = "phone-1",
            DatasetId = initial.DatasetId,
            SyncEpoch = initial.SyncEpoch,
            Operations =
            [
                new ShoppingListSyncOperationDto
                {
                    OpId = "op-1",
                    Seq = 1,
                    Type = ShoppingListSyncOperationTypes.AddItem,
                    LocalItemId = "local-1",
                    RawText = "smör"
                },
                new ShoppingListSyncOperationDto
                {
                    OpId = "op-3",
                    Seq = 3,
                    Type = ShoppingListSyncOperationTypes.AddItem,
                    LocalItemId = "local-3",
                    RawText = "ost"
                }
            ]
        });

        first.Results[0].Outcome.Should().Be(ShoppingListSyncOutcomes.Applied);
        first.Results[1].Outcome.Should().Be(ShoppingListSyncOutcomes.ConflictSequenceGap);
        first.LastAcceptedClientSeq.Should().Be(1);

        // Reuse op-1 with different content -> conflict_op_id_reused; then fill gap seq=2 and seq=3
        var second = await _syncService.ApplyBatchAsync(new ShoppingListSyncBatchRequest
        {
            ClientId = "phone-1",
            DatasetId = initial.DatasetId,
            SyncEpoch = initial.SyncEpoch,
            Operations =
            [
                new ShoppingListSyncOperationDto
                {
                    OpId = "op-1",
                    Seq = 1,
                    Type = ShoppingListSyncOperationTypes.AddItem,
                    LocalItemId = "local-1",
                    RawText = "grädde"
                },
                new ShoppingListSyncOperationDto
                {
                    OpId = "op-2",
                    Seq = 2,
                    Type = ShoppingListSyncOperationTypes.AddItem,
                    LocalItemId = "local-2",
                    RawText = "ägg"
                },
                new ShoppingListSyncOperationDto
                {
                    OpId = "op-3",
                    Seq = 3,
                    Type = ShoppingListSyncOperationTypes.AddItem,
                    LocalItemId = "local-3",
                    RawText = "ost"
                }
            ]
        });

        second.Results[0].Outcome.Should().Be(ShoppingListSyncOutcomes.ConflictOpIdReused);
        second.Results[1].Outcome.Should().Be(ShoppingListSyncOutcomes.Applied);
        second.Results[2].Outcome.Should().Be(ShoppingListSyncOutcomes.Applied);
        second.LastAcceptedClientSeq.Should().Be(3);

        var items = await _shoppingService.GetItemsAsync();
        items.Select(x => x.Name).Should().BeEquivalentTo(["smör", "ägg", "ost"]);
    }

    [Fact]
    public async Task ApplyBatchAsync_TwoClientsAndLastAcceptedDesiredStateWins_ShouldPreserveBoth()
    {
        var milk = await _shoppingService.AddManualItemAsync("1 l mjölk");
        var initial = await _syncService.GetSnapshotAsync();

        // Client A adds bread and checks milk
        var clientA = await _syncService.ApplyBatchAsync(new ShoppingListSyncBatchRequest
        {
            ClientId = "client-a",
            DatasetId = initial.DatasetId,
            SyncEpoch = initial.SyncEpoch,
            Operations =
            [
                new ShoppingListSyncOperationDto
                {
                    OpId = "a-1",
                    Seq = 1,
                    Type = ShoppingListSyncOperationTypes.AddItem,
                    LocalItemId = "a-bread",
                    RawText = "bröd"
                },
                new ShoppingListSyncOperationDto
                {
                    OpId = "a-2",
                    Seq = 2,
                    Type = ShoppingListSyncOperationTypes.SetChecked,
                    TargetServerItemId = milk.Id,
                    DesiredChecked = true,
                    ExpectedState = new ShoppingListSyncExpectedItemState
                    {
                        Quantity = milk.Quantity,
                        Unit = milk.Unit,
                        Name = milk.Name
                    }
                }
            ]
        });

        // Client B adds butter and unchecks milk (last accepted desired-state wins)
        var clientB = await _syncService.ApplyBatchAsync(new ShoppingListSyncBatchRequest
        {
            ClientId = "client-b",
            DatasetId = initial.DatasetId,
            SyncEpoch = initial.SyncEpoch,
            Operations =
            [
                new ShoppingListSyncOperationDto
                {
                    OpId = "b-1",
                    Seq = 1,
                    Type = ShoppingListSyncOperationTypes.AddItem,
                    LocalItemId = "b-butter",
                    RawText = "smör"
                },
                new ShoppingListSyncOperationDto
                {
                    OpId = "b-2",
                    Seq = 2,
                    Type = ShoppingListSyncOperationTypes.SetChecked,
                    TargetServerItemId = milk.Id,
                    DesiredChecked = false
                }
            ]
        });

        clientA.ServerRevision.Should().BeGreaterThan(initial.ServerRevision);
        clientB.ServerRevision.Should().BeGreaterThan(clientA.ServerRevision);

        var items = await _shoppingService.GetItemsAsync();
        items.Select(x => x.Name).Should().BeEquivalentTo(["mjölk", "bröd", "smör"]);
        items.Single(x => x.Id == milk.Id).IsChecked.Should().BeFalse();
    }

    [Fact]
    public async Task OnlineMutations_IncludingRecipeAndWeeklyMenuImports_ShouldIncrementServerRevision()
    {
        var rev0 = (await _syncService.GetSnapshotAsync()).ServerRevision;

        var recipe = await _recipeService.CreateRecipeAsync(new Recipe
        {
            Title = "Pannkakor",
            Servings = 4,
            ServingsUnit = "portioner",
            Ingredients =
            [
                new Ingredient { OrderIndex = 1, RawText = "3 dl mjölk", Quantity = 3, Unit = "dl", Name = "mjölk" }
            ],
            Instructions = [new InstructionStep { StepNumber = 1, InstructionText = "Vispa." }]
        });

        await _shoppingService.AddRecipeIngredientsAsync(recipe.Id);
        var revAfterRecipe = (await _syncService.GetSnapshotAsync()).ServerRevision;
        revAfterRecipe.Should().BeGreaterThan(rev0);

        var weekDate = new DateOnly(2026, 12, 7);
        var menu = await _weeklyMenuService.GetOrCreateWeekMenuAsync(weekDate);
        menu.Days[0].RecipeId = recipe.Id;
        menu.Days[0].Servings = 4;
        await _weeklyMenuService.SaveDraftAsync(menu);
        await _weeklyMenuService.ConfirmMenuAsync(menu);
        var preview = await _shoppingService.BuildWeeklyMenuPreviewAsync(weekDate);
        await _shoppingService.ConfirmWeeklyMenuAdditionsAsync(
            weekDate,
            preview.PreviewStamp,
            preview.Items.Select(x => x.PreviewItemKey).ToList());

        var revAfterMenu = (await _syncService.GetSnapshotAsync()).ServerRevision;
        revAfterMenu.Should().BeGreaterThan(revAfterRecipe);
    }

    [Fact]
    public async Task ApplyBatchAsync_DeletedItemAndRecreatedSameName_ShouldNotRecreateOrTargetNewItem()
    {
        var oldMilk = await _shoppingService.AddManualItemAsync("mjölk");
        var initial = await _syncService.GetSnapshotAsync();

        await _shoppingService.DeleteItemAsync(oldMilk.Id);
        var newMilk = await _shoppingService.AddManualItemAsync("mjölk");
        newMilk.Id.Should().NotBe(oldMilk.Id);

        var response = await _syncService.ApplyBatchAsync(new ShoppingListSyncBatchRequest
        {
            ClientId = "phone-1",
            DatasetId = initial.DatasetId,
            SyncEpoch = initial.SyncEpoch,
            Operations =
            [
                new ShoppingListSyncOperationDto
                {
                    OpId = "op-check-old",
                    Seq = 1,
                    Type = ShoppingListSyncOperationTypes.SetChecked,
                    TargetServerItemId = oldMilk.Id,
                    DesiredChecked = true,
                    ExpectedState = new ShoppingListSyncExpectedItemState { Name = "mjölk" }
                }
            ]
        });

        response.Results.Single().Outcome.Should().Be(ShoppingListSyncOutcomes.ConflictDeleted);
        var items = await _shoppingService.GetItemsAsync();
        items.Should().ContainSingle(x => x.Id == newMilk.Id && !x.IsChecked);
    }

    [Fact]
    public async Task ApplyBatchAsync_QuantityChangedOnServer_ShouldPreserveServerItemAndReportConflict()
    {
        var milk = await _shoppingService.AddManualItemAsync("2 dl mjölk");
        var initial = await _syncService.GetSnapshotAsync();

        // Another family member adds 3 dl mjölk on server -> total 5 dl mjölk
        await _shoppingService.AddManualItemAsync("3 dl mjölk");

        var response = await _syncService.ApplyBatchAsync(new ShoppingListSyncBatchRequest
        {
            ClientId = "phone-1",
            DatasetId = initial.DatasetId,
            SyncEpoch = initial.SyncEpoch,
            Operations =
            [
                new ShoppingListSyncOperationDto
                {
                    OpId = "op-check-older-qty",
                    Seq = 1,
                    Type = ShoppingListSyncOperationTypes.SetChecked,
                    TargetServerItemId = milk.Id,
                    DesiredChecked = true,
                    ExpectedState = new ShoppingListSyncExpectedItemState
                    {
                        Quantity = 2m,
                        Unit = "dl",
                        Name = "mjölk"
                    }
                }
            ]
        });

        response.Results.Single().Outcome.Should().Be(ShoppingListSyncOutcomes.ConflictQuantityChanged);
        var serverMilk = (await _shoppingService.GetItemsAsync()).Single(x => x.Id == milk.Id);
        serverMilk.Quantity.Should().Be(5m);
        serverMilk.IsChecked.Should().BeFalse();
    }

    [Fact]
    public async Task ApplyBatchAsync_OfflineAddedItemMergedIntoExistingAndChecked_ShouldPreserveServerItemAndReportConflict()
    {
        var existingMilk = await _shoppingService.AddManualItemAsync("2 dl mjölk");
        var initial = await _syncService.GetSnapshotAsync();

        var response = await _syncService.ApplyBatchAsync(new ShoppingListSyncBatchRequest
        {
            ClientId = "phone-1",
            DatasetId = initial.DatasetId,
            SyncEpoch = initial.SyncEpoch,
            Operations =
            [
                new ShoppingListSyncOperationDto
                {
                    OpId = "op-add-local-milk",
                    Seq = 1,
                    Type = ShoppingListSyncOperationTypes.AddItem,
                    LocalItemId = "local-milk-1",
                    RawText = "1 dl mjölk"
                },
                new ShoppingListSyncOperationDto
                {
                    OpId = "op-check-local-milk",
                    Seq = 2,
                    Type = ShoppingListSyncOperationTypes.SetChecked,
                    TargetLocalItemId = "local-milk-1",
                    DesiredChecked = true
                }
            ]
        });

        response.Results[0].Outcome.Should().Be(ShoppingListSyncOutcomes.Applied);
        response.Results[0].MergedIntoExisting.Should().BeTrue();
        response.Results[0].ServerItemId.Should().Be(existingMilk.Id);

        response.Results[1].Outcome.Should().Be(ShoppingListSyncOutcomes.ConflictMergedItem);
        response.Results[1].ServerItemId.Should().Be(existingMilk.Id);

        var serverMilk = (await _shoppingService.GetItemsAsync()).Single(x => x.Id == existingMilk.Id);
        serverMilk.Quantity.Should().Be(3m);
        serverMilk.IsChecked.Should().BeFalse();
    }

    [Fact]
    public async Task ApplyBatchAsync_OfflineAddedItemLaterMergedOnServer_ShouldDetectQuantityChangeOnCheck()
    {
        var initial = await _syncService.GetSnapshotAsync();

        var batch1 = await _syncService.ApplyBatchAsync(new ShoppingListSyncBatchRequest
        {
            ClientId = "phone-1",
            DatasetId = initial.DatasetId,
            SyncEpoch = initial.SyncEpoch,
            Operations =
            [
                new ShoppingListSyncOperationDto
                {
                    OpId = "op-1",
                    Seq = 1,
                    Type = ShoppingListSyncOperationTypes.AddItem,
                    LocalItemId = "local-milk",
                    RawText = "1 dl mjölk"
                }
            ]
        });
        var itemId = batch1.Results.Single().ServerItemId!.Value;

        // Server receives another 2 dl mjölk before client checks local-milk
        await _shoppingService.AddManualItemAsync("2 dl mjölk");

        var batch2 = await _syncService.ApplyBatchAsync(new ShoppingListSyncBatchRequest
        {
            ClientId = "phone-1",
            DatasetId = initial.DatasetId,
            SyncEpoch = initial.SyncEpoch,
            Operations =
            [
                new ShoppingListSyncOperationDto
                {
                    OpId = "op-2",
                    Seq = 2,
                    Type = ShoppingListSyncOperationTypes.SetChecked,
                    TargetLocalItemId = "local-milk",
                    DesiredChecked = true
                }
            ]
        });

        batch2.Results.Single().Outcome.Should().Be(ShoppingListSyncOutcomes.ConflictQuantityChanged);
        var serverMilk = (await _shoppingService.GetItemsAsync()).Single(x => x.Id == itemId);
        serverMilk.Quantity.Should().Be(3m);
        serverMilk.IsChecked.Should().BeFalse();
    }

    [Fact]
    public async Task ApplyBatchAsync_TransactionRollbackBeforeCommit_ShouldLeaveNoPartialStateAndAllowRetry()
    {
        var initial = await _syncService.GetSnapshotAsync();
        int notifyCount = 0;
        _notifier.OnChanged += _ => notifyCount++;

        var request = new ShoppingListSyncBatchRequest
        {
            ClientId = "phone-1",
            DatasetId = initial.DatasetId,
            SyncEpoch = initial.SyncEpoch,
            Operations =
            [
                new ShoppingListSyncOperationDto
                {
                    OpId = "op-rollback",
                    Seq = 1,
                    Type = ShoppingListSyncOperationTypes.AddItem,
                    LocalItemId = "local-sugar",
                    RawText = "1 kg socker"
                }
            ]
        };

        _syncService.BeforeCommitTestHook = () => throw new InvalidOperationException("Simulated SQLite failure");
        await Assert.ThrowsAsync<InvalidOperationException>(() => _syncService.ApplyBatchAsync(request));
        _syncService.BeforeCommitTestHook = null;

        notifyCount.Should().Be(0);
        (await _shoppingService.GetItemsAsync()).Should().BeEmpty();
        (await _syncService.GetSnapshotAsync()).ServerRevision.Should().Be(initial.ServerRevision);

        // Retry with same opId & seq succeeds cleanly
        var retry = await _syncService.ApplyBatchAsync(request);
        retry.Results.Single().Outcome.Should().Be(ShoppingListSyncOutcomes.Applied);
        notifyCount.Should().Be(1);
        (await _shoppingService.GetItemsAsync()).Should().ContainSingle(x => x.Name == "socker");
    }

    [Fact]
    public async Task ApplyBatchAsync_DatasetOrEpochMismatch_ShouldRejectWithoutMutating()
    {
        var initial = await _syncService.GetSnapshotAsync();

        var wrongDataset = await _syncService.ApplyBatchAsync(new ShoppingListSyncBatchRequest
        {
            ClientId = "phone-1",
            DatasetId = "wrong-dataset",
            SyncEpoch = initial.SyncEpoch,
            Operations =
            [
                new ShoppingListSyncOperationDto
                {
                    OpId = "op-1",
                    Seq = 1,
                    Type = ShoppingListSyncOperationTypes.AddItem,
                    LocalItemId = "local-1",
                    RawText = "smör"
                }
            ]
        });

        wrongDataset.Status.Should().Be(ShoppingListSyncBatchStatuses.IdentityMismatch);
        wrongDataset.MismatchReason.Should().Be(ShoppingListSyncMismatchReasons.DatasetMismatch);
        wrongDataset.Results.Should().BeEmpty();

        var newEpoch = await _syncService.RotateSyncEpochAsync();
        newEpoch.Should().NotBe(initial.SyncEpoch);

        var wrongEpoch = await _syncService.ApplyBatchAsync(new ShoppingListSyncBatchRequest
        {
            ClientId = "phone-1",
            DatasetId = initial.DatasetId,
            SyncEpoch = initial.SyncEpoch,
            Operations =
            [
                new ShoppingListSyncOperationDto
                {
                    OpId = "op-1",
                    Seq = 1,
                    Type = ShoppingListSyncOperationTypes.AddItem,
                    LocalItemId = "local-1",
                    RawText = "smör"
                }
            ]
        });

        wrongEpoch.Status.Should().Be(ShoppingListSyncBatchStatuses.IdentityMismatch);
        wrongEpoch.MismatchReason.Should().Be(ShoppingListSyncMismatchReasons.EpochMismatch);
        (await _shoppingService.GetItemsAsync()).Should().BeEmpty();
    }

    [Fact]
    public async Task PortableZipBackupAndRestore_ShouldExcludeSyncMetadataAndPreserveIdentities()
    {
        var milk = await _shoppingService.AddManualItemAsync("1 l mjölk");
        var initial = await _syncService.GetSnapshotAsync();

        await _syncService.ApplyBatchAsync(new ShoppingListSyncBatchRequest
        {
            ClientId = "phone-1",
            DatasetId = initial.DatasetId,
            SyncEpoch = initial.SyncEpoch,
            Operations =
            [
                new ShoppingListSyncOperationDto
                {
                    OpId = "op-1",
                    Seq = 1,
                    Type = ShoppingListSyncOperationTypes.AddItem,
                    LocalItemId = "local-bread",
                    RawText = "bröd"
                }
            ]
        });

        var beforeRestore = await _syncService.GetSnapshotAsync();
        var zipBytes = await _backupService.CreateBackupArchiveAsync();

        using (var ms = new MemoryStream(zipBytes))
        using (var archive = new ZipArchive(ms, ZipArchiveMode.Read))
        {
            var dataEntry = archive.GetEntry("data.json")!;
            using var reader = new StreamReader(dataEntry.Open());
            var json = await reader.ReadToEndAsync();
            json.Should().NotContain("SyncEpoch");
            json.Should().NotContain("DatasetId");
            json.Should().NotContain("ShoppingListSyncReceipts");
        }

        using (var restoreStream = new MemoryStream(zipBytes))
        {
            await _backupService.RestoreFromArchiveAsync(restoreStream, replaceExisting: true);
        }

        var afterRestore = await _syncService.GetSnapshotAsync();
        afterRestore.DatasetId.Should().Be(beforeRestore.DatasetId);
        afterRestore.SyncEpoch.Should().Be(beforeRestore.SyncEpoch);
        afterRestore.ServerRevision.Should().Be(beforeRestore.ServerRevision);
        afterRestore.Items.Select(x => x.Id).Should().Contain(milk.Id);
        afterRestore.Items.Select(x => x.Name).Should().BeEquivalentTo(["mjölk", "bröd"]);
    }

    [Fact]
    public async Task ShoppingListNotifier_SubscriberExceptionIsolation_ShouldNotFailSyncOrSubsequentSubscribers()
    {
        var initial = await _syncService.GetSnapshotAsync();
        int healthyCalls = 0;

        _notifier.OnChanged += _ => throw new InvalidOperationException("Broken UI circuit");
        _notifier.OnChanged += _ => healthyCalls++;

        var response = await _syncService.ApplyBatchAsync(new ShoppingListSyncBatchRequest
        {
            ClientId = "phone-1",
            DatasetId = initial.DatasetId,
            SyncEpoch = initial.SyncEpoch,
            Operations =
            [
                new ShoppingListSyncOperationDto
                {
                    OpId = "op-1",
                    Seq = 1,
                    Type = ShoppingListSyncOperationTypes.AddItem,
                    LocalItemId = "local-1",
                    RawText = "äpplen"
                }
            ]
        });

        response.Status.Should().Be(ShoppingListSyncBatchStatuses.Ok);
        response.Results.Single().Outcome.Should().Be(ShoppingListSyncOutcomes.Applied);
        healthyCalls.Should().Be(1);
    }

    [Fact]
    public async Task FreshClientWithNoLocalData_ShouldReceiveAuthoritativeSnapshotWithoutErasingServerItems()
    {
        var milk = await _shoppingService.AddManualItemAsync("2 l mjölk");
        var bread = await _shoppingService.AddManualItemAsync("bröd");
        await _shoppingService.SetCheckedAsync(bread.Id, true);

        // Fresh client with lost/uninitialized local storage initializes via snapshot
        var freshSnapshot = await _syncService.GetSnapshotAsync();
        freshSnapshot.Items.Should().HaveCount(2);

        // Even if a fresh client submits an empty operation batch (no inferred deletions),
        // existing server-side shopping items and their states remain completely intact.
        var emptyBatchResponse = await _syncService.ApplyBatchAsync(new ShoppingListSyncBatchRequest
        {
            ClientId = "fresh-browser-after-eviction",
            DatasetId = freshSnapshot.DatasetId,
            SyncEpoch = freshSnapshot.SyncEpoch,
            LastKnownServerRevision = null,
            Operations = []
        });

        emptyBatchResponse.Status.Should().Be(ShoppingListSyncBatchStatuses.Ok);
        emptyBatchResponse.ServerRevision.Should().Be(freshSnapshot.ServerRevision);
        emptyBatchResponse.Results.Should().BeEmpty();
        emptyBatchResponse.Snapshot!.Items.Should().HaveCount(2);

        var serverItems = await _shoppingService.GetItemsAsync();
        serverItems.Should().ContainSingle(x => x.Id == milk.Id && !x.IsChecked);
        serverItems.Should().ContainSingle(x => x.Id == bread.Id && x.IsChecked);
    }

    [Fact]
    public async Task ApplyBatchAsync_MissingExpectedStateOnServerCompletion_ShouldRejectAndConsumeSeqWithoutBlockingOutbox()
    {
        var milk = await _shoppingService.AddManualItemAsync("2 dl mjölk");
        var initial = await _syncService.GetSnapshotAsync();

        var response = await _syncService.ApplyBatchAsync(new ShoppingListSyncBatchRequest
        {
            ClientId = "phone-1",
            DatasetId = initial.DatasetId,
            SyncEpoch = initial.SyncEpoch,
            Operations =
            [
                new ShoppingListSyncOperationDto
                {
                    OpId = "op-missing-expected",
                    Seq = 1,
                    Type = ShoppingListSyncOperationTypes.SetChecked,
                    TargetServerItemId = milk.Id,
                    DesiredChecked = true,
                    ExpectedState = null
                },
                new ShoppingListSyncOperationDto
                {
                    OpId = "op-valid-next",
                    Seq = 2,
                    Type = ShoppingListSyncOperationTypes.AddItem,
                    LocalItemId = "local-bread",
                    RawText = "bröd"
                }
            ]
        });

        response.LastAcceptedClientSeq.Should().Be(2);
        response.Results[0].Outcome.Should().Be(ShoppingListSyncOutcomes.RejectedInvalid);
        response.Results[1].Outcome.Should().Be(ShoppingListSyncOutcomes.Applied);

        var items = await _shoppingService.GetItemsAsync();
        items.Single(x => x.Id == milk.Id).IsChecked.Should().BeFalse();
        items.Should().ContainSingle(x => x.Name == "bröd");
    }

    [Fact]
    public async Task ApplyBatchAsync_RetriedConflictAndInvalidOps_ShouldPreserveOriginalOutcomeAndNotBlockOutbox()
    {
        var milk = await _shoppingService.AddManualItemAsync("2 dl mjölk");
        var initial = await _syncService.GetSnapshotAsync();

        // Server quantity increases before client checks
        await _shoppingService.AddManualItemAsync("3 dl mjölk");

        var batch1 = new ShoppingListSyncBatchRequest
        {
            ClientId = "phone-1",
            DatasetId = initial.DatasetId,
            SyncEpoch = initial.SyncEpoch,
            Operations =
            [
                new ShoppingListSyncOperationDto
                {
                    OpId = "op-conflict",
                    Seq = 1,
                    Type = ShoppingListSyncOperationTypes.SetChecked,
                    TargetServerItemId = milk.Id,
                    DesiredChecked = true,
                    ExpectedState = new ShoppingListSyncExpectedItemState
                    {
                        Quantity = 2m,
                        Unit = "dl",
                        Name = "mjölk"
                    }
                },
                new ShoppingListSyncOperationDto
                {
                    OpId = "op-invalid",
                    Seq = 2,
                    Type = ShoppingListSyncOperationTypes.AddItem,
                    LocalItemId = "local-empty",
                    RawText = "   "
                }
            ]
        };

        var first = await _syncService.ApplyBatchAsync(batch1);
        first.LastAcceptedClientSeq.Should().Be(2);
        first.Results[0].Outcome.Should().Be(ShoppingListSyncOutcomes.ConflictQuantityChanged);
        first.Results[1].Outcome.Should().Be(ShoppingListSyncOutcomes.RejectedInvalid);

        // Retry same batch + seq=3: retries must preserve original conflict/invalid outcomes and seq=3 must succeed
        var retryWithNext = new ShoppingListSyncBatchRequest
        {
            ClientId = "phone-1",
            DatasetId = initial.DatasetId,
            SyncEpoch = initial.SyncEpoch,
            Operations =
            [
                batch1.Operations[0],
                batch1.Operations[1],
                new ShoppingListSyncOperationDto
                {
                    OpId = "op-next",
                    Seq = 3,
                    Type = ShoppingListSyncOperationTypes.AddItem,
                    LocalItemId = "local-eggs",
                    RawText = "6 st ägg"
                }
            ]
        };

        var second = await _syncService.ApplyBatchAsync(retryWithNext);
        second.LastAcceptedClientSeq.Should().Be(3);
        second.Results[0].Outcome.Should().Be(ShoppingListSyncOutcomes.Duplicate);
        second.Results[0].OriginalOutcome.Should().Be(ShoppingListSyncOutcomes.ConflictQuantityChanged);
        second.Results[1].Outcome.Should().Be(ShoppingListSyncOutcomes.Duplicate);
        second.Results[1].OriginalOutcome.Should().Be(ShoppingListSyncOutcomes.RejectedInvalid);
        second.Results[2].Outcome.Should().Be(ShoppingListSyncOutcomes.Applied);
    }

    [Fact]
    public async Task ApplyBatchAsync_AssignsMonotonicCheckedOrderInSeqOrder_AndPreservesOnNoOpAndRetry()
    {
        var item1 = await _shoppingService.AddManualItemAsync("Mjölk");
        var item2 = await _shoppingService.AddManualItemAsync("Bröd");
        var item3 = await _shoppingService.AddManualItemAsync("Smör");

        var initial = await _syncService.GetSnapshotAsync();

        var batch = new ShoppingListSyncBatchRequest
        {
            ClientId = "phone-1",
            DatasetId = initial.DatasetId,
            SyncEpoch = initial.SyncEpoch,
            Operations =
            [
                new ShoppingListSyncOperationDto
                {
                    OpId = "op-1",
                    Seq = 1,
                    Type = ShoppingListSyncOperationTypes.SetChecked,
                    TargetServerItemId = item3.Id,
                    DesiredChecked = true,
                    ExpectedState = new ShoppingListSyncExpectedItemState { Name = item3.Name }
                },
                new ShoppingListSyncOperationDto
                {
                    OpId = "op-2",
                    Seq = 2,
                    Type = ShoppingListSyncOperationTypes.SetChecked,
                    TargetServerItemId = item1.Id,
                    DesiredChecked = true,
                    ExpectedState = new ShoppingListSyncExpectedItemState { Name = item1.Name }
                },
                new ShoppingListSyncOperationDto
                {
                    OpId = "op-3",
                    Seq = 3,
                    Type = ShoppingListSyncOperationTypes.SetChecked,
                    TargetServerItemId = item3.Id,
                    DesiredChecked = false
                },
                new ShoppingListSyncOperationDto
                {
                    OpId = "op-4",
                    Seq = 4,
                    Type = ShoppingListSyncOperationTypes.SetChecked,
                    TargetServerItemId = item3.Id,
                    DesiredChecked = true,
                    ExpectedState = new ShoppingListSyncExpectedItemState { Name = item3.Name }
                }
            ]
        };

        var response = await _syncService.ApplyBatchAsync(batch);
        response.Status.Should().Be(ShoppingListSyncBatchStatuses.Ok);
        response.Snapshot.Should().NotBeNull();

        var uncheckedItems = response.Snapshot!.Items.Where(x => !x.IsChecked).ToList();
        var checkedItems = response.Snapshot!.Items.Where(x => x.IsChecked).ToList();

        uncheckedItems.Select(x => x.Id).Should().Equal(item2.Id);
        // item3 was unchecked at seq=3 and rechecked at seq=4, so item3 has higher CheckedOrder than item1
        checkedItems.Select(x => x.Id).Should().Equal(item3.Id, item1.Id);
        checkedItems[0].CheckedOrder.Should().Be(3);
        checkedItems[1].CheckedOrder.Should().Be(2);

        // No-op set_checked(true) on already checked item1 must preserve CheckedOrder=2
        var noOpBatch = new ShoppingListSyncBatchRequest
        {
            ClientId = "phone-1",
            DatasetId = initial.DatasetId,
            SyncEpoch = initial.SyncEpoch,
            Operations =
            [
                new ShoppingListSyncOperationDto
                {
                    OpId = "op-5",
                    Seq = 5,
                    Type = ShoppingListSyncOperationTypes.SetChecked,
                    TargetServerItemId = item1.Id,
                    DesiredChecked = true,
                    ExpectedState = new ShoppingListSyncExpectedItemState { Name = item1.Name }
                }
            ]
        };

        var noOpResponse = await _syncService.ApplyBatchAsync(noOpBatch);
        var checkedAfterNoOp = noOpResponse.Snapshot!.Items.Where(x => x.IsChecked).ToList();
        checkedAfterNoOp.Select(x => x.Id).Should().Equal(item3.Id, item1.Id);
        checkedAfterNoOp[1].CheckedOrder.Should().Be(2);
    }

    [Fact]
    public async Task ApplyBatchAsync_UpdateItemAndDeleteItem_ReconcileTargetLocalItemIdWithoutDuplicates()
    {
        var initial = await _syncService.GetSnapshotAsync();

        var batch = new ShoppingListSyncBatchRequest
        {
            ClientId = "phone-offline-1",
            DatasetId = initial.DatasetId,
            SyncEpoch = initial.SyncEpoch,
            Operations =
            [
                new ShoppingListSyncOperationDto
                {
                    OpId = "op-add-1",
                    Seq = 1,
                    Type = ShoppingListSyncOperationTypes.AddItem,
                    LocalItemId = "loc-1",
                    RawText = "Mjölk"
                },
                new ShoppingListSyncOperationDto
                {
                    OpId = "op-upd-2",
                    Seq = 2,
                    Type = ShoppingListSyncOperationTypes.UpdateItem,
                    TargetLocalItemId = "loc-1",
                    RawText = "2 l mjölk"
                },
                new ShoppingListSyncOperationDto
                {
                    OpId = "op-add-3",
                    Seq = 3,
                    Type = ShoppingListSyncOperationTypes.AddItem,
                    LocalItemId = "loc-2",
                    RawText = "Tillfällig vara"
                },
                new ShoppingListSyncOperationDto
                {
                    OpId = "op-del-4",
                    Seq = 4,
                    Type = ShoppingListSyncOperationTypes.DeleteItem,
                    TargetLocalItemId = "loc-2"
                }
            ]
        };

        var response = await _syncService.ApplyBatchAsync(batch);
        response.Results.Select(r => r.Outcome).Should().AllBe(ShoppingListSyncOutcomes.Applied);
        response.Snapshot!.Items.Should().HaveCount(1);
        response.Snapshot.Items[0].Quantity.Should().Be(2m);
        response.Snapshot.Items[0].Unit.Should().Be("l");
        response.Snapshot.Items[0].Name.Should().Be("mjölk");

        // Idempotent retry of delete_item returns Duplicate without error
        var retryBatch = new ShoppingListSyncBatchRequest
        {
            ClientId = "phone-offline-1",
            DatasetId = initial.DatasetId,
            SyncEpoch = initial.SyncEpoch,
            Operations = [batch.Operations[3]]
        };
        var retryResp = await _syncService.ApplyBatchAsync(retryBatch);
        retryResp.Results[0].Outcome.Should().Be(ShoppingListSyncOutcomes.Duplicate);
        retryResp.Snapshot!.Items.Should().HaveCount(1);
    }

    [Fact]
    public async Task ApplyBatchAsync_UpdateItemBeforeSetChecked_DoesNotProduceFalseConflict_SameAndSeparateBatches()
    {
        var initial = await _syncService.GetSnapshotAsync();

        // Scenario 1: Create "Test" -> rename to "Testeli" -> complete in same batch
        var sameBatch = new ShoppingListSyncBatchRequest
        {
            ClientId = "phone-seq-1",
            DatasetId = initial.DatasetId,
            SyncEpoch = initial.SyncEpoch,
            Operations =
            [
                new ShoppingListSyncOperationDto
                {
                    OpId = "seq-1",
                    Seq = 1,
                    Type = ShoppingListSyncOperationTypes.AddItem,
                    LocalItemId = "loc-test-1",
                    RawText = "Test"
                },
                new ShoppingListSyncOperationDto
                {
                    OpId = "seq-2",
                    Seq = 2,
                    Type = ShoppingListSyncOperationTypes.UpdateItem,
                    TargetLocalItemId = "loc-test-1",
                    RawText = "Testeli"
                },
                new ShoppingListSyncOperationDto
                {
                    OpId = "seq-3",
                    Seq = 3,
                    Type = ShoppingListSyncOperationTypes.SetChecked,
                    TargetLocalItemId = "loc-test-1",
                    DesiredChecked = true
                }
            ]
        };

        var resp1 = await _syncService.ApplyBatchAsync(sameBatch);
        resp1.Results.Select(r => r.Outcome).Should().AllBe(ShoppingListSyncOutcomes.Applied);
        resp1.Snapshot!.Items.Should().ContainSingle(i => i.Name == "Testeli" && i.IsChecked);

        // Scenario 2: Add "Mjölk" in batch A, update quantity/unit in batch B, then complete in batch C
        var batchA = new ShoppingListSyncBatchRequest
        {
            ClientId = "phone-seq-1",
            DatasetId = initial.DatasetId,
            SyncEpoch = initial.SyncEpoch,
            Operations =
            [
                new ShoppingListSyncOperationDto
                {
                    OpId = "seq-4",
                    Seq = 4,
                    Type = ShoppingListSyncOperationTypes.AddItem,
                    LocalItemId = "loc-milk-2",
                    RawText = "Mjölk"
                }
            ]
        };
        (await _syncService.ApplyBatchAsync(batchA)).Results[0].Outcome.Should().Be(ShoppingListSyncOutcomes.Applied);

        var batchB = new ShoppingListSyncBatchRequest
        {
            ClientId = "phone-seq-1",
            DatasetId = initial.DatasetId,
            SyncEpoch = initial.SyncEpoch,
            Operations =
            [
                new ShoppingListSyncOperationDto
                {
                    OpId = "seq-5",
                    Seq = 5,
                    Type = ShoppingListSyncOperationTypes.UpdateItem,
                    TargetLocalItemId = "loc-milk-2",
                    RawText = "2 l mjölk"
                }
            ]
        };
        (await _syncService.ApplyBatchAsync(batchB)).Results[0].Outcome.Should().Be(ShoppingListSyncOutcomes.Applied);

        var batchC = new ShoppingListSyncBatchRequest
        {
            ClientId = "phone-seq-1",
            DatasetId = initial.DatasetId,
            SyncEpoch = initial.SyncEpoch,
            Operations =
            [
                new ShoppingListSyncOperationDto
                {
                    OpId = "seq-6",
                    Seq = 6,
                    Type = ShoppingListSyncOperationTypes.SetChecked,
                    TargetLocalItemId = "loc-milk-2",
                    DesiredChecked = true
                }
            ]
        };
        var respC = await _syncService.ApplyBatchAsync(batchC);
        respC.Results[0].Outcome.Should().Be(ShoppingListSyncOutcomes.Applied);
        respC.Snapshot!.Items.Should().ContainSingle(i => i.Name == "mjölk" && i.Quantity == 2m && i.Unit == "l" && i.IsChecked);
    }

    [Fact]
    public async Task SetUrgent_MarksAndClearsUrgentFlag_AndPreservesAcrossUnrelatedEdits()
    {
        var initial = await _syncService.GetSnapshotAsync();

        // 1. New item defaults to IsUrgent = false
        var addBatch = new ShoppingListSyncBatchRequest
        {
            ClientId = "parent-a",
            DatasetId = initial.DatasetId,
            SyncEpoch = initial.SyncEpoch,
            Operations =
            [
                new ShoppingListSyncOperationDto
                {
                    OpId = "urgent-add-1",
                    Seq = 1,
                    Type = ShoppingListSyncOperationTypes.AddItem,
                    LocalItemId = "loc-milk-urgent",
                    RawText = "1 l mjölk"
                }
            ]
        };

        var addResp = await _syncService.ApplyBatchAsync(addBatch);
        addResp.Results[0].Outcome.Should().Be(ShoppingListSyncOutcomes.Applied);
        var milk = addResp.Snapshot!.Items.Should().ContainSingle(i => i.Name == "mjölk").Subject;
        milk.IsUrgent.Should().BeFalse();

        // 2. Parent A marks milk as Akut slut without modifying name/quantity/unit
        var markUrgentBatch = new ShoppingListSyncBatchRequest
        {
            ClientId = "parent-a",
            DatasetId = initial.DatasetId,
            SyncEpoch = initial.SyncEpoch,
            Operations =
            [
                new ShoppingListSyncOperationDto
                {
                    OpId = "urgent-set-1",
                    Seq = 2,
                    Type = ShoppingListSyncOperationTypes.SetUrgent,
                    TargetServerItemId = milk.Id,
                    DesiredUrgent = true
                }
            ]
        };

        var markResp = await _syncService.ApplyBatchAsync(markUrgentBatch);
        markResp.Results[0].Outcome.Should().Be(ShoppingListSyncOutcomes.Applied);
        var urgentMilk = markResp.Snapshot!.Items.Should().ContainSingle(i => i.Id == milk.Id).Subject;
        urgentMilk.IsUrgent.Should().BeTrue();
        urgentMilk.Quantity.Should().Be(1m);
        urgentMilk.Unit.Should().Be("l");
        urgentMilk.Name.Should().Be("mjölk");

        // 3. Unrelated edit (Parent B changes quantity/name) preserves IsUrgent = true
        var editBatch = new ShoppingListSyncBatchRequest
        {
            ClientId = "parent-b",
            DatasetId = initial.DatasetId,
            SyncEpoch = initial.SyncEpoch,
            Operations =
            [
                new ShoppingListSyncOperationDto
                {
                    OpId = "urgent-edit-1",
                    Seq = 1,
                    Type = ShoppingListSyncOperationTypes.UpdateItem,
                    TargetServerItemId = milk.Id,
                    RawText = "2 l mellanmjölk"
                }
            ]
        };

        var editResp = await _syncService.ApplyBatchAsync(editBatch);
        editResp.Results[0].Outcome.Should().Be(ShoppingListSyncOutcomes.Applied);
        var editedMilk = editResp.Snapshot!.Items.Should().ContainSingle(i => i.Id == milk.Id).Subject;
        editedMilk.IsUrgent.Should().BeTrue();
        editedMilk.Quantity.Should().Be(2m);
        editedMilk.Name.Should().Be("mellanmjölk");

        // 4. Parent B removes urgent flag
        var clearUrgentBatch = new ShoppingListSyncBatchRequest
        {
            ClientId = "parent-b",
            DatasetId = initial.DatasetId,
            SyncEpoch = initial.SyncEpoch,
            Operations =
            [
                new ShoppingListSyncOperationDto
                {
                    OpId = "urgent-clear-1",
                    Seq = 2,
                    Type = ShoppingListSyncOperationTypes.SetUrgent,
                    TargetServerItemId = milk.Id,
                    DesiredUrgent = false
                }
            ]
        };

        var clearResp = await _syncService.ApplyBatchAsync(clearUrgentBatch);
        clearResp.Results[0].Outcome.Should().Be(ShoppingListSyncOutcomes.Applied);
        var clearedMilk = clearResp.Snapshot!.Items.Should().ContainSingle(i => i.Id == milk.Id).Subject;
        clearedMilk.IsUrgent.Should().BeFalse();
        clearedMilk.Name.Should().Be("mellanmjölk");
    }

    [Fact]
    public async Task SetUrgent_LocalItemInSameBatch_ResolvesAndPersistsAcrossReload()
    {
        var initial = await _syncService.GetSnapshotAsync();

        var batch = new ShoppingListSyncBatchRequest
        {
            ClientId = "offline-device",
            DatasetId = initial.DatasetId,
            SyncEpoch = initial.SyncEpoch,
            Operations =
            [
                new ShoppingListSyncOperationDto
                {
                    OpId = "off-add-1",
                    Seq = 1,
                    Type = ShoppingListSyncOperationTypes.AddItem,
                    LocalItemId = "loc-bread",
                    RawText = "Bröd"
                },
                new ShoppingListSyncOperationDto
                {
                    OpId = "off-urgent-1",
                    Seq = 2,
                    Type = ShoppingListSyncOperationTypes.SetUrgent,
                    TargetLocalItemId = "loc-bread",
                    DesiredUrgent = true
                }
            ]
        };

        var resp = await _syncService.ApplyBatchAsync(batch);
        resp.Results.Select(r => r.Outcome).Should().AllBe(ShoppingListSyncOutcomes.Applied);

        // Fresh snapshot query verifies persistence
        var reloaded = await _syncService.GetSnapshotAsync();
        reloaded.Items.Should().ContainSingle(i => i.Name == "Bröd" && i.IsUrgent);
    }

    public void Dispose()
    {
        _dbFactory.Dispose();
    }
}
