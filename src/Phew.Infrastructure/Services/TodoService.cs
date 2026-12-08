using Microsoft.EntityFrameworkCore;
using Phew.Core.Models;
using Phew.Core.Services;
using Phew.Infrastructure.Data;

namespace Phew.Infrastructure.Services;

public sealed class DeletedTodoItemSnapshot
{
    private bool _isConsumed;

    public DeletedTodoItemSnapshot(
        int OriginalItemId,
        int TodoListId,
        string Title,
        string? Notes,
        bool IsCompleted,
        DateTimeOffset? CompletedAt,
        int SortOrder,
        DateTimeOffset CreatedAt,
        DateTimeOffset UpdatedAt,
        long RestoreGeneration,
        long ListArchiveEpoch = 0,
        int? AssignedFamilyMemberId = null)
    {
        this.OriginalItemId = OriginalItemId;
        this.TodoListId = TodoListId;
        this.Title = Title;
        this.Notes = Notes;
        this.IsCompleted = IsCompleted;
        this.CompletedAt = CompletedAt;
        this.SortOrder = SortOrder;
        this.CreatedAt = CreatedAt;
        this.UpdatedAt = UpdatedAt;
        this.RestoreGeneration = RestoreGeneration;
        this.ListArchiveEpoch = ListArchiveEpoch;
        this.AssignedFamilyMemberId = AssignedFamilyMemberId;
    }

    public int OriginalItemId { get; }
    public int TodoListId { get; }
    public string Title { get; }
    public string? Notes { get; }
    public bool IsCompleted { get; }
    public DateTimeOffset? CompletedAt { get; }
    public int SortOrder { get; }
    public DateTimeOffset CreatedAt { get; }
    public DateTimeOffset UpdatedAt { get; }
    public long RestoreGeneration { get; }
    public long ListArchiveEpoch { get; }
    public int? AssignedFamilyMemberId { get; }

    internal bool IsConsumed => _isConsumed;

    internal void MarkConsumed() => _isConsumed = true;
}

public class TodoService
{
    public const string ActiveDuplicateListNameMessage = "Det finns redan en lista med det namnet.";
    public const string ArchivedDuplicateListNameMessage = "Det finns redan en arkiverad lista med det namnet.";
    public const string ListEditConflictMessage = "Listan har ändrats på en annan enhet. Läs in den senaste versionen innan du sparar igen.";
    public const string ItemEditConflictMessage = "Uppgiften har ändrats på en annan enhet. Läs in den senaste versionen innan du sparar igen.";
    public const string StaleRestoreGenerationMessage = "Säkerhetskopian återställdes nyligen. Läs in listan igen och försök på nytt.";

    private static readonly SemaphoreSlim WriteLock = new(1, 1);

    private readonly IDbContextFactory<AppDbContext> _dbFactory;
    private readonly TodoNotifier _notifier;
    private readonly TimeProvider _timeProvider;

    public TodoService(
        IDbContextFactory<AppDbContext> dbFactory,
        TodoNotifier? notifier = null,
        TimeProvider? timeProvider = null)
    {
        _dbFactory = dbFactory;
        _notifier = notifier ?? new TodoNotifier();
        _timeProvider = timeProvider ?? TimeProvider.System;
    }

    public TodoNotifier Notifier => _notifier;
    public long CurrentVersion => _notifier.Version;
    public long CurrentRestoreGeneration => _notifier.RestoreGeneration;
    public long GetListArchiveEpoch(int listId) => _notifier.GetListArchiveEpoch(listId);

    internal static Task AcquireWriteLockAsync(CancellationToken cancellationToken = default) =>
        WriteLock.WaitAsync(cancellationToken);

    internal static void ReleaseWriteLock() =>
        WriteLock.Release();

    public static bool AreListNamesEquivalent(string? nameA, string? nameB)
    {
        if (string.IsNullOrWhiteSpace(nameA) || string.IsNullOrWhiteSpace(nameB))
        {
            return false;
        }

        return string.Equals(nameA.Trim(), nameB.Trim(), StringComparison.OrdinalIgnoreCase);
    }

    public event Action<long>? OnChanged
    {
        add => _notifier.OnChanged += value;
        remove => _notifier.OnChanged -= value;
    }

    public async Task<List<TodoList>> GetAllListsAsync(
        bool includeArchived = true,
        CancellationToken cancellationToken = default)
    {
        await using var db = await _dbFactory.CreateDbContextAsync(cancellationToken);

        IQueryable<TodoList> query = db.TodoLists
            .AsNoTracking()
            .Include(l => l.Items.OrderBy(i => i.SortOrder).ThenBy(i => i.Id));

        if (!includeArchived)
        {
            query = query.Where(l => !l.IsArchived);
        }

        var lists = await query.ToListAsync(cancellationToken);

        return lists
            .OrderBy(l => l.IsArchived)
            .ThenBy(l => l.IsArchived ? 0 : l.SortOrder)
            .ThenByDescending(l => l.IsArchived ? (l.ArchivedAt ?? l.UpdatedAt) : DateTimeOffset.MinValue)
            .ThenBy(l => l.Id)
            .ToList();
    }

    public async Task<TodoList?> GetListByIdAsync(int listId, CancellationToken cancellationToken = default)
    {
        await using var db = await _dbFactory.CreateDbContextAsync(cancellationToken);
        return await db.TodoLists
            .AsNoTracking()
            .Include(l => l.Items.OrderBy(i => i.SortOrder).ThenBy(i => i.Id))
            .FirstOrDefaultAsync(l => l.Id == listId, cancellationToken);
    }

