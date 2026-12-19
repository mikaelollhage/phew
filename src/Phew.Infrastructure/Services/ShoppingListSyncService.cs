using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Phew.Core.Models;
using Phew.Core.Services;
using Phew.Infrastructure.Data;

namespace Phew.Infrastructure.Services;

/// <summary>
/// Authoritative backend synchronization service for the shared shopping list (OFFLINE-1C).
/// Coordinates all mutations under <see cref="ShoppingListService"/>'s write lock and persists
/// shopping items, sync metadata, receipts, and local-to-server mappings atomically.
/// </summary>
public partial class ShoppingListSyncService
{
    private static readonly Regex SafeClientIdRegex = ClientIdRegex();

    private readonly IDbContextFactory<AppDbContext> _dbFactory;
    private readonly ShoppingListAggregator _aggregator;
    private readonly SwedishIngredientParser _ingredientParser;
    private readonly ShoppingListNotifier _notifier;
    private readonly TimeProvider _timeProvider;
    private readonly ILogger<ShoppingListSyncService> _logger;

    public ShoppingListSyncService(
        IDbContextFactory<AppDbContext> dbFactory,
        ShoppingListAggregator aggregator,
        SwedishIngredientParser ingredientParser,
        ShoppingListNotifier notifier,
        TimeProvider timeProvider,
        ILogger<ShoppingListSyncService> logger)
    {
        _dbFactory = dbFactory;
        _aggregator = aggregator;
        _ingredientParser = ingredientParser;
        _notifier = notifier;
        _timeProvider = timeProvider;
        _logger = logger;
    }

    /// <summary>
    /// Optional hook for testing transaction rollback before commit.
    /// </summary>
    public Action? BeforeCommitTestHook { get; set; }

    public async Task<ShoppingListSyncSnapshotDto> GetSnapshotAsync(CancellationToken cancellationToken = default)
    {
        await ShoppingListService.AcquireWriteLockAsync(cancellationToken);
        try
        {
            await using var db = await _dbFactory.CreateDbContextAsync(cancellationToken);
            var state = await ShoppingListSyncStateHelper.EnsureInitializedAsync(db, _timeProvider, cancellationToken);
            var items = await QueryOrderedItemsNoTrackingAsync(db, cancellationToken);
            return BuildSnapshotDto(state, items, _timeProvider.GetUtcNow());
        }
        finally
        {
            ShoppingListService.ReleaseWriteLock();
        }
    }

    public async Task<string> RotateSyncEpochAsync(CancellationToken cancellationToken = default)
    {
        await ShoppingListService.AcquireWriteLockAsync(cancellationToken);
        try
        {
            await using var db = await _dbFactory.CreateDbContextAsync(cancellationToken);
            await using var tx = await db.Database.BeginTransactionAsync(cancellationToken);
            var newEpoch = await ShoppingListSyncStateHelper.RotateSyncEpochAsync(db, _timeProvider, cancellationToken);
            await tx.CommitAsync(cancellationToken);
            return newEpoch;
        }
        finally
        {
            ShoppingListService.ReleaseWriteLock();
        }
    }

