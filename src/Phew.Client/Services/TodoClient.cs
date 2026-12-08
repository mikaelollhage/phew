using System.Net;
using System.Net.Http.Json;
using Phew.Core.Models;

namespace Phew.Client.Services;

public sealed class TodoApiException : Exception
{
    public HttpStatusCode StatusCode { get; }
    public string Code { get; }
    public int? ConflictingArchivedListId { get; }

    public TodoApiException(HttpStatusCode statusCode, string code, string message, int? conflictingArchivedListId = null)
        : base(message)
    {
        StatusCode = statusCode;
        Code = code;
        ConflictingArchivedListId = conflictingArchivedListId;
    }
}

public sealed class TodoClient
{
    private readonly HttpClient _http;

    public TodoClient(HttpClient http)
    {
        _http = http;
    }

    public async Task<TodoListDto> CreateListAsync(string name, CancellationToken ct = default)
    {
        using var resp = await _http.PostAsJsonAsync("/api/v1/todo/lists", new CreateTodoListRequest { Name = name }, ct);
        await EnsureSuccessOrThrowTodoErrorAsync(resp, ct);
        return (await resp.Content.ReadFromJsonAsync<TodoListDto>(ct))!;
    }

    public async Task<TodoListDto> RenameListAsync(int listId, string name, string? expectedOriginalName, long? expectedRestoreGeneration, CancellationToken ct = default)
    {
        using var resp = await _http.PutAsJsonAsync($"/api/v1/todo/lists/{listId}/rename", new RenameTodoListRequest
        {
            Name = name,
            ExpectedOriginalName = expectedOriginalName,
            ExpectedRestoreGeneration = expectedRestoreGeneration
        }, ct);
        await EnsureSuccessOrThrowTodoErrorAsync(resp, ct);
        return (await resp.Content.ReadFromJsonAsync<TodoListDto>(ct))!;
    }

    public async Task<bool> MoveListAsync(int listId, int targetIndex, long? expectedRestoreGeneration, CancellationToken ct = default)
    {
        using var resp = await _http.PostAsJsonAsync($"/api/v1/todo/lists/{listId}/move", new MoveTodoListRequest
        {
            TargetIndex = targetIndex,
            ExpectedRestoreGeneration = expectedRestoreGeneration
        }, ct);
        await EnsureSuccessOrThrowTodoErrorAsync(resp, ct);
        var result = await resp.Content.ReadFromJsonAsync<MovedResponse>(ct);
        return result?.Moved ?? false;
    }

    public async Task<TodoListDto> ArchiveListAsync(int listId, long? expectedRestoreGeneration, CancellationToken ct = default)
    {
        using var resp = await _http.PostAsJsonAsync($"/api/v1/todo/lists/{listId}/archive", new TodoRestoreGenRequest
        {
            ExpectedRestoreGeneration = expectedRestoreGeneration
        }, ct);
        await EnsureSuccessOrThrowTodoErrorAsync(resp, ct);
        return (await resp.Content.ReadFromJsonAsync<TodoListDto>(ct))!;
    }

    public async Task<TodoListDto> RestoreListAsync(int listId, long? expectedRestoreGeneration, CancellationToken ct = default)
    {
        using var resp = await _http.PostAsJsonAsync($"/api/v1/todo/lists/{listId}/restore", new TodoRestoreGenRequest
        {
            ExpectedRestoreGeneration = expectedRestoreGeneration
        }, ct);
        await EnsureSuccessOrThrowTodoErrorAsync(resp, ct);
        return (await resp.Content.ReadFromJsonAsync<TodoListDto>(ct))!;
    }

    public async Task<bool> DeleteListAsync(int listId, long? expectedRestoreGeneration, CancellationToken ct = default)
    {
        var url = expectedRestoreGeneration.HasValue
            ? $"/api/v1/todo/lists/{listId}?expectedRestoreGeneration={expectedRestoreGeneration.Value}"
            : $"/api/v1/todo/lists/{listId}";
        using var resp = await _http.DeleteAsync(url, ct);
        if (resp.StatusCode == HttpStatusCode.NotFound) return false;
        await EnsureSuccessOrThrowTodoErrorAsync(resp, ct);
        return true;
    }

    public async Task<TodoItemDto> UpdateItemAsync(
        int itemId,
        string title,
        string? notes,
        string? expectedOriginalTitle,
        string? expectedOriginalNotes,
        long? expectedRestoreGeneration,
        CancellationToken ct = default)
    {
        using var resp = await _http.PutAsJsonAsync($"/api/v1/todo/items/{itemId}", new UpdateTodoItemRequest
        {
            Title = title,
            Notes = notes,
            ExpectedOriginalTitle = expectedOriginalTitle,
            ExpectedOriginalNotes = expectedOriginalNotes,
            ExpectedRestoreGeneration = expectedRestoreGeneration
        }, ct);
        await EnsureSuccessOrThrowTodoErrorAsync(resp, ct);
        return (await resp.Content.ReadFromJsonAsync<TodoItemDto>(ct))!;
    }