    public async Task<TodoList> CreateListAsync(string name, CancellationToken cancellationToken = default)
    {
        var normalizedName = NormalizeListName(name);

        await WriteLock.WaitAsync(cancellationToken);
        try
        {
            await using var db = await _dbFactory.CreateDbContextAsync(cancellationToken);
            var existingLists = await db.TodoLists
                .OrderBy(l => l.IsArchived)
                .ThenBy(l => l.IsArchived ? 0 : l.SortOrder)
                .ThenBy(l => l.Id)
                .ToListAsync(cancellationToken);

            EnsureUniqueListName(existingLists, normalizedName, excludeListId: null);

            var now = _timeProvider.GetUtcNow();
            var activeLists = existingLists
                .Where(l => !l.IsArchived)
                .OrderBy(l => l.SortOrder)
                .ThenBy(l => l.Id)
                .ToList();

            var list = new TodoList
            {
                Name = normalizedName,
                SortOrder = activeLists.Count + 1,
                IsArchived = false,
                CreatedAt = now,
                UpdatedAt = now
            };

            activeLists.Add(list);
            NormalizeListSortOrders(activeLists);
            db.TodoLists.Add(list);
            await db.SaveChangesAsync(cancellationToken);

            _notifier.NotifyChanged();
            return list;
        }
        finally
        {
            WriteLock.Release();
        }
    }

    public Task<TodoList> RenameListAsync(
        int listId,
        string name,
        CancellationToken cancellationToken = default) =>
        RenameListAsync(listId, name, expectedOriginalName: null, expectedRestoreGeneration: null, cancellationToken);

    public Task<TodoList> RenameListAsync(
        int listId,
        string name,
        string? expectedOriginalName,
        CancellationToken cancellationToken = default) =>
        RenameListAsync(listId, name, expectedOriginalName, expectedRestoreGeneration: null, cancellationToken);

    public async Task<TodoList> RenameListAsync(
        int listId,
        string name,
        string? expectedOriginalName,
        long? expectedRestoreGeneration,
        CancellationToken cancellationToken = default)
    {
        var normalizedName = NormalizeListName(name);

        await WriteLock.WaitAsync(cancellationToken);
        try
        {
            EnsureRestoreGeneration(expectedRestoreGeneration);

            await using var db = await _dbFactory.CreateDbContextAsync(cancellationToken);
            var allLists = await db.TodoLists
                .Include(l => l.Items.OrderBy(i => i.SortOrder).ThenBy(i => i.Id))
                .ToListAsync(cancellationToken);

            var list = allLists.FirstOrDefault(l => l.Id == listId)
                ?? throw new KeyNotFoundException($"Att göra-lista med ID {listId} hittades inte.");

            if (expectedOriginalName != null &&
                !string.Equals(list.Name, expectedOriginalName, StringComparison.Ordinal))
            {
                throw new InvalidOperationException(ListEditConflictMessage);
            }

            EnsureUniqueListName(allLists, normalizedName, excludeListId: listId);

            if (string.Equals(list.Name, normalizedName, StringComparison.Ordinal))
            {
                return list;
            }

            list.Name = normalizedName;
            list.UpdatedAt = _timeProvider.GetUtcNow();
            await db.SaveChangesAsync(cancellationToken);

            _notifier.NotifyChanged();
            return list;
        }
        finally
        {
            WriteLock.Release();
        }
    }

    public Task<bool> MoveListAsync(int listId, int direction, CancellationToken cancellationToken = default) =>
        MoveListAsync(listId, direction, expectedRestoreGeneration: null, cancellationToken);

    public async Task<bool> MoveListAsync(
        int listId,
        int direction,
        long? expectedRestoreGeneration,
        CancellationToken cancellationToken = default)
    {
        if (direction == 0)
            return false;

        await WriteLock.WaitAsync(cancellationToken);
        try
        {
            EnsureRestoreGeneration(expectedRestoreGeneration);

            await using var db = await _dbFactory.CreateDbContextAsync(cancellationToken);
            var activeLists = await db.TodoLists
                .Where(l => !l.IsArchived)
                .OrderBy(l => l.SortOrder)
                .ThenBy(l => l.Id)
                .ToListAsync(cancellationToken);

            var index = activeLists.FindIndex(l => l.Id == listId);
            if (index < 0)
            {
                var archivedOrMissing = await db.TodoLists
                    .AsNoTracking()
                    .FirstOrDefaultAsync(l => l.Id == listId, cancellationToken)
                    ?? throw new KeyNotFoundException($"Att göra-lista med ID {listId} hittades inte.");

                EnsureListIsWritable(archivedOrMissing);
                return false;
            }

            var targetIndex = direction < 0 ? index - 1 : index + 1;
            if (targetIndex < 0 || targetIndex >= activeLists.Count)
                return false;

            (activeLists[index], activeLists[targetIndex]) = (activeLists[targetIndex], activeLists[index]);
            var now = _timeProvider.GetUtcNow();
            activeLists[index].UpdatedAt = now;
            activeLists[targetIndex].UpdatedAt = now;
            NormalizeListSortOrders(activeLists);

            await db.SaveChangesAsync(cancellationToken);
            _notifier.NotifyChanged();
            return true;
        }
        finally
        {
            WriteLock.Release();
        }
    }

    public Task<TodoList> ArchiveListAsync(int listId, CancellationToken cancellationToken = default) =>
        ArchiveListAsync(listId, expectedRestoreGeneration: null, cancellationToken);

