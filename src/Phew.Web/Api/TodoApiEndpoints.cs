using Phew.Core.Models;
using Phew.Infrastructure.Services;

namespace Phew.Web.Api;

public static class TodoApiEndpoints
{
    public static void MapTodoApiEndpoints(this WebApplication app)
    {
        var group = app.MapGroup("/api/v1/todo");

        group.MapGet("/snapshot", async (
            HttpContext httpContext,
            TodoService todoService,
            CancellationToken ct) =>
        {
            ApiSecurityHelpers.SetNoStoreHeaders(httpContext.Response);
            var lists = await todoService.GetAllListsAsync(includeArchived: true, ct);
            return Results.Ok(new TodoSnapshotDto
            {
                Version = todoService.CurrentVersion,
                RestoreGeneration = todoService.CurrentRestoreGeneration,
                Lists = lists.Select(MapList).ToList()
            });
        });

        group.MapPost("/lists", async (
            CreateTodoListRequest request,
            TodoService todoService,
            CancellationToken ct) =>
        {
            try
            {
                var created = await todoService.CreateListAsync(request.Name, ct);
                return Results.Ok(MapList(created));
            }
            catch (Exception ex)
            {
                return await MapTodoExceptionAsync(ex, request.Name, todoService, ct);
            }
        }).RequireSameOrigin();

        group.MapPut("/lists/{id:int}/rename", async (
            int id,
            RenameTodoListRequest request,
            TodoService todoService,
            CancellationToken ct) =>
        {
            try
            {
                var updated = await todoService.RenameListAsync(
                    id,
                    request.Name,
                    request.ExpectedOriginalName,
                    request.ExpectedRestoreGeneration,
                    ct);
                return Results.Ok(MapList(updated));
            }
            catch (Exception ex)
            {
                return await MapTodoExceptionAsync(ex, request.Name, todoService, ct);
            }
        }).RequireSameOrigin();

        group.MapPost("/lists/{id:int}/move", async (
            int id,
            MoveTodoListRequest request,
            TodoService todoService,
            CancellationToken ct) =>
        {
            try
            {
                var moved = await todoService.MoveListAsync(id, request.TargetIndex, request.ExpectedRestoreGeneration, ct);
                return Results.Ok(new { moved });
            }
            catch (Exception ex)
            {
                return await MapTodoExceptionAsync(ex, null, todoService, ct);
            }
        }).RequireSameOrigin();

        group.MapPost("/lists/{id:int}/archive", async (
            int id,
            TodoRestoreGenRequest? request,
            TodoService todoService,
            CancellationToken ct) =>
        {
            try
            {
                var archived = await todoService.ArchiveListAsync(id, request?.ExpectedRestoreGeneration, ct);
                return Results.Ok(MapList(archived));
            }
            catch (Exception ex)
            {
                return await MapTodoExceptionAsync(ex, null, todoService, ct);
            }
        }).RequireSameOrigin();

        group.MapPost("/lists/{id:int}/restore", async (
            int id,
            TodoRestoreGenRequest? request,
            TodoService todoService,
            CancellationToken ct) =>
        {
            try
            {
                var restored = await todoService.RestoreListAsync(id, request?.ExpectedRestoreGeneration, ct);
                return Results.Ok(MapList(restored));
            }
            catch (Exception ex)
            {
                return await MapTodoExceptionAsync(ex, null, todoService, ct);
            }
        }).RequireSameOrigin();

        group.MapDelete("/lists/{id:int}", async (
            int id,
            long? expectedRestoreGeneration,
            TodoService todoService,
            CancellationToken ct) =>
        {
            try
            {
                var deleted = await todoService.DeleteListAsync(id, expectedRestoreGeneration, ct);
                return deleted ? Results.Ok(new { deleted = true }) : Results.NotFound();
            }
            catch (Exception ex)
            {
                return await MapTodoExceptionAsync(ex, null, todoService, ct);
            }
        }).RequireSameOrigin();

        group.MapPost("/items", async (
            AddTodoItemRequest request,
            TodoService todoService,
            CancellationToken ct) =>
        {
            try
            {
                var created = await todoService.AddItemAsync(
                    request.TodoListId,
                    request.Title,
                    request.Notes,
                    request.ExpectedRestoreGeneration,
                    ct,
                    request.ClientOperationId);
                return Results.Ok(MapItem(created));
            }
            catch (Exception ex)
            {
                return await MapTodoExceptionAsync(ex, null, todoService, ct);
            }
        }).RequireSameOrigin();

        group.MapPut("/items/{id:int}", async (
            int id,
            UpdateTodoItemRequest request,
            TodoService todoService,
            CancellationToken ct) =>
        {
            try
            {
                var updated = request.ExpectedOriginalTitle != null
                    ? await todoService.UpdateItemAsync(
                        id,
                        request.Title,
                        request.Notes,
                        request.ExpectedOriginalTitle,
                        request.ExpectedOriginalNotes,
                        request.ExpectedRestoreGeneration,
                        ct)
                    : await todoService.UpdateItemAsync(
                        id,
                        request.Title,
                        request.Notes,
                        ct);
                return Results.Ok(MapItem(updated));
            }
            catch (Exception ex)
            {
                return await MapTodoExceptionAsync(ex, null, todoService, ct);
            }
        }).RequireSameOrigin();

        group.MapPost("/items/{id:int}/completed", async (
            int id,
            SetTodoItemCompletedRequest request,
            TodoService todoService,
            CancellationToken ct) =>
        {
            try
            {
                var updated = await todoService.SetItemCompletedAsync(
                    id,
                    request.IsCompleted,
                    request.ExpectedRestoreGeneration,
                    ct);
                return Results.Ok(MapItem(updated));
            }
            catch (Exception ex)
            {
                return await MapTodoExceptionAsync(ex, null, todoService, ct);
            }
        }).RequireSameOrigin();

        group.MapPost("/items/{id:int}/move", async (
            int id,
            MoveTodoItemRequest request,
            TodoService todoService,
            CancellationToken ct) =>
        {
            try
            {
                var moved = await todoService.MoveItemAsync(
                    id,
                    request.TargetIndex,
                    request.ExpectedRestoreGeneration,
                    ct);
                return Results.Ok(new { moved });
            }
            catch (Exception ex)
            {
                return await MapTodoExceptionAsync(ex, null, todoService, ct);
            }
        }).RequireSameOrigin();

        group.MapDelete("/items/{id:int}", async (
            int id,
            long? expectedRestoreGeneration,
            TodoService todoService,
            CancellationToken ct) =>
        {
            try
            {
                var snapshot = await todoService.DeleteItemWithSnapshotAsync(id, expectedRestoreGeneration, ct);
                if (snapshot == null)
                {
                    return Results.NotFound();
                }

                return Results.Ok(new DeleteTodoItemResponse
                {
                    Deleted = true,
                    Snapshot = new DeletedTodoSnapshotDto
                    {
                        OriginalItemId = snapshot.OriginalItemId,
                        TodoListId = snapshot.TodoListId,
                        Title = snapshot.Title,
                        Notes = snapshot.Notes,
                        IsCompleted = snapshot.IsCompleted,
                        CompletedAt = snapshot.CompletedAt,
                        SortOrder = snapshot.SortOrder,
                        CreatedAt = snapshot.CreatedAt,
                        UpdatedAt = snapshot.UpdatedAt,
                        RestoreGeneration = snapshot.RestoreGeneration,
                        ListArchiveEpoch = snapshot.ListArchiveEpoch
                    }
                });
            }
            catch (Exception ex)
            {
                return await MapTodoExceptionAsync(ex, null, todoService, ct);
            }
        }).RequireSameOrigin();

        group.MapPost("/items/restore", async (
            DeletedTodoSnapshotDto dto,
            TodoService todoService,
            CancellationToken ct) =>
        {
            var snapshot = new DeletedTodoItemSnapshot(
                dto.OriginalItemId,
                dto.TodoListId,
                dto.Title,
                dto.Notes,
                dto.IsCompleted,
                dto.CompletedAt,
                dto.SortOrder,
                dto.CreatedAt,
                dto.UpdatedAt,
                dto.RestoreGeneration,
                dto.ListArchiveEpoch);

            var restored = await todoService.RestoreDeletedItemAsync(snapshot, ct);
            return Results.Ok(new { restored = restored != null, item = restored != null ? MapItem(restored) : null });
        }).RequireSameOrigin();

        group.MapPost("/lists/{id:int}/clear-completed", async (
            int id,
            ClearCompletedTodoRequest request,
            TodoService todoService,
            CancellationToken ct) =>
        {
            try
            {
                var cleared = await todoService.ClearCompletedItemsAsync(
                    id,
                    request.ExpectedCompletedItemIds,
                    request.ExpectedRestoreGeneration,
                    ct);
                return Results.Ok(new { cleared });
            }
            catch (Exception ex)
            {
                return await MapTodoExceptionAsync(ex, null, todoService, ct);
            }
        }).RequireSameOrigin();
    }