    public async Task<bool> MoveItemAsync(int itemId, int targetIndex, long? expectedRestoreGeneration, CancellationToken ct = default)
    {
        using var resp = await _http.PostAsJsonAsync($"/api/v1/todo/items/{itemId}/move", new MoveTodoItemRequest
        {
            TargetIndex = targetIndex,
            ExpectedRestoreGeneration = expectedRestoreGeneration
        }, ct);
        await EnsureSuccessOrThrowTodoErrorAsync(resp, ct);
        var result = await resp.Content.ReadFromJsonAsync<MovedResponse>(ct);
        return result?.Moved ?? false;
    }

    public async Task<DeleteTodoItemResponse?> DeleteItemWithSnapshotAsync(int itemId, long? expectedRestoreGeneration, CancellationToken ct = default)
    {
        var url = expectedRestoreGeneration.HasValue
            ? $"/api/v1/todo/items/{itemId}?expectedRestoreGeneration={expectedRestoreGeneration.Value}"
            : $"/api/v1/todo/items/{itemId}";
        using var resp = await _http.DeleteAsync(url, ct);
        if (resp.StatusCode == HttpStatusCode.NotFound) return null;
        await EnsureSuccessOrThrowTodoErrorAsync(resp, ct);
        return await resp.Content.ReadFromJsonAsync<DeleteTodoItemResponse>(ct);
    }

    public async Task<bool> RestoreDeletedItemAsync(DeletedTodoSnapshotDto snapshot, CancellationToken ct = default)
    {
        using var resp = await _http.PostAsJsonAsync("/api/v1/todo/items/restore", snapshot, ct);
        await EnsureSuccessOrThrowTodoErrorAsync(resp, ct);
        var result = await resp.Content.ReadFromJsonAsync<RestoredResponse>(ct);
        return result?.Restored ?? false;
    }

    public async Task<int> ClearCompletedItemsAsync(int listId, List<int> expectedCompletedItemIds, long? expectedRestoreGeneration, CancellationToken ct = default)
    {
        using var resp = await _http.PostAsJsonAsync($"/api/v1/todo/lists/{listId}/clear-completed", new ClearCompletedTodoRequest
        {
            ExpectedCompletedItemIds = expectedCompletedItemIds,
            ExpectedRestoreGeneration = expectedRestoreGeneration
        }, ct);
        await EnsureSuccessOrThrowTodoErrorAsync(resp, ct);
        var result = await resp.Content.ReadFromJsonAsync<ClearedResponse>(ct);
        return result?.Cleared ?? 0;
    }

    public async Task<TodoItemDto> AssignItemAsync(int itemId, int? assignedFamilyMemberId, long? expectedRestoreGeneration, CancellationToken ct = default)
    {
        using var resp = await _http.PostAsJsonAsync($"/api/v1/todo/items/{itemId}/assign", new AssignTodoItemRequest
        {
            AssignedFamilyMemberId = assignedFamilyMemberId,
            ExpectedRestoreGeneration = expectedRestoreGeneration
        }, ct);
        await EnsureSuccessOrThrowTodoErrorAsync(resp, ct);
        return (await resp.Content.ReadFromJsonAsync<TodoItemDto>(ct))!;
    }

    public async Task<int> ResetListTasksAsync(int listId, long? expectedRestoreGeneration, CancellationToken ct = default)
    {
        using var resp = await _http.PostAsJsonAsync($"/api/v1/todo/lists/{listId}/reset-tasks", new TodoRestoreGenRequest
        {
            ExpectedRestoreGeneration = expectedRestoreGeneration
        }, ct);
        await EnsureSuccessOrThrowTodoErrorAsync(resp, ct);
        var result = await resp.Content.ReadFromJsonAsync<ResetResponse>(ct);
        return result?.ResetCount ?? 0;
    }

    public async Task<TodoListDto> DuplicateListAsync(int listId, string name, long? expectedRestoreGeneration, string? clientOperationId, CancellationToken ct = default)
    {
        using var resp = await _http.PostAsJsonAsync($"/api/v1/todo/lists/{listId}/duplicate", new DuplicateTodoListRequest
        {
            Name = name,
            ExpectedRestoreGeneration = expectedRestoreGeneration,
            ClientOperationId = clientOperationId
        }, ct);
        await EnsureSuccessOrThrowTodoErrorAsync(resp, ct);
        return (await resp.Content.ReadFromJsonAsync<TodoListDto>(ct))!;
    }

    private static async Task EnsureSuccessOrThrowTodoErrorAsync(HttpResponseMessage resp, CancellationToken ct)
    {
        if (resp.IsSuccessStatusCode) return;

        TodoApiErrorResponse? err = null;
        try
        {
            err = await resp.Content.ReadFromJsonAsync<TodoApiErrorResponse>(ct);
        }
        catch
        {
        }

        throw new TodoApiException(
            resp.StatusCode,
            err?.Code ?? "error",
            err?.Message ?? $"Begäran misslyckades ({(int)resp.StatusCode}).",
            err?.ConflictingArchivedListId);
    }

    private sealed class MovedResponse { public bool Moved { get; set; } }
    private sealed class RestoredResponse { public bool Restored { get; set; } }
    private sealed class ClearedResponse { public int Cleared { get; set; } }
    private sealed class ResetResponse { public int ResetCount { get; set; } }
}