    public async Task<TodoList> ArchiveListAsync(
        int listId,
        long? expectedRestoreGeneration,
        CancellationToken cancellationToken = default)
    {
        await WriteLock.WaitAsync(cancellationToken);
        try
        {
            EnsureRestoreGeneration(expectedRestoreGeneration);

            await using var db = await _dbFactory.CreateDbContextAsync(cancellationToken);
            var list = await db.TodoLists
                .Include(l => l.Items.OrderBy(i => i.SortOrder).ThenBy(i => i.Id))
                .FirstOrDefaultAsync(l => l.Id == listId, cancellationToken)
                ?? throw new KeyNotFoundException($"Att göra-lista med ID {listId} hittades inte.");

            if (list.IsArchived)
                return list;

            var now = _timeProvider.GetUtcNow();
            list.IsArchived = true;
            list.ArchivedAt = now;
            list.UpdatedAt = now;
            list.SortOrder = 0;

            var remainingActive = await db.TodoLists
                .Where(l => !l.IsArchived && l.Id != listId)
                .OrderBy(l => l.SortOrder)
                .ThenBy(l => l.Id)
                .ToListAsync(cancellationToken);

            NormalizeListSortOrders(remainingActive);
            await db.SaveChangesAsync(cancellationToken);

            _notifier.IncrementListArchiveEpoch(listId);
            _notifier.NotifyChanged();
            return list;
        }
        finally
        {
            WriteLock.Release();
        }
    }

    public Task<TodoList> RestoreListAsync(int listId, CancellationToken cancellationToken = default) =>
        RestoreListAsync(listId, expectedRestoreGeneration: null, cancellationToken);

    public async Task<TodoList> RestoreListAsync(
        int listId,
        long? expectedRestoreGeneration,
        CancellationToken cancellationToken = default)
    {
        await WriteLock.WaitAsync(cancellationToken);
        try
        {
            EnsureRestoreGeneration(expectedRestoreGeneration);

            await using var db = await _dbFactory.CreateDbContextAsync(cancellationToken);
            var allLists = await db.TodoLists
                .Include(l => l.Items.OrderBy(i => i.SortOrder).ThenBy(i => i.Id))
                .ToListAsync(cancellationToken);

            var list = allLists.FirstOrDefault(l => l.Id == listId)
                ?? throw new KeyNotFoundException($"Att göra-lista med ID {listId} hittades inte.");

            if (!list.IsArchived)
                return list;

            var normalizedName = NormalizeListName(list.Name);
            EnsureUniqueListName(allLists, normalizedName, excludeListId: listId);

            var activeLists = allLists
                .Where(l => !l.IsArchived)
                .OrderBy(l => l.SortOrder)
                .ThenBy(l => l.Id)
                .ToList();

            var now = _timeProvider.GetUtcNow();
            list.Name = normalizedName;
            list.IsArchived = false;
            list.ArchivedAt = null;
            list.UpdatedAt = now;

            activeLists.Add(list);
            NormalizeListSortOrders(activeLists);
            await db.SaveChangesAsync(cancellationToken);

            _notifier.NotifyChanged();
            return list;
        }
        finally
        {
            WriteLock.Release();
        }
    }

    public Task<bool> DeleteListAsync(int listId, CancellationToken cancellationToken = default) =>
        DeleteListAsync(listId, expectedRestoreGeneration: null, cancellationToken);

    public async Task<bool> DeleteListAsync(
        int listId,
        long? expectedRestoreGeneration,
        CancellationToken cancellationToken = default)
    {
        await WriteLock.WaitAsync(cancellationToken);
        try
        {
            EnsureRestoreGeneration(expectedRestoreGeneration);

            await using var db = await _dbFactory.CreateDbContextAsync(cancellationToken);
            var list = await db.TodoLists.FirstOrDefaultAsync(l => l.Id == listId, cancellationToken);
            if (list == null)
                return false;

            var wasActive = !list.IsArchived;
            db.TodoLists.Remove(list);

            if (wasActive)
            {
                var remainingActive = await db.TodoLists
                    .Where(l => !l.IsArchived && l.Id != listId)
                    .OrderBy(l => l.SortOrder)
                    .ThenBy(l => l.Id)
                    .ToListAsync(cancellationToken);

                NormalizeListSortOrders(remainingActive);
            }

            await db.SaveChangesAsync(cancellationToken);
            _notifier.NotifyChanged();
            return true;
        }
        finally
        {
            WriteLock.Release();
        }
    }

    public Task<TodoItem> AddItemAsync(
        int listId,
        string title,
        string? notes = null,
        CancellationToken cancellationToken = default) =>
        AddItemAsync(listId, title, notes, expectedRestoreGeneration: null, cancellationToken);

