namespace Phew.Core.Models;

public sealed class TodoItemDto
{
    public int Id { get; set; }
    public int TodoListId { get; set; }
    public string Title { get; set; } = string.Empty;
    public string? Notes { get; set; }
    public bool IsCompleted { get; set; }
    public DateTimeOffset? CompletedAt { get; set; }
    public int SortOrder { get; set; }
    public int? AssignedFamilyMemberId { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
    public bool IsLocalOnly { get; set; }
    public bool IsOfflinePending { get; set; }
    public string? LocalItemId { get; set; }
    public bool CanMutateLocally { get; set; }
}

public sealed class TodoListDto
{
    public int Id { get; set; }
    public string Name { get; set; } = string.Empty;
    public int SortOrder { get; set; }
    public bool IsArchived { get; set; }
    public DateTimeOffset? ArchivedAt { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
    public List<TodoItemDto> Items { get; set; } = new();
}

public sealed class TodoSnapshotDto
{
    public long Version { get; set; }
    public long RestoreGeneration { get; set; }
    public List<TodoListDto> Lists { get; set; } = new();
}

public sealed class CreateTodoListRequest
{
    public string Name { get; set; } = string.Empty;
}

public sealed class RenameTodoListRequest
{
    public string Name { get; set; } = string.Empty;
    public string? ExpectedOriginalName { get; set; }
    public long? ExpectedRestoreGeneration { get; set; }
}

public sealed class MoveTodoListRequest
{
    public int TargetIndex { get; set; }
    public long? ExpectedRestoreGeneration { get; set; }
}

public sealed class DuplicateTodoListRequest
{
    public string Name { get; set; } = string.Empty;
    public long? ExpectedRestoreGeneration { get; set; }
    public string? ClientOperationId { get; set; }
}

public sealed class AssignTodoItemRequest
{
    public int? AssignedFamilyMemberId { get; set; }
    public long? ExpectedRestoreGeneration { get; set; }
}

public sealed class TodoRestoreGenRequest
{
    public long? ExpectedRestoreGeneration { get; set; }
}

public sealed class AddTodoItemRequest
{
    public int TodoListId { get; set; }
    public string Title { get; set; } = string.Empty;
    public string? Notes { get; set; }
    public long? ExpectedRestoreGeneration { get; set; }
    public string? ClientOperationId { get; set; }
}

public sealed class UpdateTodoItemRequest
{
    public string Title { get; set; } = string.Empty;
    public string? Notes { get; set; }
    public string? ExpectedOriginalTitle { get; set; }
    public string? ExpectedOriginalNotes { get; set; }
    public long? ExpectedRestoreGeneration { get; set; }
}

public sealed class SetTodoItemCompletedRequest
{
    public bool IsCompleted { get; set; }
    public long? ExpectedRestoreGeneration { get; set; }
}

public sealed class MoveTodoItemRequest
{
    public int TargetIndex { get; set; }
    public long? ExpectedRestoreGeneration { get; set; }
}

public sealed class ClearCompletedTodoRequest
{
    public List<int> ExpectedCompletedItemIds { get; set; } = new();
    public long? ExpectedRestoreGeneration { get; set; }
}

public sealed class DeletedTodoSnapshotDto
{
    public int OriginalItemId { get; set; }
    public int TodoListId { get; set; }
    public string Title { get; set; } = string.Empty;
    public string? Notes { get; set; }
    public bool IsCompleted { get; set; }
    public DateTimeOffset? CompletedAt { get; set; }
    public int SortOrder { get; set; }
    public int? AssignedFamilyMemberId { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
    public long RestoreGeneration { get; set; }
    public long ListArchiveEpoch { get; set; }
}

public sealed class DeleteTodoItemResponse
{
    public bool Deleted { get; set; }
    public DeletedTodoSnapshotDto? Snapshot { get; set; }
}

public sealed class TodoApiErrorResponse
{
    public string Code { get; set; } = string.Empty;
    public string Message { get; set; } = string.Empty;
    public int? ConflictingArchivedListId { get; set; }
}

public sealed class TodoSyncBatchRequest
{
    public const int MaxOperationsPerBatch = 50;
    public List<TodoSyncOperationDto> Operations { get; set; } = new();
}

public sealed class TodoSyncOperationDto
{
    public string OpId { get; set; } = string.Empty;
    public string Type { get; set; } = string.Empty;
    public int TodoListId { get; set; }
    public int? ItemId { get; set; }
    public string? LocalItemId { get; set; }
    public string? Title { get; set; }
    public string? Notes { get; set; }
    public bool? IsCompleted { get; set; }
    public long? ExpectedRestoreGeneration { get; set; }
}

public sealed class TodoSyncOperationResultDto
{
    public string OpId { get; set; } = string.Empty;
    public string Status { get; set; } = string.Empty; // "applied" | "rejected"
    public int StatusCode { get; set; }
    public string? Message { get; set; }
    public string? LocalItemId { get; set; }
    public int? ServerItemId { get; set; }
}

public sealed class TodoSyncBatchResponse
{
    public List<TodoSyncOperationResultDto> Results { get; set; } = new();
    public TodoSnapshotDto Snapshot { get; set; } = new();
}
