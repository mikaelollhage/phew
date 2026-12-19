namespace Phew.Core.Models;

public static class ShoppingListSyncProtocol
{
    public const int CurrentContractVersion = 1;
    public const int MaxOperationsPerBatch = 50;
    public const int MaxClientIdLength = 100;
    public const int MaxOpIdLength = 100;
    public const int MaxLocalItemIdLength = 100;
    public const int MaxIdentityTokenLength = 64;
    public const int MaxRawTextLength = 200;
    public const int MaxRequestBodyBytes = 64 * 1024;
}

public static class ShoppingListSyncOperationTypes
{
    public const string AddItem = "add_item";
    public const string SetChecked = "set_checked";
    public const string SetUrgent = "set_urgent";
    public const string UpdateItem = "update_item";
    public const string DeleteItem = "delete_item";
}

public static class ShoppingListSyncBatchStatuses
{
    public const string Ok = "ok";
    public const string IdentityMismatch = "identity_mismatch";
}

public static class ShoppingListSyncMismatchReasons
{
    public const string DatasetMismatch = "dataset_mismatch";
    public const string EpochMismatch = "epoch_mismatch";
}

public static class ShoppingListSyncOutcomes
{
    public const string Applied = "applied";
    public const string Duplicate = "duplicate";
    public const string ConflictOpIdReused = "conflict_op_id_reused";
    public const string ConflictSequenceGap = "conflict_sequence_gap";
    public const string ConflictDeleted = "conflict_deleted";
    public const string ConflictQuantityChanged = "conflict_quantity_changed";
    public const string ConflictMergedItem = "conflict_merged_item";
    public const string ConflictMissingMapping = "conflict_missing_mapping";
    public const string RejectedInvalid = "rejected_invalid";
}

public sealed class ShoppingListSyncSnapshotDto
{
    public int ContractVersion { get; set; } = ShoppingListSyncProtocol.CurrentContractVersion;
    public string DatasetId { get; set; } = string.Empty;
    public string SyncEpoch { get; set; } = string.Empty;
    public long ServerRevision { get; set; }
    public DateTimeOffset GeneratedAtUtc { get; set; }
    public List<ShoppingListSyncItemDto> Items { get; set; } = new();
}

public sealed class ShoppingListSyncItemDto
{
    public int Id { get; set; }
    public string DisplayText { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public decimal? Quantity { get; set; }
    public decimal? QuantityMax { get; set; }
    public string? Unit { get; set; }
    public string? Comment { get; set; }
    public string? Department { get; set; }
    public bool IsChecked { get; set; }
    public bool IsUrgent { get; set; }
    public long? CheckedOrder { get; set; }
    public int SortOrder { get; set; }
    public DateTimeOffset CreatedAtUtc { get; set; }
}

public sealed class ShoppingListSyncExpectedItemState
{
    public decimal? Quantity { get; set; }
    public decimal? QuantityMax { get; set; }
    public string? Unit { get; set; }
    public string? Name { get; set; }
}

public sealed class ShoppingListSyncOperationDto
{
    public string OpId { get; set; } = string.Empty;
    public long Seq { get; set; }
    public string Type { get; set; } = string.Empty;
    public string? LocalItemId { get; set; }
    public string? RawText { get; set; }
    public int? TargetServerItemId { get; set; }
    public string? TargetLocalItemId { get; set; }
    public bool? DesiredChecked { get; set; }
    public bool? DesiredUrgent { get; set; }
    public ShoppingListSyncExpectedItemState? ExpectedState { get; set; }
}

public sealed class ShoppingListSyncBatchRequest
{
    public int ContractVersion { get; set; } = ShoppingListSyncProtocol.CurrentContractVersion;
    public string ClientId { get; set; } = string.Empty;
    public string DatasetId { get; set; } = string.Empty;
    public string SyncEpoch { get; set; } = string.Empty;
    public long? LastKnownServerRevision { get; set; }
    public List<ShoppingListSyncOperationDto> Operations { get; set; } = new();
}

public sealed class ShoppingListSyncOperationResultDto
{
    public string OpId { get; set; } = string.Empty;
    public long Seq { get; set; }
    public string Outcome { get; set; } = string.Empty;
    public int? ServerItemId { get; set; }
    public string? LocalItemId { get; set; }
    public bool? MergedIntoExisting { get; set; }
    public string? OriginalOutcome { get; set; }
    public string? Message { get; set; }
}

public sealed class ShoppingListSyncBatchResponse
{
    public int ContractVersion { get; set; } = ShoppingListSyncProtocol.CurrentContractVersion;
    public string Status { get; set; } = ShoppingListSyncBatchStatuses.Ok;
    public string? MismatchReason { get; set; }
    public string DatasetId { get; set; } = string.Empty;
    public string SyncEpoch { get; set; } = string.Empty;
    public long ServerRevision { get; set; }
    public long LastAcceptedClientSeq { get; set; }
    public List<ShoppingListSyncOperationResultDto> Results { get; set; } = new();
    public ShoppingListSyncSnapshotDto? Snapshot { get; set; }
}