    public async Task<TodoItem> AddItemAsync(
        int listId,
        string title,
        string? notes,
        long? expectedRestoreGeneration,
        CancellationToken cancellationToken = default,
        string? clientOperationId = null)
    {
        var normalizedTitle = NormalizeItemTitle(title);
        var normalizedNotes = NormalizeItemNotes(notes);
        var normalizedOpId = NormalizeOperationId(clientOperationId);

        await WriteLock.WaitAsync(cancellationToken);
        try
        {
            EnsureRestoreGeneration(expectedRestoreGeneration);

            await using var db = await _dbFactory.CreateDbContextAsync(cancellationToken);
            await using var tx = await db.Database.BeginTransactionAsync(cancellationToken);

            var currentGen = CurrentRestoreGeneration;
            if (normalizedOpId != null)
            {
                var existingReceipt = await db.OfflineMutationReceipts
                    .AsNoTracking()
                    .FirstOrDefaultAsync(
                        r => r.Module == "todo" && r.OperationId == normalizedOpId && r.RestoreGeneration == currentGen,
                        cancellationToken);

                if (existingReceipt != null)
                {
                    var existingItem = await db.TodoItems
                        .AsNoTracking()
                        .FirstOrDefaultAsync(i => i.Id == existingReceipt.EntityId, cancellationToken);
                    await tx.CommitAsync(cancellationToken);
                    return existingItem ?? new TodoItem
                    {
                        Id = existingReceipt.EntityId,
                        TodoListId = listId,
                        Title = normalizedTitle,
                        Notes = normalizedNotes,
                        CreatedAt = existingReceipt.CreatedAt,
                        UpdatedAt = existingReceipt.CreatedAt
                    };
                }
            }

            var list = await db.TodoLists
                .Include(l => l.Items)
                .FirstOrDefaultAsync(l => l.Id == listId, cancellationToken)
                ?? throw new KeyNotFoundException($"Att göra-lista med ID {listId} hittades inte.");

            EnsureListIsWritable(list);

            var now = _timeProvider.GetUtcNow();
            var orderedItems = list.Items
                .OrderBy(i => i.SortOrder)
                .ThenBy(i => i.Id)
                .ToList();

            var newItem = new TodoItem
            {
                TodoListId = list.Id,
                Title = normalizedTitle,
                Notes = normalizedNotes,
                IsCompleted = false,
                CompletedAt = null,
                CreatedAt = now,
                UpdatedAt = now
            };

            // Insert after the last open item so new tasks appear at the end of "Att göra"
            // while maintaining one single dense SortOrder sequence per list.
            var lastOpenIndex = orderedItems.FindLastIndex(i => !i.IsCompleted);
            var insertIndex = lastOpenIndex >= 0 ? lastOpenIndex + 1 : 0;
            orderedItems.Insert(insertIndex, newItem);

            NormalizeItemSortOrders(orderedItems);
            list.Items.Add(newItem);
            list.UpdatedAt = now;

            await db.SaveChangesAsync(cancellationToken);

            if (normalizedOpId != null)
            {
                db.OfflineMutationReceipts.Add(new OfflineMutationReceipt
                {
                    Module = "todo",
                    OperationId = normalizedOpId,
                    EntityId = newItem.Id,
                    RestoreGeneration = currentGen,
                    CreatedAt = now
                });
                await db.SaveChangesAsync(cancellationToken);
            }

            await tx.CommitAsync(cancellationToken);
            _notifier.NotifyChanged();
            return newItem;
        }
        finally
        {
            WriteLock.Release();
        }
    }

    private static string? NormalizeOperationId(string? operationId)
    {
        if (string.IsNullOrWhiteSpace(operationId)) return null;
        var trimmed = operationId.Trim();
        return trimmed.Length > OfflineMutationReceipt.MaxOperationIdLength
            ? trimmed[..OfflineMutationReceipt.MaxOperationIdLength]
            : trimmed;
    }

    public Task<TodoItem> UpdateItemAsync(
        int itemId,
        string title,
        string? notes = null,
        CancellationToken cancellationToken = default) =>
        UpdateItemAsync(
            itemId,
            title,
            notes,
            expectedOriginalTitle: null,
            expectedOriginalNotes: null,
            verifyOriginalValues: false,
            expectedRestoreGeneration: null,
            cancellationToken);

    public Task<TodoItem> UpdateItemAsync(
        int itemId,
        string title,
        string? notes,
        string expectedOriginalTitle,
        string? expectedOriginalNotes,
        CancellationToken cancellationToken = default) =>
        UpdateItemAsync(
            itemId,
            title,
            notes,
            expectedOriginalTitle,
            expectedOriginalNotes,
            verifyOriginalValues: true,
            expectedRestoreGeneration: null,
            cancellationToken);

    public Task<TodoItem> UpdateItemAsync(
        int itemId,
        string title,
        string? notes,
        string expectedOriginalTitle,
        string? expectedOriginalNotes,
        long? expectedRestoreGeneration,
        CancellationToken cancellationToken = default) =>
        UpdateItemAsync(
            itemId,
            title,
            notes,
            expectedOriginalTitle,
            expectedOriginalNotes,
            verifyOriginalValues: true,
            expectedRestoreGeneration,
            cancellationToken);

