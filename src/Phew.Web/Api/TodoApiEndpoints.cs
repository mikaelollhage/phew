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
                        AssignedFamilyMemberId = snapshot.AssignedFamilyMemberId,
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
                dto.ListArchiveEpoch,
                dto.AssignedFamilyMemberId);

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

        group.MapPost("/items/{id:int}/assign", async (
            int id,
            AssignTodoItemRequest request,
            TodoService todoService,
            CancellationToken ct) =>
        {
            try
            {
                var updated = await todoService.AssignItemAsync(
                    id,
                    request.AssignedFamilyMemberId,
                    request.ExpectedRestoreGeneration,
                    ct);
                return Results.Ok(MapItem(updated));
            }
            catch (Exception ex)
            {
                return await MapTodoExceptionAsync(ex, null, todoService, ct);
            }
        }).RequireSameOrigin();

        group.MapPost("/lists/{id:int}/reset-tasks", async (
            int id,
            TodoRestoreGenRequest? request,
            TodoService todoService,
            CancellationToken ct) =>
        {
            try
            {
                var resetCount = await todoService.ResetListTasksAsync(id, request?.ExpectedRestoreGeneration, ct);
                return Results.Ok(new { resetCount });
            }
            catch (Exception ex)
            {
                return await MapTodoExceptionAsync(ex, null, todoService, ct);
            }
        }).RequireSameOrigin();

        group.MapPost("/lists/{id:int}/duplicate", async (
            int id,
            DuplicateTodoListRequest request,
            TodoService todoService,
            CancellationToken ct) =>
        {
            try
            {
                var duplicated = await todoService.DuplicateListAsync(
                    id,
                    request.Name,
                    request.ExpectedRestoreGeneration,
                    request.ClientOperationId,
                    ct);
                return Results.Ok(MapList(duplicated));
            }
            catch (Exception ex)
            {
                return await MapTodoExceptionAsync(ex, request.Name, todoService, ct);
            }
        }).RequireSameOrigin();

        group.MapPost("/sync/operations", async (
            HttpContext httpContext,
            TodoSyncBatchRequest request,
            TodoService todoService,
            CancellationToken ct) =>
        {
            ApiSecurityHelpers.SetNoStoreHeaders(httpContext.Response);
            var ops = request.Operations ?? [];
            if (ops.Count > TodoSyncBatchRequest.MaxOperationsPerBatch)
            {
                return Results.BadRequest(new TodoApiErrorResponse
                {
                    Code = "batch_too_large",
                    Message = $"Högst {TodoSyncBatchRequest.MaxOperationsPerBatch} operationer per synkbatch."
                });
            }

            var localToServerId = new Dictionary<string, int>(StringComparer.Ordinal);
            var results = new List<TodoSyncOperationResultDto>(ops.Count);

            foreach (var op in ops)
            {
                try
                {
                    if (string.Equals(op.Type, "add_item", StringComparison.Ordinal))
                    {
                        var created = await todoService.AddItemAsync(
                            op.TodoListId,
                            op.Title ?? string.Empty,
                            op.Notes,
                            op.ExpectedRestoreGeneration,
                            ct,
                            op.OpId);
                        if (!string.IsNullOrWhiteSpace(op.LocalItemId))
                        {
                            localToServerId[op.LocalItemId] = created.Id;
                        }
                        results.Add(new TodoSyncOperationResultDto
                        {
                            OpId = op.OpId,
                            Status = "applied",
                            StatusCode = 200,
                            LocalItemId = op.LocalItemId,
                            ServerItemId = created.Id
                        });
                    }
                    else if (string.Equals(op.Type, "update_item", StringComparison.Ordinal))
                    {
                        var targetId = !string.IsNullOrWhiteSpace(op.LocalItemId) && localToServerId.TryGetValue(op.LocalItemId, out var mapped)
                            ? mapped
                            : op.ItemId;
                        if (!targetId.HasValue)
                        {
                            results.Add(new TodoSyncOperationResultDto
                            {
                                OpId = op.OpId,
                                Status = "rejected",
                                StatusCode = 409,
                                Message = "En offline-redigering kunde inte synkroniseras eftersom den skapade uppgiften avvisades."
                            });
                            continue;
                        }

                        await todoService.UpdateItemAsync(targetId.Value, op.Title ?? string.Empty, op.Notes, ct);
                        results.Add(new TodoSyncOperationResultDto
                        {
                            OpId = op.OpId,
                            Status = "applied",
                            StatusCode = 200,
                            LocalItemId = op.LocalItemId,
                            ServerItemId = targetId.Value
                        });
                    }
                    else if (string.Equals(op.Type, "set_completed", StringComparison.Ordinal))
                    {
                        var targetId = !string.IsNullOrWhiteSpace(op.LocalItemId) && localToServerId.TryGetValue(op.LocalItemId, out var mapped)
                            ? mapped
                            : op.ItemId;
                        if (!targetId.HasValue)
                        {
                            results.Add(new TodoSyncOperationResultDto
                            {
                                OpId = op.OpId,
                                Status = "rejected",
                                StatusCode = 409,
                                Message = "En offline-avbockning kunde inte synkroniseras eftersom den skapade uppgiften avvisades."
                            });
                            continue;
                        }

                        await todoService.SetItemCompletedAsync(targetId.Value, op.IsCompleted ?? false, op.ExpectedRestoreGeneration, ct);
                        results.Add(new TodoSyncOperationResultDto
                        {
                            OpId = op.OpId,
                            Status = "applied",
                            StatusCode = 200,
                            LocalItemId = op.LocalItemId,
                            ServerItemId = targetId.Value
                        });
                    }
                    else if (string.Equals(op.Type, "delete_item", StringComparison.Ordinal))
                    {
                        var targetId = !string.IsNullOrWhiteSpace(op.LocalItemId) && localToServerId.TryGetValue(op.LocalItemId, out var mapped)
                            ? mapped
                            : op.ItemId;
                        if (targetId.HasValue)
                        {
                            await todoService.DeleteItemWithSnapshotAsync(targetId.Value, op.ExpectedRestoreGeneration, ct);
                        }
                        results.Add(new TodoSyncOperationResultDto
                        {
                            OpId = op.OpId,
                            Status = "applied",
                            StatusCode = 200,
                            LocalItemId = op.LocalItemId,
                            ServerItemId = targetId
                        });
                    }
                    else
                    {
                        results.Add(new TodoSyncOperationResultDto
                        {
                            OpId = op.OpId,
                            Status = "rejected",
                            StatusCode = 400,
                            Message = $"Okänd operationstyp: {op.Type}"
                        });
                    }
                }
                catch (ArgumentException argEx)
                {
                    results.Add(new TodoSyncOperationResultDto
                    {
                        OpId = op.OpId,
                        Status = "rejected",
                        StatusCode = 400,
                        Message = argEx.Message
                    });
                }
                catch (KeyNotFoundException notFoundEx)
                {
                    if (string.Equals(op.Type, "update_item", StringComparison.Ordinal) ||
                        string.Equals(op.Type, "delete_item", StringComparison.Ordinal))
                    {
                        results.Add(new TodoSyncOperationResultDto
                        {
                            OpId = op.OpId,
                            Status = "applied",
                            StatusCode = 404,
                            LocalItemId = op.LocalItemId
                        });
                    }
                    else
                    {
                        results.Add(new TodoSyncOperationResultDto
                        {
                            OpId = op.OpId,
                            Status = "rejected",
                            StatusCode = 404,
                            Message = notFoundEx.Message
                        });
                    }
                }
                catch (InvalidOperationException invEx)
                {
                    results.Add(new TodoSyncOperationResultDto
                    {
                        OpId = op.OpId,
                        Status = "rejected",
                        StatusCode = 409,
                        Message = invEx.Message
                    });
                }
            }

            var lists = await todoService.GetAllListsAsync(includeArchived: true, ct);
            return Results.Ok(new TodoSyncBatchResponse
            {
                Results = results,
                Snapshot = new TodoSnapshotDto
                {
                    Version = todoService.CurrentVersion,
                    RestoreGeneration = todoService.CurrentRestoreGeneration,
                    Lists = lists.Select(MapList).ToList()
                }
            });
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
        AssignedFamilyMemberId = item.AssignedFamilyMemberId,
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