    public async Task<ShoppingListSyncBatchResponse> ApplyBatchAsync(
        ShoppingListSyncBatchRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ValidateBatchRequest(request);

        var clientId = request.ClientId.Trim();
        var datasetId = request.DatasetId.Trim();
        var syncEpoch = request.SyncEpoch.Trim();
        var now = _timeProvider.GetUtcNow();

        long? recordedNotifierVersion = null;
        ShoppingListSyncBatchResponse response;

        await ShoppingListService.AcquireWriteLockAsync(cancellationToken);
        try
        {
            await using var db = await _dbFactory.CreateDbContextAsync(cancellationToken);
            await using var tx = await db.Database.BeginTransactionAsync(cancellationToken);

            var state = await ShoppingListSyncStateHelper.EnsureInitializedAsync(db, _timeProvider, cancellationToken);
            var client = await db.ShoppingListSyncClients
                .FirstOrDefaultAsync(c => c.ClientId == clientId, cancellationToken);

            if (!string.Equals(state.DatasetId, datasetId, StringComparison.Ordinal))
            {
                _logger.LogWarning(
                    "Shopping sync rejected due to dataset mismatch for client {ClientId}.",
                    clientId);
                return BuildMismatchResponse(
                    ShoppingListSyncMismatchReasons.DatasetMismatch,
                    state,
                    client?.LastAcceptedSeq ?? 0);
            }

            if (!string.Equals(state.SyncEpoch, syncEpoch, StringComparison.Ordinal))
            {
                _logger.LogWarning(
                    "Shopping sync rejected due to epoch mismatch for client {ClientId}.",
                    clientId);
                return BuildMismatchResponse(
                    ShoppingListSyncMismatchReasons.EpochMismatch,
                    state,
                    client?.LastAcceptedSeq ?? 0);
            }

            if (client == null)
            {
                client = new ShoppingListSyncClient
                {
                    ClientId = clientId,
                    LastAcceptedSeq = 0,
                    UpdatedAtUtc = now
                };
                db.ShoppingListSyncClients.Add(client);
            }

            var trackedItems = await db.ShoppingListItems
                .OrderBy(x => x.IsChecked)
                .ThenBy(x => x.SortOrder)
                .ThenBy(x => x.CreatedAt)
                .ThenBy(x => x.Id)
                .ToListAsync(cancellationToken);

            int maxSortOrder = EnsureDeterministicSortOrder(trackedItems);
            long maxCheckedOrder = trackedItems.Count == 0 ? 0L : trackedItems.Max(x => x.CheckedOrder ?? 0L);

            var requestedOpIds = request.Operations
                .Where(o => !string.IsNullOrWhiteSpace(o.OpId))
                .Select(o => o.OpId.Trim())
                .Distinct(StringComparer.Ordinal)
                .ToList();

            var existingReceipts = requestedOpIds.Count == 0
                ? new Dictionary<string, ShoppingListSyncReceipt>(StringComparer.Ordinal)
                : await db.ShoppingListSyncReceipts
                    .Where(r => r.ClientId == clientId && requestedOpIds.Contains(r.OpId))
                    .ToDictionaryAsync(r => r.OpId, StringComparer.Ordinal, cancellationToken);

            var existingMappings = await db.ShoppingListSyncItemMappings
                .Where(m => m.ClientId == clientId)
                .ToDictionaryAsync(m => m.LocalItemId, StringComparer.Ordinal, cancellationToken);

            var results = new List<ShoppingListSyncOperationResultDto>(request.Operations.Count);
            var newReceipts = new List<ShoppingListSyncReceipt>();
            bool anyShoppingMutation = false;
            bool anySyncStateWrite = false;

            foreach (var op in request.Operations)
            {
                if (!TryValidateOperationEnvelope(op, out var envelopeError))
                {
                    results.Add(new ShoppingListSyncOperationResultDto
                    {
                        OpId = op?.OpId?.Trim() ?? string.Empty,
                        Seq = op?.Seq ?? 0,
                        Outcome = ShoppingListSyncOutcomes.RejectedInvalid,
                        Message = envelopeError
                    });
                    continue;
                }

                var opId = op!.OpId.Trim();
                var payloadHash = ComputePayloadHash(op);

                if (existingReceipts.TryGetValue(opId, out var existingReceipt))
                {
                    if (string.Equals(existingReceipt.PayloadHash, payloadHash, StringComparison.Ordinal))
                    {
                        results.Add(new ShoppingListSyncOperationResultDto
                        {
                            OpId = opId,
                            Seq = op.Seq,
                            Outcome = ShoppingListSyncOutcomes.Duplicate,
                            ServerItemId = existingReceipt.ServerItemId,
                            LocalItemId = existingReceipt.LocalItemId,
                            MergedIntoExisting = existingReceipt.MergedIntoExisting,
                            OriginalOutcome = existingReceipt.Outcome,
                            Message = "Operation already processed."
                        });
                    }
                    else
                    {
                        results.Add(new ShoppingListSyncOperationResultDto
                        {
                            OpId = opId,
                            Seq = op.Seq,
                            Outcome = ShoppingListSyncOutcomes.ConflictOpIdReused,
                            Message = "Operation ID was already used with different content."
                        });
                    }
                    continue;
                }

                var expectedNextSeq = client.LastAcceptedSeq + 1;
                if (op.Seq != expectedNextSeq)
                {
                    results.Add(new ShoppingListSyncOperationResultDto
                    {
                        OpId = opId,
                        Seq = op.Seq,
                        Outcome = ShoppingListSyncOutcomes.ConflictSequenceGap,
                        Message = $"Expected sequence {expectedNextSeq}, received {op.Seq}."
                    });
                    continue;
                }

                ShoppingListSyncOperationResultDto opResult;
                if (!TryValidateOperationPayload(op, out var payloadError))
                {
                    opResult = new ShoppingListSyncOperationResultDto
                    {
                        OpId = opId,
                        Seq = op.Seq,
                        Outcome = ShoppingListSyncOutcomes.RejectedInvalid,
                        LocalItemId = op.LocalItemId?.Trim() ?? op.TargetLocalItemId?.Trim(),
                        Message = payloadError
                    };
                }
                else
                {
                    var execResult = await ExecuteOperationAsync(
                        db,
                        trackedItems,
                        existingMappings,
                        clientId,
                        op,
                        () => ++maxSortOrder,
                        () => ++maxCheckedOrder,
                        now,
                        cancellationToken);

                    if (execResult.MutatedShoppingList)
                    {
                        anyShoppingMutation = true;
                    }

                    opResult = execResult.Result;
                }

                // Consume contiguous seq and persist receipt for all in-order operations
                // (applied, terminal conflicts, and payload-invalid ops) so retries preserve
                // their original outcome and the client outbox is never permanently blocked.
                client.LastAcceptedSeq = op.Seq;
                client.UpdatedAtUtc = now;

                var opType = (op.Type ?? string.Empty).Trim();
                if (opType.Length > 32)
                {
                    opType = opType[..32];
                }

                var receipt = new ShoppingListSyncReceipt
                {
                    ClientId = clientId,
                    OpId = opId,
                    Seq = op.Seq,
                    OperationType = opType,
                    PayloadHash = payloadHash,
                    Outcome = opResult.Outcome,
                    ServerItemId = opResult.ServerItemId,
                    LocalItemId = opResult.LocalItemId,
                    MergedIntoExisting = opResult.MergedIntoExisting,
                    ServerRevision = state.ServerRevision,
                    CreatedAtUtc = now
                };

                db.ShoppingListSyncReceipts.Add(receipt);
                existingReceipts[opId] = receipt;
                newReceipts.Add(receipt);
                anySyncStateWrite = true;

                results.Add(opResult);
            }

            BeforeCommitTestHook?.Invoke();

            if (anyShoppingMutation)
            {
                var updatedRevision = await ShoppingListSyncStateHelper.IncrementRevisionAsync(db, _timeProvider, cancellationToken);
                foreach (var receipt in newReceipts)
                {
                    receipt.ServerRevision = updatedRevision;
                }
            }

            if (anyShoppingMutation || anySyncStateWrite)
            {
                await db.SaveChangesAsync(cancellationToken);
                await tx.CommitAsync(cancellationToken);
            }
            else
            {
                await tx.RollbackAsync(cancellationToken);
            }

            if (anyShoppingMutation)
            {
                recordedNotifierVersion = _notifier.RecordChanged();
            }

            var snapshotItems = await QueryOrderedItemsNoTrackingAsync(db, cancellationToken);
            var snapshot = BuildSnapshotDto(state, snapshotItems, _timeProvider.GetUtcNow());

            _logger.LogInformation(
                "Shopping sync batch processed for client {ClientId}: {OpCount} operations, revision {ServerRevision}.",
                clientId,
                request.Operations.Count,
                state.ServerRevision);

            response = new ShoppingListSyncBatchResponse
            {
                ContractVersion = ShoppingListSyncProtocol.CurrentContractVersion,
                Status = ShoppingListSyncBatchStatuses.Ok,
                DatasetId = state.DatasetId,
                SyncEpoch = state.SyncEpoch,
                ServerRevision = state.ServerRevision,
                LastAcceptedClientSeq = client.LastAcceptedSeq,
                Results = results,
                Snapshot = snapshot
            };
        }
        finally
        {
            ShoppingListService.ReleaseWriteLock();
        }

        if (recordedNotifierVersion.HasValue)
        {
            _notifier.PublishChanged(
                recordedNotifierVersion.Value,
                ex => _logger.LogWarning(ex, "ShoppingListNotifier subscriber failed after sync commit."));
        }

        return response;
    }