    private async Task<TodoItem> UpdateItemAsync(
        int itemId,
        string title,
        string? notes,
        string? expectedOriginalTitle,
        string? expectedOriginalNotes,
        bool verifyOriginalValues,
        long? expectedRestoreGeneration,
        CancellationToken cancellationToken)
    {
        var normalizedTitle = NormalizeItemTitle(title);
        var normalizedNotes = NormalizeItemNotes(notes);
        var normalizedExpectedNotes = verifyOriginalValues ? NormalizeItemNotes(expectedOriginalNotes) : null;

        await WriteLock.WaitAsync(cancellationToken);
        try
        {
            EnsureRestoreGeneration(expectedRestoreGeneration);

            await using var db = await _dbFactory.CreateDbContextAsync(cancellationToken);
            var item = await db.TodoItems
                .Include(i => i.TodoList)
                .FirstOrDefaultAsync(i => i.Id == itemId, cancellationToken)
                ?? throw new KeyNotFoundException($"Uppgift med ID {itemId} hittades inte.");

            EnsureListIsWritable(item.TodoList);

            if (verifyOriginalValues)
            {
                var currentNormalizedNotes = NormalizeItemNotes(item.Notes);
                if (!string.Equals(item.Title, expectedOriginalTitle, StringComparison.Ordinal) ||
                    !string.Equals(currentNormalizedNotes, normalizedExpectedNotes, StringComparison.Ordinal))
                {
                    throw new InvalidOperationException(ItemEditConflictMessage);
                }
            }

            if (string.Equals(item.Title, normalizedTitle, StringComparison.Ordinal) &&
                string.Equals(item.Notes, normalizedNotes, StringComparison.Ordinal))
            {
                return item;
            }

            var now = _timeProvider.GetUtcNow();
            item.Title = normalizedTitle;
            item.Notes = normalizedNotes;
            item.UpdatedAt = now;
            item.TodoList.UpdatedAt = now;

            await db.SaveChangesAsync(cancellationToken);
            _notifier.NotifyChanged();
            return item;
        }
        finally
        {
            WriteLock.Release();
        }
    }

    public Task<TodoItem> SetItemCompletedAsync(
        int itemId,
        bool isCompleted,
        CancellationToken cancellationToken = default) =>
        SetItemCompletedAsync(itemId, isCompleted, expectedRestoreGeneration: null, cancellationToken);

    public async Task<TodoItem> SetItemCompletedAsync(
        int itemId,
        bool isCompleted,
        long? expectedRestoreGeneration,
        CancellationToken cancellationToken = default)
    {
        await WriteLock.WaitAsync(cancellationToken);
        try
        {
            EnsureRestoreGeneration(expectedRestoreGeneration);

            await using var db = await _dbFactory.CreateDbContextAsync(cancellationToken);
            var item = await db.TodoItems
                .Include(i => i.TodoList)
                .FirstOrDefaultAsync(i => i.Id == itemId, cancellationToken)
                ?? throw new KeyNotFoundException($"Uppgift med ID {itemId} hittades inte.");

            EnsureListIsWritable(item.TodoList);

            if (item.IsCompleted == isCompleted)
                return item;

            var now = _timeProvider.GetUtcNow();
            item.IsCompleted = isCompleted;
            item.CompletedAt = isCompleted ? now : null;
            item.UpdatedAt = now;
            item.TodoList.UpdatedAt = now;

            // Preserve SortOrder so completing/reopening keeps sensible relative positioning.
            await db.SaveChangesAsync(cancellationToken);
            _notifier.NotifyChanged();
            return item;
        }
        finally
        {
            WriteLock.Release();
        }
    }

    public Task<bool> MoveItemAsync(int itemId, int direction, CancellationToken cancellationToken = default) =>
        MoveItemAsync(itemId, direction, expectedRestoreGeneration: null, cancellationToken);

    public async Task<bool> MoveItemAsync(
        int itemId,
        int direction,
        long? expectedRestoreGeneration,
        CancellationToken cancellationToken = default)
    {
        if (direction == 0)
            return false;

        await WriteLock.WaitAsync(cancellationToken);
        try
        {
            EnsureRestoreGeneration(expectedRestoreGeneration);

            await using var db = await _dbFactory.CreateDbContextAsync(cancellationToken);
            var target = await db.TodoItems
                .Include(i => i.TodoList)
                    .ThenInclude(l => l.Items)
                .FirstOrDefaultAsync(i => i.Id == itemId, cancellationToken)
                ?? throw new KeyNotFoundException($"Uppgift med ID {itemId} hittades inte.");

            EnsureListIsWritable(target.TodoList);

            var allOrdered = target.TodoList.Items
                .OrderBy(i => i.SortOrder)
                .ThenBy(i => i.Id)
                .ToList();

            var groupItems = allOrdered
                .Where(i => i.IsCompleted == target.IsCompleted)
                .ToList();

            var groupIndex = groupItems.FindIndex(i => i.Id == itemId);
            if (groupIndex < 0)
                return false;

            var neighborGroupIndex = direction < 0 ? groupIndex - 1 : groupIndex + 1;
            if (neighborGroupIndex < 0 || neighborGroupIndex >= groupItems.Count)
                return false;

            var neighbor = groupItems[neighborGroupIndex];
            var targetIndexInAll = allOrdered.IndexOf(target);
            var neighborIndexInAll = allOrdered.IndexOf(neighbor);

            (allOrdered[targetIndexInAll], allOrdered[neighborIndexInAll]) =
                (allOrdered[neighborIndexInAll], allOrdered[targetIndexInAll]);

            var now = _timeProvider.GetUtcNow();
            target.UpdatedAt = now;
            neighbor.UpdatedAt = now;
            target.TodoList.UpdatedAt = now;

            NormalizeItemSortOrders(allOrdered);
            await db.SaveChangesAsync(cancellationToken);

            _notifier.NotifyChanged();
            return true;
        }
        finally
        {
            WriteLock.Release();
        }
    }

    public async Task<bool> DeleteItemAsync(int itemId, CancellationToken cancellationToken = default)
    {
        var snapshot = await DeleteItemWithSnapshotAsync(itemId, cancellationToken);
        return snapshot != null;
    }

    public Task<DeletedTodoItemSnapshot?> DeleteItemWithSnapshotAsync(
        int itemId,
        CancellationToken cancellationToken = default) =>
        DeleteItemWithSnapshotAsync(itemId, expectedRestoreGeneration: null, cancellationToken);

