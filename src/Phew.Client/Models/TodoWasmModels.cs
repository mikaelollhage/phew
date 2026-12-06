using Phew.Core.Models;

namespace Phew.Client.Models;

public sealed class TodoWasmStateDto
{
    public bool HasSnapshot { get; set; }
    public long Version { get; set; }
    public long RestoreGeneration { get; set; }
    public int PendingCount { get; set; }
    public bool IsSyncing { get; set; }
    public bool BrowserOnline { get; set; } = true;
    public bool ServerReachable { get; set; } = true;
    public bool HasConflict { get; set; }
    public string? ConflictMessage { get; set; }
    public string? LastError { get; set; }
    public string? LastSyncedAt { get; set; }
    public List<TodoConflictReviewDto> Conflicts { get; set; } = new();
    public List<TodoListDto> Lists { get; set; } = new();
}

public sealed class TodoConflictReviewDto
{
    public string ReviewId { get; set; } = string.Empty;
    public string OpType { get; set; } = string.Empty;
    public int TodoListId { get; set; }
    public int? ItemId { get; set; }
    public string? Title { get; set; }
    public string? Notes { get; set; }
    public bool? IsCompleted { get; set; }
    public int StatusCode { get; set; }
    public string Message { get; set; } = string.Empty;
}