    private async Task<(ShoppingListSyncOperationResultDto Result, bool MutatedShoppingList, string Outcome)> ExecuteOperationAsync(
        AppDbContext db,
        List<ShoppingListItem> trackedItems,
        Dictionary<string, ShoppingListSyncItemMapping> mappingsByLocalId,
        string clientId,
        ShoppingListSyncOperationDto op,
        Func<int> nextSortOrder,
        Func<long> nextCheckedOrder,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        var opId = op.OpId.Trim();

        if (string.Equals(op.Type, ShoppingListSyncOperationTypes.AddItem, StringComparison.Ordinal))
        {
            var localItemId = op.LocalItemId!.Trim();
            if (mappingsByLocalId.ContainsKey(localItemId))
            {
                return (new ShoppingListSyncOperationResultDto
                {
                    OpId = opId,
                    Seq = op.Seq,
                    Outcome = ShoppingListSyncOutcomes.RejectedInvalid,
                    LocalItemId = localItemId,
                    Message = "LocalItemId is already mapped for this client."
                }, false, ShoppingListSyncOutcomes.RejectedInvalid);
            }

            var normalizedText = NormalizeWhitespace(op.RawText!);
            var parsed = _ingredientParser.Parse(normalizedText);
            var incoming = _aggregator.CreateFromRecipeIngredient(parsed, baseServings: 1, targetServings: 1, recipeId: null);
            incoming.CreatedAt = now;

            var targetItem = _aggregator.MergeSingleItem(trackedItems, incoming, out var mergedIntoExisting);
            if (targetItem == null)
            {
                return (new ShoppingListSyncOperationResultDto
                {
                    OpId = opId,
                    Seq = op.Seq,
                    Outcome = ShoppingListSyncOutcomes.RejectedInvalid,
                    LocalItemId = localItemId,
                    Message = "Item text could not be parsed into a valid shopping item."
                }, false, ShoppingListSyncOutcomes.RejectedInvalid);
            }

            if (!mergedIntoExisting && targetItem.Id == 0)
            {
                targetItem.SortOrder = nextSortOrder();
                db.ShoppingListItems.Add(targetItem);
                await db.SaveChangesAsync(cancellationToken);
            }

            var mapping = new ShoppingListSyncItemMapping
            {
                ClientId = clientId,
                LocalItemId = localItemId,
                ServerItemId = targetItem.Id,
                MergedIntoExisting = mergedIntoExisting,
                InitialQuantity = targetItem.Quantity,
                InitialQuantityMax = targetItem.QuantityMax,
                InitialUnit = targetItem.Unit,
                InitialName = targetItem.Name,
                CreatedAtUtc = now
            };

            db.ShoppingListSyncItemMappings.Add(mapping);
            mappingsByLocalId[localItemId] = mapping;

            return (new ShoppingListSyncOperationResultDto
            {
                OpId = opId,
                Seq = op.Seq,
                Outcome = ShoppingListSyncOutcomes.Applied,
                ServerItemId = targetItem.Id,
                LocalItemId = localItemId,
                MergedIntoExisting = mergedIntoExisting
            }, true, ShoppingListSyncOutcomes.Applied);
        }

        if (string.Equals(op.Type, ShoppingListSyncOperationTypes.UpdateItem, StringComparison.Ordinal))
        {
            var (targetItem, targetErr) = ResolveTargetItem(trackedItems, mappingsByLocalId, op, opId);
            if (targetErr != null)
            {
                return (targetErr, false, targetErr.Outcome);
            }

            if (targetItem == null)
            {
                return (new ShoppingListSyncOperationResultDto
                {
                    OpId = opId,
                    Seq = op.Seq,
                    Outcome = ShoppingListSyncOutcomes.ConflictDeleted,
                    ServerItemId = op.TargetServerItemId,
                    LocalItemId = op.TargetLocalItemId?.Trim(),
                    Message = "Target item no longer exists on the server."
                }, false, ShoppingListSyncOutcomes.ConflictDeleted);
            }

            var normalizedText = NormalizeWhitespace(op.RawText!);
            var parsed = _ingredientParser.Parse(normalizedText);
            var updatedValues = _aggregator.CreateFromRecipeIngredient(parsed, baseServings: 1, targetServings: 1, recipeId: null);
            if (string.IsNullOrWhiteSpace(updatedValues.Name))
            {
                return (new ShoppingListSyncOperationResultDto
                {
                    OpId = opId,
                    Seq = op.Seq,
                    Outcome = ShoppingListSyncOutcomes.RejectedInvalid,
                    ServerItemId = targetItem.Id,
                    LocalItemId = op.TargetLocalItemId?.Trim(),
                    Message = "Item text could not be parsed into a valid shopping item."
                }, false, ShoppingListSyncOutcomes.RejectedInvalid);
            }

            targetItem.Quantity = updatedValues.Quantity;
            targetItem.QuantityMax = updatedValues.QuantityMax;
            targetItem.Unit = updatedValues.Unit;
            targetItem.Name = updatedValues.Name;

            if (!string.IsNullOrWhiteSpace(op.TargetLocalItemId) &&
                mappingsByLocalId.TryGetValue(op.TargetLocalItemId.Trim(), out var targetMapping))
            {
                targetMapping.InitialQuantity = targetItem.Quantity;
                targetMapping.InitialQuantityMax = targetItem.QuantityMax;
                targetMapping.InitialUnit = targetItem.Unit;
                targetMapping.InitialName = targetItem.Name;
            }

            return (new ShoppingListSyncOperationResultDto
            {
                OpId = opId,
                Seq = op.Seq,
                Outcome = ShoppingListSyncOutcomes.Applied,
                ServerItemId = targetItem.Id,
                LocalItemId = op.TargetLocalItemId?.Trim()
            }, true, ShoppingListSyncOutcomes.Applied);
        }

        if (string.Equals(op.Type, ShoppingListSyncOperationTypes.DeleteItem, StringComparison.Ordinal))
        {
            var (targetItem, targetErr) = ResolveTargetItem(trackedItems, mappingsByLocalId, op, opId);
            if (targetErr != null)
            {
                // If add_item never created a mapping (e.g. failed terminally), idempotently treat delete_item as applied
                // so a deleted local item never blocks the queue or resurrects.
                if (string.Equals(targetErr.Outcome, ShoppingListSyncOutcomes.ConflictMissingMapping, StringComparison.Ordinal))
                {
                    return (new ShoppingListSyncOperationResultDto
                    {
                        OpId = opId,
                        Seq = op.Seq,
                        Outcome = ShoppingListSyncOutcomes.Applied,
                        LocalItemId = op.TargetLocalItemId?.Trim()
                    }, false, ShoppingListSyncOutcomes.Applied);
                }
                return (targetErr, false, targetErr.Outcome);
            }

            if (targetItem == null)
            {
                return (new ShoppingListSyncOperationResultDto
                {
                    OpId = opId,
                    Seq = op.Seq,
                    Outcome = ShoppingListSyncOutcomes.Applied,
                    ServerItemId = op.TargetServerItemId,
                    LocalItemId = op.TargetLocalItemId?.Trim()
                }, false, ShoppingListSyncOutcomes.Applied);
            }

            var removedId = targetItem.Id;
            trackedItems.Remove(targetItem);
            db.ShoppingListItems.Remove(targetItem);

            return (new ShoppingListSyncOperationResultDto
            {
                OpId = opId,
                Seq = op.Seq,
                Outcome = ShoppingListSyncOutcomes.Applied,
                ServerItemId = removedId,
                LocalItemId = op.TargetLocalItemId?.Trim()
            }, true, ShoppingListSyncOutcomes.Applied);
        }

        if (string.Equals(op.Type, ShoppingListSyncOperationTypes.SetUrgent, StringComparison.Ordinal))
        {
            var (targetItem, targetErr) = ResolveTargetItem(trackedItems, mappingsByLocalId, op, opId);
            if (targetErr != null)
            {
                return (targetErr, false, targetErr.Outcome);
            }

            if (targetItem == null)
            {
                return (new ShoppingListSyncOperationResultDto
                {
                    OpId = opId,
                    Seq = op.Seq,
                    Outcome = ShoppingListSyncOutcomes.ConflictDeleted,
                    ServerItemId = op.TargetServerItemId,
                    LocalItemId = op.TargetLocalItemId?.Trim(),
                    Message = "Target shopping item no longer exists on the server."
                }, false, ShoppingListSyncOutcomes.ConflictDeleted);
            }

            var desiredUrgent = op.DesiredUrgent!.Value;
            bool urgentChanged = targetItem.IsUrgent != desiredUrgent;
            if (urgentChanged)
            {
                targetItem.IsUrgent = desiredUrgent;
            }

            return (new ShoppingListSyncOperationResultDto
            {
                OpId = opId,
                Seq = op.Seq,
                Outcome = ShoppingListSyncOutcomes.Applied,
                ServerItemId = targetItem.Id,
                LocalItemId = op.TargetLocalItemId?.Trim()
            }, urgentChanged, ShoppingListSyncOutcomes.Applied);
        }

        // set_checked
        var desiredChecked = op.DesiredChecked!.Value;
        ShoppingListItem? serverItem;
        ShoppingListSyncItemMapping? resolvedMapping = null;
        string? targetLocalId = null;

        if (!string.IsNullOrWhiteSpace(op.TargetLocalItemId))
        {
            targetLocalId = op.TargetLocalItemId.Trim();
            if (!mappingsByLocalId.TryGetValue(targetLocalId, out resolvedMapping))
            {
                return (new ShoppingListSyncOperationResultDto
                {
                    OpId = opId,
                    Seq = op.Seq,
                    Outcome = ShoppingListSyncOutcomes.ConflictMissingMapping,
                    LocalItemId = targetLocalId,
                    Message = "No server mapping exists for the target local item."
                }, false, ShoppingListSyncOutcomes.ConflictMissingMapping);
            }

            serverItem = trackedItems.FirstOrDefault(x => x.Id == resolvedMapping.ServerItemId);
        }
        else
        {
            serverItem = trackedItems.FirstOrDefault(x => x.Id == op.TargetServerItemId!.Value);
        }

        if (serverItem == null)
        {
            return (new ShoppingListSyncOperationResultDto
            {
                OpId = opId,
                Seq = op.Seq,
                Outcome = ShoppingListSyncOutcomes.ConflictDeleted,
                ServerItemId = resolvedMapping?.ServerItemId ?? op.TargetServerItemId,
                LocalItemId = targetLocalId,
                Message = "Target shopping item no longer exists on the server."
            }, false, ShoppingListSyncOutcomes.ConflictDeleted);
        }

        if (resolvedMapping != null)
        {
            if (resolvedMapping.MergedIntoExisting && (desiredChecked || serverItem.IsChecked))
            {
                return (new ShoppingListSyncOperationResultDto
                {
                    OpId = opId,
                    Seq = op.Seq,
                    Outcome = ShoppingListSyncOutcomes.ConflictMergedItem,
                    ServerItemId = serverItem.Id,
                    LocalItemId = targetLocalId,
                    MergedIntoExisting = true,
                    Message = "Locally added item merged into an existing server item; manual review required before changing completion."
                }, false, ShoppingListSyncOutcomes.ConflictMergedItem);
            }

            if (desiredChecked &&
                !AreItemQuantitiesEquivalent(
                    resolvedMapping.InitialQuantity,
                    resolvedMapping.InitialQuantityMax,
                    resolvedMapping.InitialUnit,
                    resolvedMapping.InitialName,
                    serverItem))
            {
                return (new ShoppingListSyncOperationResultDto
                {
                    OpId = opId,
                    Seq = op.Seq,
                    Outcome = ShoppingListSyncOutcomes.ConflictQuantityChanged,
                    ServerItemId = serverItem.Id,
                    LocalItemId = targetLocalId,
                    Message = "Server item quantity changed after local creation; completion was not applied."
                }, false, ShoppingListSyncOutcomes.ConflictQuantityChanged);
            }
        }
        else if (desiredChecked)
        {
            if (op.ExpectedState == null)
            {
                return (new ShoppingListSyncOperationResultDto
                {
                    OpId = opId,
                    Seq = op.Seq,
                    Outcome = ShoppingListSyncOutcomes.RejectedInvalid,
                    ServerItemId = serverItem.Id,
                    Message = "expectedState is required when completing an existing server item."
                }, false, ShoppingListSyncOutcomes.RejectedInvalid);
            }

            if (!AreItemQuantitiesEquivalent(
                    op.ExpectedState.Quantity,
                    op.ExpectedState.QuantityMax,
                    op.ExpectedState.Unit,
                    op.ExpectedState.Name,
                    serverItem))
            {
                return (new ShoppingListSyncOperationResultDto
                {
                    OpId = opId,
                    Seq = op.Seq,
                    Outcome = ShoppingListSyncOutcomes.ConflictQuantityChanged,
                    ServerItemId = serverItem.Id,
                    Message = "Server item quantity changed since client snapshot; completion was not applied."
                }, false, ShoppingListSyncOutcomes.ConflictQuantityChanged);
            }
        }

        bool changed = serverItem.IsChecked != desiredChecked;
        if (changed)
        {
            serverItem.IsChecked = desiredChecked;
            serverItem.CheckedOrder = desiredChecked ? nextCheckedOrder() : null;
        }

        return (new ShoppingListSyncOperationResultDto
        {
            OpId = opId,
            Seq = op.Seq,
            Outcome = ShoppingListSyncOutcomes.Applied,
            ServerItemId = serverItem.Id,
            LocalItemId = targetLocalId
        }, changed, ShoppingListSyncOutcomes.Applied);
    }