    public async Task<DeletedTodoItemSnapshot?> DeleteItemWithSnapshotAsync(
        int itemId,
        long? expectedRestoreGeneration,
        CancellationToken cancellationToken = default)
    {
        await WriteLock.WaitAsync(cancellationToken);
        try
        {
            EnsureRestoreGeneration(expectedRestoreGeneration);

            await using var db = await _dbFactory.CreateDbContextAsync(cancellationToken);
            var item = await db.TodoItems
                .Include(i => i.TodoList)
                    .ThenInclude(l => l.Items)
                .FirstOrDefaultAsync(i => i.Id == itemId, cancellationToken);

            if (item == null)
                return null;

            EnsureListIsWritable(item.TodoList);

            var snapshot = new DeletedTodoItemSnapshot(
                OriginalItemId: item.Id,
                TodoListId: item.TodoListId,
                Title: item.Title,
                Notes: item.Notes,
                IsCompleted: item.IsCompleted,
                CompletedAt: item.CompletedAt,
                SortOrder: item.SortOrder,
                CreatedAt: item.CreatedAt,
                UpdatedAt: item.UpdatedAt,
                RestoreGeneration: _notifier.RestoreGeneration,
                ListArchiveEpoch: _notifier.GetListArchiveEpoch(item.TodoListId),
                AssignedFamilyMemberId: item.AssignedFamilyMemberId);

            var remaining = item.TodoList.Items
                .Where(i => i.Id != itemId)
                .OrderBy(i => i.SortOrder)
                .ThenBy(i => i.Id)
                .ToList();

            item.TodoList.UpdatedAt = _timeProvider.GetUtcNow();
            db.TodoItems.Remove(item);
            NormalizeItemSortOrders(remaining);

            await db.SaveChangesAsync(cancellationToken);
            _notifier.NotifyChanged();
            return snapshot;
        }
        finally
        {
            WriteLock.Release();
        }
    }

    /// <summary>
    /// Restores a previously deleted task from an immutable snapshot (Undo delete).
    /// Assigns a new database identity so that concurrent insertions or SQLite identity reuse
    /// can never collide with or overwrite another task, and verifies <see cref="TodoNotifier.RestoreGeneration"/>
    /// so snapshots captured prior to a replace-all backup restore are rejected safely.
    /// </summary>
    public async Task<TodoItem?> RestoreDeletedItemAsync(
        DeletedTodoItemSnapshot snapshot,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(snapshot);

        var normalizedTitle = NormalizeItemTitle(snapshot.Title);
        var normalizedNotes = NormalizeItemNotes(snapshot.Notes);

        await WriteLock.WaitAsync(cancellationToken);
        try
        {
            if (snapshot.IsConsumed ||
                snapshot.RestoreGeneration != _notifier.RestoreGeneration ||
                snapshot.ListArchiveEpoch != _notifier.GetListArchiveEpoch(snapshot.TodoListId))
            {
                return null;
            }

            await using var db = await _dbFactory.CreateDbContextAsync(cancellationToken);
            var list = await db.TodoLists
                .Include(l => l.Items)
                .FirstOrDefaultAsync(l => l.Id == snapshot.TodoListId, cancellationToken);

            if (list == null)
            {
                return null;
            }

            EnsureListIsWritable(list);

            var now = _timeProvider.GetUtcNow();
            var orderedItems = list.Items
                .OrderBy(i => i.SortOrder)
                .ThenBy(i => i.Id)
                .ToList();

            var restoredItem = new TodoItem
            {
                TodoListId = list.Id,
                Title = normalizedTitle,
                Notes = normalizedNotes,
                IsCompleted = snapshot.IsCompleted,
                CompletedAt = snapshot.IsCompleted ? (snapshot.CompletedAt ?? now) : null,
                AssignedFamilyMemberId = snapshot.AssignedFamilyMemberId,
                CreatedAt = snapshot.CreatedAt != default ? snapshot.CreatedAt : now,
                UpdatedAt = now
            };

            var desiredIndex = snapshot.SortOrder > 0
                ? Math.Clamp(snapshot.SortOrder - 1, 0, orderedItems.Count)
                : orderedItems.Count;

            orderedItems.Insert(desiredIndex, restoredItem);
            NormalizeItemSortOrders(orderedItems);
            list.Items.Add(restoredItem);
            list.UpdatedAt = now;

            await db.SaveChangesAsync(cancellationToken);
            snapshot.MarkConsumed();
            _notifier.NotifyChanged();
            return restoredItem;
        }
        finally
        {
            WriteLock.Release();
        }
    }

    public Task<int> ClearCompletedItemsAsync(
        int listId,
        CancellationToken cancellationToken = default) =>
        ClearCompletedItemsAsync(listId, confirmedItemIds: null, expectedRestoreGeneration: null, cancellationToken);

    public Task<int> ClearCompletedItemsAsync(
        int listId,
        IReadOnlyCollection<int>? confirmedItemIds,
        CancellationToken cancellationToken = default) =>
        ClearCompletedItemsAsync(listId, confirmedItemIds, expectedRestoreGeneration: null, cancellationToken);