    private static TodoListDto MapList(TodoList list) => new()
    {
        Id = list.Id,
        Name = list.Name,
        SortOrder = list.SortOrder,
        IsArchived = list.IsArchived,
        ArchivedAt = list.ArchivedAt,
        CreatedAt = list.CreatedAt,
        UpdatedAt = list.UpdatedAt,
        Items = (list.Items ?? [])
            .OrderBy(i => i.IsCompleted)
            .ThenBy(i => i.SortOrder)
            .ThenBy(i => i.Id)
            .Select(MapItem)
            .ToList()
    };

    private static TodoItemDto MapItem(TodoItem item) => new()
    {
        Id = item.Id,
        TodoListId = item.TodoListId,
        Title = item.Title,
        Notes = item.Notes,
        IsCompleted = item.IsCompleted,
        CompletedAt = item.CompletedAt,
        SortOrder = item.SortOrder,
        CreatedAt = item.CreatedAt,
        UpdatedAt = item.UpdatedAt
    };

    private static async Task<IResult> MapTodoExceptionAsync(
        Exception ex,
        string? candidateName,
        TodoService todoService,
        CancellationToken ct)
    {
        if (ex is ArgumentException argEx)
        {
            return Results.BadRequest(new TodoApiErrorResponse
            {
                Code = "validation_error",
                Message = argEx.Message
            });
        }

        if (ex is KeyNotFoundException notFoundEx)
        {
            return Results.NotFound(new TodoApiErrorResponse
            {
                Code = "not_found",
                Message = notFoundEx.Message
            });
        }

        if (ex is InvalidOperationException invEx)
        {
            int? conflictingArchivedId = null;
            if (!string.IsNullOrWhiteSpace(candidateName) &&
                string.Equals(invEx.Message, TodoService.ArchivedDuplicateListNameMessage, StringComparison.Ordinal))
            {
                var all = await todoService.GetAllListsAsync(includeArchived: true, ct);
                conflictingArchivedId = all
                    .FirstOrDefault(l => l.IsArchived && TodoService.AreListNamesEquivalent(l.Name, candidateName))
                    ?.Id;
            }

            return Results.Conflict(new TodoApiErrorResponse
            {
                Code = "conflict",
                Message = invEx.Message,
                ConflictingArchivedListId = conflictingArchivedId
            });
        }

        throw ex;
    }
}