    private static bool AreItemQuantitiesEquivalent(
        decimal? expectedQuantity,
        decimal? expectedQuantityMax,
        string? expectedUnit,
        string? expectedName,
        ShoppingListItem current)
    {
        if (expectedQuantity != current.Quantity || expectedQuantityMax != current.QuantityMax)
        {
            return false;
        }

        var normExpectedUnit = string.IsNullOrWhiteSpace(expectedUnit) ? null : expectedUnit.Trim();
        var normCurrentUnit = string.IsNullOrWhiteSpace(current.Unit) ? null : current.Unit.Trim();
        if (!string.Equals(normExpectedUnit, normCurrentUnit, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        if (!string.IsNullOrWhiteSpace(expectedName))
        {
            var normExpectedName = expectedName.Trim();
            var normCurrentName = current.Name.Trim();
            if (!string.Equals(normExpectedName, normCurrentName, StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }
        }

        return true;
    }

    private static void ValidateBatchRequest(ShoppingListSyncBatchRequest request)
    {
        if (request.ContractVersion != ShoppingListSyncProtocol.CurrentContractVersion)
        {
            throw new ArgumentException($"Unsupported contractVersion '{request.ContractVersion}'.", nameof(request));
        }

        if (string.IsNullOrWhiteSpace(request.ClientId) ||
            request.ClientId.Trim().Length > ShoppingListSyncProtocol.MaxClientIdLength ||
            !SafeClientIdRegex.IsMatch(request.ClientId.Trim()))
        {
            throw new ArgumentException("Invalid clientId.", nameof(request));
        }

        if (string.IsNullOrWhiteSpace(request.DatasetId) ||
            request.DatasetId.Trim().Length > ShoppingListSyncProtocol.MaxIdentityTokenLength)
        {
            throw new ArgumentException("Invalid datasetId.", nameof(request));
        }

        if (string.IsNullOrWhiteSpace(request.SyncEpoch) ||
            request.SyncEpoch.Trim().Length > ShoppingListSyncProtocol.MaxIdentityTokenLength)
        {
            throw new ArgumentException("Invalid syncEpoch.", nameof(request));
        }

        if (request.Operations == null)
        {
            throw new ArgumentException("Operations collection is required.", nameof(request));
        }

        if (request.Operations.Count > ShoppingListSyncProtocol.MaxOperationsPerBatch)
        {
            throw new ArgumentException(
                $"Maximum {ShoppingListSyncProtocol.MaxOperationsPerBatch} operations allowed per batch.",
                nameof(request));
        }
    }

    private static bool TryValidateOperationEnvelope(ShoppingListSyncOperationDto? op, out string? error)
    {
        if (op == null)
        {
            error = "Operation entry cannot be null.";
            return false;
        }

        if (string.IsNullOrWhiteSpace(op.OpId) || op.OpId.Trim().Length > ShoppingListSyncProtocol.MaxOpIdLength)
        {
            error = "opId is required and must not exceed 100 characters.";
            return false;
        }

        if (op.Seq < 1)
        {
            error = "seq must be a positive integer.";
            return false;
        }

        error = null;
        return true;
    }

    private static bool TryValidateOperationPayload(ShoppingListSyncOperationDto op, out string? error)
    {
        if (string.Equals(op.Type, ShoppingListSyncOperationTypes.AddItem, StringComparison.Ordinal))
        {
            if (string.IsNullOrWhiteSpace(op.LocalItemId) ||
                op.LocalItemId.Trim().Length > ShoppingListSyncProtocol.MaxLocalItemIdLength)
            {
                error = "localItemId is required for add_item and must not exceed 100 characters.";
                return false;
            }

            if (string.IsNullOrWhiteSpace(op.RawText))
            {
                error = "rawText is required for add_item.";
                return false;
            }

            var normalized = NormalizeWhitespace(op.RawText);
            if (normalized.Length > ShoppingListSyncProtocol.MaxRawTextLength)
            {
                error = $"rawText must not exceed {ShoppingListSyncProtocol.MaxRawTextLength} characters.";
                return false;
            }

            error = null;
            return true;
        }

        if (string.Equals(op.Type, ShoppingListSyncOperationTypes.SetChecked, StringComparison.Ordinal))
        {
            if (!op.DesiredChecked.HasValue)
            {
                error = "desiredChecked is required for set_checked.";
                return false;
            }

            bool hasServerId = op.TargetServerItemId.HasValue;
            bool hasLocalId = !string.IsNullOrWhiteSpace(op.TargetLocalItemId);
            if (hasServerId == hasLocalId)
            {
                error = "Exactly one of targetServerItemId or targetLocalItemId must be provided.";
                return false;
            }

            if (hasServerId && op.TargetServerItemId!.Value <= 0)
            {
                error = "targetServerItemId must be positive.";
                return false;
            }

            if (hasLocalId && op.TargetLocalItemId!.Trim().Length > ShoppingListSyncProtocol.MaxLocalItemIdLength)
            {
                error = "targetLocalItemId must not exceed 100 characters.";
                return false;
            }

            if (hasServerId && op.DesiredChecked.Value && op.ExpectedState == null)
            {
                error = "expectedState is required when completing an existing server item.";
                return false;
            }

            error = null;
            return true;
        }

        if (string.Equals(op.Type, ShoppingListSyncOperationTypes.UpdateItem, StringComparison.Ordinal))
        {
            if (!TryValidateTargetIdentifier(op, out error))
            {
                return false;
            }

            if (string.IsNullOrWhiteSpace(op.RawText))
            {
                error = "rawText is required for update_item.";
                return false;
            }

            var normalized = NormalizeWhitespace(op.RawText);
            if (normalized.Length > ShoppingListSyncProtocol.MaxRawTextLength)
            {
                error = $"rawText must not exceed {ShoppingListSyncProtocol.MaxRawTextLength} characters.";
                return false;
            }

            error = null;
            return true;
        }

        if (string.Equals(op.Type, ShoppingListSyncOperationTypes.SetUrgent, StringComparison.Ordinal))
        {
            if (!op.DesiredUrgent.HasValue)
            {
                error = "desiredUrgent is required for set_urgent.";
                return false;
            }

            return TryValidateTargetIdentifier(op, out error);
        }

        if (string.Equals(op.Type, ShoppingListSyncOperationTypes.DeleteItem, StringComparison.Ordinal))
        {
            return TryValidateTargetIdentifier(op, out error);
        }

        error = $"Unsupported operation type '{op.Type}'.";
        return false;
    }

    private static bool TryValidateTargetIdentifier(ShoppingListSyncOperationDto op, out string? error)
    {
        bool hasServerId = op.TargetServerItemId.HasValue;
        bool hasLocalId = !string.IsNullOrWhiteSpace(op.TargetLocalItemId);
        if (hasServerId == hasLocalId)
        {
            error = "Exactly one of targetServerItemId or targetLocalItemId must be provided.";
            return false;
        }

        if (hasServerId && op.TargetServerItemId!.Value <= 0)
        {
            error = "targetServerItemId must be positive.";
            return false;
        }

        if (hasLocalId && op.TargetLocalItemId!.Trim().Length > ShoppingListSyncProtocol.MaxLocalItemIdLength)
        {
            error = "targetLocalItemId must not exceed 100 characters.";
            return false;
        }

        error = null;
        return true;
    }

    private static (ShoppingListItem? Item, ShoppingListSyncOperationResultDto? Error) ResolveTargetItem(
        List<ShoppingListItem> trackedItems,
        Dictionary<string, ShoppingListSyncItemMapping> mappingsByLocalId,
        ShoppingListSyncOperationDto op,
        string opId)
    {
        if (!string.IsNullOrWhiteSpace(op.TargetLocalItemId))
        {
            var targetLocalId = op.TargetLocalItemId.Trim();
            if (!mappingsByLocalId.TryGetValue(targetLocalId, out var resolvedMapping))
            {
                return (null, new ShoppingListSyncOperationResultDto
                {
                    OpId = opId,
                    Seq = op.Seq,
                    Outcome = ShoppingListSyncOutcomes.ConflictMissingMapping,
                    LocalItemId = targetLocalId,
                    Message = "No server mapping exists for the target local item."
                });
            }

            return (trackedItems.FirstOrDefault(x => x.Id == resolvedMapping.ServerItemId), null);
        }

        return (trackedItems.FirstOrDefault(x => x.Id == op.TargetServerItemId!.Value), null);
    }

    private static string ComputePayloadHash(ShoppingListSyncOperationDto op)
    {
        var sb = new StringBuilder();
        sb.Append(op.Seq.ToString(CultureInfo.InvariantCulture)).Append('|');
        sb.Append((op.Type ?? string.Empty).Trim()).Append('|');
        sb.Append(op.LocalItemId?.Trim() ?? string.Empty).Append('|');
        sb.Append(op.RawText != null ? NormalizeWhitespace(op.RawText) : string.Empty).Append('|');
        sb.Append(op.TargetServerItemId?.ToString(CultureInfo.InvariantCulture) ?? string.Empty).Append('|');
        sb.Append(op.TargetLocalItemId?.Trim() ?? string.Empty).Append('|');
        sb.Append(op.DesiredChecked.HasValue ? (op.DesiredChecked.Value ? "1" : "0") : string.Empty).Append('|');
        sb.Append(op.DesiredUrgent.HasValue ? (op.DesiredUrgent.Value ? "1" : "0") : string.Empty).Append('|');
        if (op.ExpectedState != null)
        {
            sb.Append(op.ExpectedState.Quantity?.ToString(CultureInfo.InvariantCulture) ?? string.Empty).Append('|');
            sb.Append(op.ExpectedState.QuantityMax?.ToString(CultureInfo.InvariantCulture) ?? string.Empty).Append('|');
            sb.Append(op.ExpectedState.Unit?.Trim() ?? string.Empty).Append('|');
            sb.Append(op.ExpectedState.Name?.Trim() ?? string.Empty);
        }

        var bytes = SHA256.HashData(Encoding.UTF8.GetBytes(sb.ToString()));
        return Convert.ToHexString(bytes);
    }

    private static string NormalizeWhitespace(string raw)
    {
        return string.Join(' ', raw.Trim().Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
    }

    private static int EnsureDeterministicSortOrder(List<ShoppingListItem> trackedExisting)
    {
        int maxSortOrder = trackedExisting.Count == 0 ? 0 : trackedExisting.Max(x => x.SortOrder);
        if (trackedExisting.Any(x => x.SortOrder <= 0))
        {
            int seq = 0;
            foreach (var existing in trackedExisting
                .OrderBy(x => x.SortOrder <= 0 ? int.MaxValue : x.SortOrder)
                .ThenBy(x => x.CreatedAt)
                .ThenBy(x => x.Id))
            {
                seq++;
                if (existing.SortOrder <= 0)
                {
                    existing.SortOrder = Math.Max(seq, maxSortOrder + 1);
                }

                if (existing.SortOrder > maxSortOrder)
                {
                    maxSortOrder = existing.SortOrder;
                }
            }
        }

        return maxSortOrder;
    }

    private static async Task<List<ShoppingListItem>> QueryOrderedItemsNoTrackingAsync(
        AppDbContext db,
        CancellationToken cancellationToken)
    {
        return await db.ShoppingListItems
            .AsNoTracking()
            .OrderBy(x => x.IsChecked)
            .ThenByDescending(x => x.IsChecked ? (x.CheckedOrder ?? 0L) : 0L)
            .ThenBy(x => x.SortOrder)
            .ThenBy(x => x.CreatedAt)
            .ThenBy(x => x.Id)
            .ToListAsync(cancellationToken);
    }

    private static ShoppingListSyncSnapshotDto BuildSnapshotDto(
        ShoppingListSyncState state,
        List<ShoppingListItem> items,
        DateTimeOffset now)
    {
        return new ShoppingListSyncSnapshotDto
        {
            ContractVersion = ShoppingListSyncProtocol.CurrentContractVersion,
            DatasetId = state.DatasetId,
            SyncEpoch = state.SyncEpoch,
            ServerRevision = state.ServerRevision,
            GeneratedAtUtc = now,
            Items = items.Select(x => new ShoppingListSyncItemDto
            {
                Id = x.Id,
                DisplayText = string.IsNullOrWhiteSpace(x.RawText) ? x.Name : x.RawText,
                Name = x.Name,
                Quantity = x.Quantity,
                QuantityMax = x.QuantityMax,
                Unit = x.Unit,
                Comment = x.Comment,
                Department = x.Department,
                IsChecked = x.IsChecked,
                IsUrgent = x.IsUrgent,
                CheckedOrder = x.CheckedOrder,
                SortOrder = x.SortOrder,
                CreatedAtUtc = x.CreatedAt
            }).ToList()
        };
    }

    private static ShoppingListSyncBatchResponse BuildMismatchResponse(
        string reason,
        ShoppingListSyncState state,
        long lastAcceptedSeq)
    {
        return new ShoppingListSyncBatchResponse
        {
            ContractVersion = ShoppingListSyncProtocol.CurrentContractVersion,
            Status = ShoppingListSyncBatchStatuses.IdentityMismatch,
            MismatchReason = reason,
            DatasetId = state.DatasetId,
            SyncEpoch = state.SyncEpoch,
            ServerRevision = state.ServerRevision,
            LastAcceptedClientSeq = lastAcceptedSeq,
            Results = [],
            Snapshot = null
        };
    }

    [GeneratedRegex(@"^[a-zA-Z0-9._-]+$")]
    private static partial Regex ClientIdRegex();
}