    public async Task<int> ClearCompletedItemsAsync(
        int listId,
        IReadOnlyCollection<int>? confirmedItemIds,
        long? expectedRestoreGeneration,
        CancellationToken cancellationToken = default)
    {
        if (confirmedItemIds != null && confirmedItemIds.Count == 0)
        {
            return 0;
        }

        var confirmedSet = confirmedItemIds != null
            ? new HashSet<int>(confirmedItemIds)
            : null;

        await WriteLock.WaitAsync(cancellationToken);
        try
        {
            EnsureRestoreGeneration(expectedRestoreGeneration);

            await using var db = await _dbFactory.CreateDbContextAsync(cancellationToken);
            var list = await db.TodoLists
                .Include(l => l.Items)
                .FirstOrDefaultAsync(l => l.Id == listId, cancellationToken)
                ?? throw new KeyNotFoundException($"Att göra-lista med ID {listId} hittades inte.");

            EnsureListIsWritable(list);

            var toDelete = list.Items
                .Where(i => i.IsCompleted && (confirmedSet == null || confirmedSet.Contains(i.Id)))
                .ToList();

            if (toDelete.Count == 0)
                return 0;

            var deletedIds = toDelete.Select(i => i.Id).ToHashSet();
            var remaining = list.Items
                .Where(i => !deletedIds.Contains(i.Id))
                .OrderBy(i => i.SortOrder)
                .ThenBy(i => i.Id)
                .ToList();

            list.UpdatedAt = _timeProvider.GetUtcNow();
            db.TodoItems.RemoveRange(toDelete);
            NormalizeItemSortOrders(remaining);

            await db.SaveChangesAsync(cancellationToken);
            _notifier.NotifyChanged();
            return toDelete.Count;
        }
        finally
        {
            WriteLock.Release();
        }
    }

    public async Task<TodoItem> AssignItemAsync(
        int itemId,
        int? assignedFamilyMemberId,
        long? expectedRestoreGeneration = null,
        CancellationToken cancellationToken = default)
    {
        await WriteLock.WaitAsync(cancellationToken);
        try
        {
            EnsureRestoreGeneration(expectedRestoreGeneration);

            await using var db = await _dbFactory.CreateDbContextAsync(cancellationToken);
            var item = await db.TodoItems
                .Include(i => i.TodoList)
                .FirstOrDefaultAsync(i => i.Id == itemId, cancellationToken)
                ?? throw new KeyNotFoundException($"Uppgift med ID {itemId} hittades inte.");

            EnsureListIsWritable(item.TodoList);

            if (assignedFamilyMemberId.HasValue)
            {
                var memberExists = await db.FamilyMembers
                    .AsNoTracking()
                    .AnyAsync(m => m.Id == assignedFamilyMemberId.Value, cancellationToken);
                if (!memberExists)
                {
                    throw new KeyNotFoundException($"Familjemedlem med ID {assignedFamilyMemberId.Value} hittades inte.");
                }
            }

            if (item.AssignedFamilyMemberId == assignedFamilyMemberId)
            {
                return item;
            }

            var now = _timeProvider.GetUtcNow();
            item.AssignedFamilyMemberId = assignedFamilyMemberId;
            item.UpdatedAt = now;
            item.TodoList.UpdatedAt = now;

            await db.SaveChangesAsync(cancellationToken);
            _notifier.NotifyChanged();
            return item;
        }
        finally
        {
            WriteLock.Release();
        }
    }

    public async Task<int> ResetListTasksAsync(
        int listId,
        long? expectedRestoreGeneration = null,
        CancellationToken cancellationToken = default)
    {
        await WriteLock.WaitAsync(cancellationToken);
        try
        {
            EnsureRestoreGeneration(expectedRestoreGeneration);

            await using var db = await _dbFactory.CreateDbContextAsync(cancellationToken);
            var list = await db.TodoLists
                .Include(l => l.Items)
                .FirstOrDefaultAsync(l => l.Id == listId, cancellationToken)
                ?? throw new KeyNotFoundException($"Att göra-lista med ID {listId} hittades inte.");

            EnsureListIsWritable(list);

            var completedItems = list.Items.Where(i => i.IsCompleted).ToList();
            if (completedItems.Count == 0)
            {
                return 0;
            }

            var now = _timeProvider.GetUtcNow();
            foreach (var item in completedItems)
            {
                item.IsCompleted = false;
                item.CompletedAt = null;
                item.UpdatedAt = now;
            }
            list.UpdatedAt = now;

            await db.SaveChangesAsync(cancellationToken);
            _notifier.NotifyChanged();
            return completedItems.Count;
        }
        finally
        {
            WriteLock.Release();
        }
    }

    public async Task<TodoList> DuplicateListAsync(
        int listId,
        string name,
        long? expectedRestoreGeneration = null,
        string? clientOperationId = null,
        CancellationToken cancellationToken = default)
    {
        var normalizedName = NormalizeListName(name);
        var normalizedOpId = NormalizeOperationId(clientOperationId);

        await WriteLock.WaitAsync(cancellationToken);
        try
        {
            EnsureRestoreGeneration(expectedRestoreGeneration);

            await using var db = await _dbFactory.CreateDbContextAsync(cancellationToken);
            await using var tx = await db.Database.BeginTransactionAsync(cancellationToken);

            var currentGen = CurrentRestoreGeneration;
            if (normalizedOpId != null)
            {
                var existingReceipt = await db.OfflineMutationReceipts
                    .AsNoTracking()
                    .FirstOrDefaultAsync(
                        r => r.Module == "todo_dup" && r.OperationId == normalizedOpId && r.RestoreGeneration == currentGen,
                        cancellationToken);

                if (existingReceipt != null)
                {
                    var existingList = await db.TodoLists
                        .AsNoTracking()
                        .Include(l => l.Items.OrderBy(i => i.SortOrder).ThenBy(i => i.Id))
                        .FirstOrDefaultAsync(l => l.Id == existingReceipt.EntityId, cancellationToken);
                    if (existingList != null)
                    {
                        await tx.CommitAsync(cancellationToken);
                        return existingList;
                    }
                }
            }

            var allLists = await db.TodoLists
                .Include(l => l.Items.OrderBy(i => i.SortOrder).ThenBy(i => i.Id))
                .ToListAsync(cancellationToken);

            var sourceList = allLists.FirstOrDefault(l => l.Id == listId)
                ?? throw new KeyNotFoundException($"Att göra-lista med ID {listId} hittades inte.");

            EnsureUniqueListName(allLists, normalizedName, excludeListId: null);

            var now = _timeProvider.GetUtcNow();
            var activeLists = allLists
                .Where(l => !l.IsArchived)
                .OrderBy(l => l.SortOrder)
                .ThenBy(l => l.Id)
                .ToList();

            var orderedSourceItems = sourceList.Items
                .OrderBy(i => i.SortOrder)
                .ThenBy(i => i.Id)
                .ToList();

            var duplicatedList = new TodoList
            {
                Name = normalizedName,
                SortOrder = activeLists.Count + 1,
                IsArchived = false,
                ArchivedAt = null,
                CreatedAt = now,
                UpdatedAt = now,
                Items = orderedSourceItems.Select((item, idx) => new TodoItem
                {
                    Title = item.Title,
                    Notes = item.Notes,
                    IsCompleted = false,
                    CompletedAt = null,
                    SortOrder = idx + 1,
                    AssignedFamilyMemberId = item.AssignedFamilyMemberId,
                    CreatedAt = now,
                    UpdatedAt = now
                }).ToList()
            };

            activeLists.Add(duplicatedList);
            NormalizeListSortOrders(activeLists);
            db.TodoLists.Add(duplicatedList);
            await db.SaveChangesAsync(cancellationToken);

            if (normalizedOpId != null)
            {
                db.OfflineMutationReceipts.Add(new OfflineMutationReceipt
                {
                    Module = "todo_dup",
                    OperationId = normalizedOpId,
                    EntityId = duplicatedList.Id,
                    RestoreGeneration = currentGen,
                    CreatedAt = now
                });
                await db.SaveChangesAsync(cancellationToken);
            }

            await tx.CommitAsync(cancellationToken);
            _notifier.NotifyChanged();
            return duplicatedList;
        }
        finally
        {
            WriteLock.Release();
        }
    }

    private static void EnsureUniqueListName(
        IEnumerable<TodoList> existingLists,
        string normalizedName,
        int? excludeListId)
    {
        var conflicts = existingLists
            .Where(l => (!excludeListId.HasValue || l.Id != excludeListId.Value) &&
                        AreListNamesEquivalent(l.Name, normalizedName))
            .ToList();

        if (conflicts.Count == 0)
        {
            return;
        }

        if (conflicts.Any(l => !l.IsArchived))
        {
            throw new InvalidOperationException(ActiveDuplicateListNameMessage);
        }

        throw new InvalidOperationException(ArchivedDuplicateListNameMessage);
    }

    private void EnsureRestoreGeneration(long? expectedRestoreGeneration)
    {
        if (expectedRestoreGeneration.HasValue &&
            expectedRestoreGeneration.Value != _notifier.RestoreGeneration)
        {
            throw new InvalidOperationException(StaleRestoreGenerationMessage);
        }
    }

    private static void EnsureListIsWritable(TodoList list)
    {
        if (list.IsArchived)
        {
            throw new InvalidOperationException("Arkiverade listor är skrivskyddade tills de återställs.");
        }
    }

    private static void NormalizeListSortOrders(List<TodoList> activeLists)
    {
        for (var i = 0; i < activeLists.Count; i++)
        {
            activeLists[i].SortOrder = i + 1;
        }
    }

    private static void NormalizeItemSortOrders(List<TodoItem> orderedItems)
    {
        for (var i = 0; i < orderedItems.Count; i++)
        {
            orderedItems[i].SortOrder = i + 1;
        }
    }

    public static string NormalizeListName(string name)
    {
        if (string.IsNullOrWhiteSpace(name))
            throw new ArgumentException("Ange ett namn på listan.", nameof(name));

        var trimmed = name.Trim();
        if (trimmed.Length > TodoList.MaxNameLength)
            throw new ArgumentException($"Listnamnet får vara högst {TodoList.MaxNameLength} tecken.", nameof(name));

        return trimmed;
    }

    public static string NormalizeItemTitle(string title)
    {
        if (string.IsNullOrWhiteSpace(title))
            throw new ArgumentException("Ange en titel på uppgiften.", nameof(title));

        var trimmed = title.Trim();
        if (trimmed.Length > TodoItem.MaxTitleLength)
            throw new ArgumentException($"Uppgiftens titel får vara högst {TodoItem.MaxTitleLength} tecken.", nameof(title));

        return trimmed;
    }

    public static string? NormalizeItemNotes(string? notes)
    {
        if (string.IsNullOrWhiteSpace(notes))
            return null;

        var trimmed = notes.Trim();
        if (trimmed.Length > TodoItem.MaxNotesLength)
            throw new ArgumentException($"Anteckningen får vara högst {TodoItem.MaxNotesLength} tecken.", nameof(notes));

        return trimmed;
    }
}
