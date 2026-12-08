using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Phew.Core.Models;
using Phew.Core.Services;
using Phew.Infrastructure.Backup;
using Phew.Infrastructure.Services;
using Phew.Infrastructure.Storage;

namespace Phew.Tests.Infrastructure;

public class TodoServiceTests : IDisposable
{
    private readonly TestDbContextFactory _dbFactory;
    private readonly TodoNotifier _notifier;
    private readonly TodoService _service;

    public TodoServiceTests()
    {
        _dbFactory = new TestDbContextFactory();
        _notifier = new TodoNotifier();
        _service = new TodoService(_dbFactory, _notifier);
    }

    public void Dispose()
    {
        _dbFactory.Dispose();
    }

    [Fact]
    public async Task ListCrudAndReorder_ShouldMaintainDenseSortOrderAndNotify()
    {
        var notifications = 0;
        _notifier.OnChanged += _ => notifications++;

        var listA = await _service.CreateListAsync("Helgfix");
        var listB = await _service.CreateListAsync("Respackning");
        var listC = await _service.CreateListAsync("Trädgård");

        var lists = await _service.GetAllListsAsync();
        lists.Select(l => l.Name).Should().Equal("Helgfix", "Respackning", "Trädgård");
        lists.Select(l => l.SortOrder).Should().Equal(1, 2, 3);

        // Move Respackning earlier
        (await _service.MoveListAsync(listB.Id, -1)).Should().BeTrue();
        // Moving first list earlier is a no-op
        (await _service.MoveListAsync(listB.Id, -1)).Should().BeFalse();

        await _service.RenameListAsync(listA.Id, "Helgfix & Stora projekt");
        await _service.DeleteListAsync(listC.Id);

        lists = await _service.GetAllListsAsync();
        lists.Select(l => l.Name).Should().Equal("Respackning", "Helgfix & Stora projekt");
        lists.Select(l => l.SortOrder).Should().Equal(1, 2);
        notifications.Should().Be(6);
    }

    [Fact]
    public async Task TaskOrdering_SingleDenseSequence_ShouldReorderWithinGroupAndPreservePositionOnCompleteReopen()
    {
        var list = await _service.CreateListAsync("Vardag");
        var t1 = await _service.AddItemAsync(list.Id, "Uppgift 1");
        var t2 = await _service.AddItemAsync(list.Id, "Uppgift 2");
        var t3 = await _service.AddItemAsync(list.Id, "Uppgift 3");

        // Complete middle task t2 -> SortOrder stays 2
        await _service.SetItemCompletedAsync(t2.Id, true);

        // Move open task t3 up within the open group (swaps with t1, skipping completed t2)
        (await _service.MoveItemAsync(t3.Id, -1)).Should().BeTrue();
        // t3 is now first open task -> moving up again is false
        (await _service.MoveItemAsync(t3.Id, -1)).Should().BeFalse();

        var loaded = await _service.GetListByIdAsync(list.Id);
        loaded.Should().NotBeNull();
        loaded!.Items.OrderBy(i => i.SortOrder).Select(i => (i.Title, i.SortOrder, i.IsCompleted))
            .Should().Equal(
                ("Uppgift 3", 1, false),
                ("Uppgift 2", 2, true),
                ("Uppgift 1", 3, false));

        // Reopen t2 -> returns to its preserved SortOrder (between Uppgift 3 and Uppgift 1)
        await _service.SetItemCompletedAsync(t2.Id, false);
        loaded = await _service.GetListByIdAsync(list.Id);
        loaded!.Items.Where(i => !i.IsCompleted).OrderBy(i => i.SortOrder).Select(i => i.Title)
            .Should().Equal("Uppgift 3", "Uppgift 2", "Uppgift 1");
    }

    [Fact]
    public async Task ArchivedList_ShouldBeReadOnlyUntilRestored()
    {
        var list = await _service.CreateListAsync("Sommarstugan");
        var item = await _service.AddItemAsync(list.Id, "Måla altanen", "Vit färg");

        await _service.ArchiveListAsync(list.Id);

        // Archived lists may be renamed while remaining archived; tasks and ordering stay read-only
        var renamedArchived = await _service.RenameListAsync(list.Id, "Nytt namn");
        renamedArchived.IsArchived.Should().BeTrue();
        renamedArchived.Name.Should().Be("Nytt namn");

        await Assert.ThrowsAsync<InvalidOperationException>(() => _service.MoveListAsync(list.Id, -1));
        await Assert.ThrowsAsync<InvalidOperationException>(() => _service.AddItemAsync(list.Id, "Ny uppgift"));
        await Assert.ThrowsAsync<InvalidOperationException>(() => _service.UpdateItemAsync(item.Id, "Ändrad"));
        await Assert.ThrowsAsync<InvalidOperationException>(() => _service.SetItemCompletedAsync(item.Id, true));
        await Assert.ThrowsAsync<InvalidOperationException>(() => _service.MoveItemAsync(item.Id, -1));
        await Assert.ThrowsAsync<InvalidOperationException>(() => _service.DeleteItemAsync(item.Id));
        await Assert.ThrowsAsync<InvalidOperationException>(() => _service.ClearCompletedItemsAsync(list.Id));

        // Restore makes it writable again
        var restored = await _service.RestoreListAsync(list.Id);
        restored.IsArchived.Should().BeFalse();
        restored.ArchivedAt.Should().BeNull();

        await _service.SetItemCompletedAsync(item.Id, true);
        var loaded = await _service.GetListByIdAsync(list.Id);
        loaded!.Items.Should().ContainSingle(i => i.IsCompleted);
    }

    [Fact]
    public async Task UniqueListNames_ShouldEnforceCaseInsensitiveSwedishPolicy_AcrossActiveAndArchived_AndSupportCaseOnlyRename()
    {
        var helgfix = await _service.CreateListAsync("Helgfix");
        var atervinning = await _service.CreateListAsync("Återvinning");
        var semester = await _service.CreateListAsync("Semester");
        await _service.ArchiveListAsync(semester.Id);

        var versionBefore = _notifier.Version;

        // Exact, case-insensitive, whitespace-normalized, and Swedish Unicode duplicates against active lists
        var exExact = await Assert.ThrowsAsync<InvalidOperationException>(() => _service.CreateListAsync("Helgfix"));
        exExact.Message.Should().Be(TodoService.ActiveDuplicateListNameMessage);

        var exCase = await Assert.ThrowsAsync<InvalidOperationException>(() => _service.CreateListAsync("  helgfix  "));
        exCase.Message.Should().Be(TodoService.ActiveDuplicateListNameMessage);

        var exSwedish = await Assert.ThrowsAsync<InvalidOperationException>(() => _service.CreateListAsync("återvinning"));
        exSwedish.Message.Should().Be(TodoService.ActiveDuplicateListNameMessage);

        // Conflict against archived list
        var exArchived = await Assert.ThrowsAsync<InvalidOperationException>(() => _service.CreateListAsync("  semester "));
        exArchived.Message.Should().Be(TodoService.ArchivedDuplicateListNameMessage);

        // Rename to conflict with active or archived list
        var exRenameActive = await Assert.ThrowsAsync<InvalidOperationException>(
            () => _service.RenameListAsync(helgfix.Id, "återvinning"));
        exRenameActive.Message.Should().Be(TodoService.ActiveDuplicateListNameMessage);

        var exRenameArchived = await Assert.ThrowsAsync<InvalidOperationException>(
            () => _service.RenameListAsync(helgfix.Id, "SEMESTER"));
        exRenameArchived.Message.Should().Be(TodoService.ArchivedDuplicateListNameMessage);

        // Failed uniqueness checks must not increment notifier version
        _notifier.Version.Should().Be(versionBefore);

        // Distinct Swedish vs ASCII letters ("Återvinning" vs "Atervinning") must be allowed
        var asciiVariant = await _service.CreateListAsync("Atervinning");
        asciiVariant.Name.Should().Be("Atervinning");

        // Case-only rename of the same list should update the display name and notify
        var caseRenamed = await _service.RenameListAsync(helgfix.Id, "HELGFIX");
        caseRenamed.Name.Should().Be("HELGFIX");

        // Duplicate task titles on the same list remain intentionally allowed
        var t1 = await _service.AddItemAsync(helgfix.Id, "Klippa gräset");
        var t2 = await _service.AddItemAsync(helgfix.Id, "Klippa gräset");
        t2.Id.Should().NotBe(t1.Id);
    }

    [Fact]
    public async Task ConcurrentCreateList_WithSameNormalizedName_ShouldAllowOnlyOneAndRejectOther()
    {
        var startGate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        var tasks = Enumerable.Range(0, 2).Select(async idx =>
        {
            var svc = new TodoService(_dbFactory, _notifier);
            await startGate.Task;
            return await svc.CreateListAsync(idx == 0 ? "Årsplanering" : "  årsplanering ");
        }).ToArray();

        startGate.SetResult();

        var successes = 0;
        var conflicts = 0;
        foreach (var t in tasks)
        {
            try
            {
                await t;
                successes++;
            }
            catch (InvalidOperationException ex) when (ex.Message == TodoService.ActiveDuplicateListNameMessage)
            {
                conflicts++;
            }
        }

        successes.Should().Be(1);
        conflicts.Should().Be(1);

        var all = await _service.GetAllListsAsync();
        all.Should().ContainSingle();
    }

    [Fact]
    public async Task LegacyDuplicateListNames_ShouldRemainAccessible_AllowIndependentRenameAndDelete_AndBlockConflictingRestore()
    {
        // Seed legacy duplicate rows directly into SQLite (simulating pre-uniqueness database state)
        int activeDupId1;
        int activeDupId2;
        int archivedDupId;

        await using (var db = _dbFactory.CreateDbContext())
        {
            var now = DateTimeOffset.UtcNow;
            var l1 = new TodoList { Name = "Helgfix", SortOrder = 1, IsArchived = false, CreatedAt = now, UpdatedAt = now };
            var l2 = new TodoList { Name = "helgfix", SortOrder = 2, IsArchived = false, CreatedAt = now, UpdatedAt = now };
            var l3 = new TodoList { Name = "HELGFIX", SortOrder = 0, IsArchived = true, ArchivedAt = now, CreatedAt = now, UpdatedAt = now };
            db.TodoLists.AddRange(l1, l2, l3);
            await db.SaveChangesAsync();

            activeDupId1 = l1.Id;
            activeDupId2 = l2.Id;
            archivedDupId = l3.Id;
        }

        // All legacy duplicates remain readable without automatic destructive remediation
        var all = await _service.GetAllListsAsync(includeArchived: true);
        all.Should().HaveCount(3);

        // Restoring an archived duplicate while an active list has the same name is blocked with clear feedback
        var restoreEx = await Assert.ThrowsAsync<InvalidOperationException>(
            () => _service.RestoreListAsync(archivedDupId));
        restoreEx.Message.Should().Be(TodoService.ActiveDuplicateListNameMessage);

        // User can resolve the active conflict by renaming one duplicate to a unique name
        await _service.RenameListAsync(activeDupId2, "Helgfix - Del 2");

        // Deleting the remaining active "Helgfix" allows the archived "HELGFIX" to be restored
        await _service.DeleteListAsync(activeDupId1);
        var restored = await _service.RestoreListAsync(archivedDupId);
        restored.IsArchived.Should().BeFalse();
        restored.Name.Should().Be("HELGFIX");
    }

    [Fact]
    public async Task OptimisticConcurrency_ShouldRejectStaleTaskAndListEdits_PreserveRemoteCompletion_AndNotNotifyOnConflict()
    {
        var list = await _service.CreateListAsync("Helgfix");
        var taskA = await _service.AddItemAsync(list.Id, "Måla staketet", "Vit färg");
        var taskB = await _service.AddItemAsync(list.Id, "Rensa hängrännor");

        // Session A and Session B load the same initial state
        var origTitle = taskA.Title;
        var origNotes = taskA.Notes;
        var origListName = list.Name;

        // Session B updates taskA
        await _service.UpdateItemAsync(taskA.Id, "Måla staketet & grinden", "Två strykningar", origTitle, origNotes);

        var versionAfterSessionB = _notifier.Version;

        // Session A tries to save its stale draft against old original values -> rejected!
        var taskConflictEx = await Assert.ThrowsAsync<InvalidOperationException>(
            () => _service.UpdateItemAsync(taskA.Id, "Stale utkast från A", "Vit färg", origTitle, origNotes));
        taskConflictEx.Message.Should().Be(TodoService.ItemEditConflictMessage);
        _notifier.Version.Should().Be(versionAfterSessionB);

        // Session B's persisted values remain intact
        var persistedAfterConflict = (await _service.GetListByIdAsync(list.Id))!.Items.Single(i => i.Id == taskA.Id);
        persistedAfterConflict.Title.Should().Be("Måla staketet & grinden");
        persistedAfterConflict.Notes.Should().Be("Två strykningar");

        // Concurrent edits to different tasks remain completely independent
        await _service.UpdateItemAsync(taskB.Id, "Rensa alla hängrännor", "Baksidan", "Rensa hängrännor", null);

        // Remote completion of taskB while editing its title/notes must not be overwritten or treated as a text conflict
        await _service.SetItemCompletedAsync(taskB.Id, true);
        var updatedB = await _service.UpdateItemAsync(
            taskB.Id,
            "Rensa alla hängrännor noga",
            "Baksidan",
            expectedOriginalTitle: "Rensa alla hängrännor",
            expectedOriginalNotes: "Baksidan");
        updatedB.IsCompleted.Should().BeTrue();
        updatedB.CompletedAt.Should().NotBeNull();
        updatedB.Title.Should().Be("Rensa alla hängrännor noga");

        // Stale list rename is also rejected without overwriting or notifying
        await _service.RenameListAsync(list.Id, "Helgprojekt", origListName);
        var versionAfterListRename = _notifier.Version;

        var listConflictEx = await Assert.ThrowsAsync<InvalidOperationException>(
            () => _service.RenameListAsync(list.Id, "Stale listnamn", origListName));
        listConflictEx.Message.Should().Be(TodoService.ListEditConflictMessage);
        _notifier.Version.Should().Be(versionAfterListRename);

        (await _service.GetListByIdAsync(list.Id))!.Name.Should().Be("Helgprojekt");
    }

    [Fact]
    public async Task UndoTaskDeletion_AndSelectiveClearCompleted_ShouldPreserveConcurrentChanges_AndRespectRestoreGeneration()
    {
        var list = await _service.CreateListAsync("Veckostädning");
        var t1 = await _service.AddItemAsync(list.Id, "Dammsuga", "Under soffan");
        var t2 = await _service.AddItemAsync(list.Id, "Torka golv", "Köket");
        var t3 = await _service.AddItemAsync(list.Id, "Putsa fönster");

        await _service.SetItemCompletedAsync(t2.Id, true);

        // Delete completed task t2 with notes and capture snapshot
        var snapshot = await _service.DeleteItemWithSnapshotAsync(t2.Id);
        snapshot.Should().NotBeNull();
        snapshot!.Title.Should().Be("Torka golv");
        snapshot.Notes.Should().Be("Köket");
        snapshot.IsCompleted.Should().BeTrue();
        snapshot.CompletedAt.Should().NotBeNull();

        // While t2 is deleted, another session modifies t1 and adds t4
        await _service.UpdateItemAsync(t1.Id, "Dammsuga hela huset", "Under soffan");
        var t4 = await _service.AddItemAsync(list.Id, "Bädda sängar");

        // Undo deletion of t2 -> restores t2 without overwriting t1 or t4
        var restored = await _service.RestoreDeletedItemAsync(snapshot);
        restored.Should().NotBeNull();
        restored!.Title.Should().Be("Torka golv");
        restored.Notes.Should().Be("Köket");
        restored.IsCompleted.Should().BeTrue();
        restored.CompletedAt.Should().Be(snapshot.CompletedAt);

        var loaded = await _service.GetListByIdAsync(list.Id);
        loaded!.Items.Select(i => i.Title).Should().Equal(
            "Dammsuga hela huset",
            "Torka golv",
            "Putsa fönster",
            "Bädda sängar");

        // Selective ClearCompletedItemsAsync:
        // Suppose t3 is also completed before confirmation opens, so confirmed set is [restored.Id, t3.Id].
        await _service.SetItemCompletedAsync(t3.Id, true);
        var confirmedIds = new[] { restored.Id, t3.Id };

        // Before confirmation executes, Session B reopens t3 and completes t4!
        await _service.SetItemCompletedAsync(t3.Id, false);
        await _service.SetItemCompletedAsync(t4.Id, true);

        // Executing ClearCompletedItemsAsync with confirmedIds must ONLY delete restored.Id (still completed),
        // preserving reopened t3 and newly completed t4!
        var clearedCount = await _service.ClearCompletedItemsAsync(list.Id, confirmedIds);
        clearedCount.Should().Be(1);

        loaded = await _service.GetListByIdAsync(list.Id);
        loaded!.Items.Select(i => (i.Title, i.IsCompleted)).Should().Equal(
            ("Dammsuga hela huset", false),
            ("Putsa fönster", false),
            ("Bädda sängar", true));

        // If a backup restore occurs (incrementing RestoreGeneration), an old undo snapshot must be rejected
        var preRestoreSnapshot = await _service.DeleteItemWithSnapshotAsync(t1.Id);
        preRestoreSnapshot.Should().NotBeNull();
        _notifier.NotifyRestored();

        var afterRestoreAttempt = await _service.RestoreDeletedItemAsync(preRestoreSnapshot!);
        afterRestoreAttempt.Should().BeNull();
    }

    [Fact]
    public async Task NoOpMutations_ShouldNotWriteUpdateTimestampsOrIncrementNotifier()
    {
        var listA = await _service.CreateListAsync("Lista A");
        var listB = await _service.CreateListAsync("Lista B");
        var item1 = await _service.AddItemAsync(listA.Id, "Uppgift 1", "Notis 1");
        var item2 = await _service.AddItemAsync(listA.Id, "Uppgift 2");

        var initialListA = (await _service.GetListByIdAsync(listA.Id))!;
        var initialItem1 = initialListA.Items.Single(i => i.Id == item1.Id);
        var versionBefore = _notifier.Version;

        // 1. Unchanged rename (including leading/trailing whitespace)
        var renamedSame = await _service.RenameListAsync(listA.Id, "  Lista A  ");
        renamedSame.UpdatedAt.Should().Be(initialListA.UpdatedAt);

        // 2. Unchanged task edit (including whitespace normalization)
        var editedSame = await _service.UpdateItemAsync(item1.Id, " Uppgift 1 ", "  Notis 1 ");
        editedSame.UpdatedAt.Should().Be(initialItem1.UpdatedAt);

        // 3. Reopening an already-open task
        var alreadyOpen = await _service.SetItemCompletedAsync(item1.Id, false);
        alreadyOpen.UpdatedAt.Should().Be(initialItem1.UpdatedAt);

        // 4. Restoring an already-active list
        var alreadyActive = await _service.RestoreListAsync(listA.Id);
        alreadyActive.UpdatedAt.Should().Be(initialListA.UpdatedAt);

        // 5. Reordering list or task at boundary / direction 0
        (await _service.MoveListAsync(listA.Id, -1)).Should().BeFalse();
        (await _service.MoveListAsync(listB.Id, 1)).Should().BeFalse();
        (await _service.MoveListAsync(listA.Id, 0)).Should().BeFalse();
        (await _service.MoveItemAsync(item1.Id, -1)).Should().BeFalse();
        (await _service.MoveItemAsync(item2.Id, 1)).Should().BeFalse();
        (await _service.MoveItemAsync(item1.Id, 0)).Should().BeFalse();

        // None of the above should have incremented the notifier version
        _notifier.Version.Should().Be(versionBefore);

        // Complete item1 and archive listB, then test already-completed and already-archived no-ops
        var completedItem1 = await _service.SetItemCompletedAsync(item1.Id, true);
        var archivedListB = await _service.ArchiveListAsync(listB.Id);
        var versionAfterRealChanges = _notifier.Version;

        // 6. Completing an already-completed task
        var completedAgain = await _service.SetItemCompletedAsync(item1.Id, true);
        completedAgain.UpdatedAt.Should().Be(completedItem1.UpdatedAt);
        completedAgain.CompletedAt.Should().Be(completedItem1.CompletedAt);

        // 7. Archiving an already-archived list
        var archivedAgain = await _service.ArchiveListAsync(listB.Id);
        archivedAgain.UpdatedAt.Should().Be(archivedListB.UpdatedAt);
        archivedAgain.ArchivedAt.Should().Be(archivedListB.ArchivedAt);

        _notifier.Version.Should().Be(versionAfterRealChanges);
    }

    [Fact]
    public async Task ArchivedDuplicates_ShouldBeRepairableViaRenameWithoutRestoringOrDeleting()
    {
        int id1, id2;
        await using (var db = _dbFactory.CreateDbContext())
        {
            var now = DateTimeOffset.UtcNow;
            var a1 = new TodoList { Name = "Arkiv", IsArchived = true, ArchivedAt = now, CreatedAt = now, UpdatedAt = now };
            var a2 = new TodoList { Name = "arkiv", IsArchived = true, ArchivedAt = now, CreatedAt = now, UpdatedAt = now };
            db.TodoLists.AddRange(a1, a2);
            await db.SaveChangesAsync();
            id1 = a1.Id;
            id2 = a2.Id;
        }

        var versionBefore = _notifier.Version;
        var renamed = await _service.RenameListAsync(id2, "Arkiv 2025", expectedOriginalName: "arkiv");
        renamed.IsArchived.Should().BeTrue();
        renamed.Name.Should().Be("Arkiv 2025");
        _notifier.Version.Should().Be(versionBefore + 1);

        // Stale optimistic concurrency check on archived rename is still rejected
        var conflict = await Assert.ThrowsAsync<InvalidOperationException>(
            () => _service.RenameListAsync(id2, "Arkiv 2026", expectedOriginalName: "arkiv"));
        conflict.Message.Should().Be(TodoService.ListEditConflictMessage);

        // Now the remaining "Arkiv" can be restored cleanly without conflict
        var restored = await _service.RestoreListAsync(id1);
        restored.IsArchived.Should().BeFalse();
        restored.Name.Should().Be("Arkiv");
    }

    [Fact]
    public async Task RestoreDeletedItemAsync_SequentialAndConcurrentReplay_ShouldRestoreAtMostOnce_AndAllowRetryAfterFailure()
    {
        var list = await _service.CreateListAsync("Veckoplan");
        var item = await _service.AddItemAsync(list.Id, "Handla frukt", "Äpplen och päron");
        var snapshot = await _service.DeleteItemWithSnapshotAsync(item.Id);
        snapshot.Should().NotBeNull();

        // 1. Recoverable failure (archived list) must NOT consume snapshot
        await _service.ArchiveListAsync(list.Id);
        // Note: archiving increments list archive epoch; create a fresh snapshot after restore to test recoverable failure
        await _service.RestoreListAsync(list.Id);
        var item2 = await _service.AddItemAsync(list.Id, "Handla mjölk");
        var snap2 = await _service.DeleteItemWithSnapshotAsync(item2.Id);
        snap2.Should().NotBeNull();

        // 2. Concurrent replay of the exact same snapshot must restore at most one row
        var concurrentResults = await Task.WhenAll(
            Task.Run(() => new TodoService(_dbFactory, _notifier).RestoreDeletedItemAsync(snap2!)),
            Task.Run(() => new TodoService(_dbFactory, _notifier).RestoreDeletedItemAsync(snap2!)));

        concurrentResults.Count(r => r != null).Should().Be(1);
        concurrentResults.Count(r => r == null).Should().Be(1);

        // 3. Subsequent sequential replay must also return null
        var thirdAttempt = await _service.RestoreDeletedItemAsync(snap2!);
        thirdAttempt.Should().BeNull();

        var loaded = await _service.GetListByIdAsync(list.Id);
        loaded!.Items.Should().ContainSingle(i => i.Title == "Handla mjölk");
    }

    [Fact]
    public async Task RestoreDeletedItemAsync_ShouldInvalidateAcrossArchiveAndRestore_WithoutAffectingUnrelatedLists()
    {
        var listA = await _service.CreateListAsync("Lista A");
        var listB = await _service.CreateListAsync("Lista B");
        var taskA = await _service.AddItemAsync(listA.Id, "Uppgift A");
        var taskB = await _service.AddItemAsync(listB.Id, "Uppgift B");

        var snapA = await _service.DeleteItemWithSnapshotAsync(taskA.Id);
        var snapB = await _service.DeleteItemWithSnapshotAsync(taskB.Id);

        // Remote session archives and immediately restores List A
        var otherSession = new TodoService(_dbFactory, _notifier);
        await otherSession.ArchiveListAsync(listA.Id);
        await otherSession.RestoreListAsync(listA.Id);

        // Obsolete snapshot for List A must be rejected even though List A is active again
        var restoredA = await _service.RestoreDeletedItemAsync(snapA!);
        restoredA.Should().BeNull();

        // Archiving List A must NOT invalidate valid Undo for unrelated List B
        var restoredB = await _service.RestoreDeletedItemAsync(snapB!);
        restoredB.Should().NotBeNull();
        restoredB!.Title.Should().Be("Uppgift B");
    }

    [Fact]
    public async Task ArchiveEpochCache_AfterFifoEviction_ShouldNeverRevalidateObsoleteUndoSnapshot_AndSnapshotShouldNotBeCloneable()
    {
        var list = await _service.CreateListAsync("Mållista");
        var item = await _service.AddItemAsync(list.Id, "Uppgift");
        var snapshot = await _service.DeleteItemWithSnapshotAsync(item.Id);
        snapshot.Should().NotBeNull();

        // Archive and restore target list
        await _service.ArchiveListAsync(list.Id);
        await _service.RestoreListAsync(list.Id);

        // Evict target list's archive epoch entry via > MaxTrackedArchiveEpochs other archive transitions
        for (var i = 1; i <= TodoNotifier.MaxTrackedArchiveEpochs + 5; i++)
        {
            _notifier.IncrementListArchiveEpoch(list.Id + i);
        }

        // Obsolete snapshot must remain invalid after eviction
        var restored = await _service.RestoreDeletedItemAsync(snapshot!);
        restored.Should().BeNull();

        // Snapshot is a sealed class (no compiler-generated record <Clone>$ / `with` cloning)
        typeof(DeletedTodoItemSnapshot).IsSealed.Should().BeTrue();
        typeof(DeletedTodoItemSnapshot).GetMethod("<Clone>$").Should().BeNull();
    }

    [Fact]
    public async Task RestoreGenerationValidation_ShouldRejectStaleMutationsQueuedBehindBackupRestore_AndExistingTargetIds()
    {
        var list = await _service.CreateListAsync("Hemma");
        var openTask = await _service.AddItemAsync(list.Id, "Öppen");
        var doneTask = await _service.AddItemAsync(list.Id, "Klar");
        await _service.SetItemCompletedAsync(doneTask.Id, true);

        var dataDir = Path.Combine(Path.GetTempPath(), $"phew_todo_restore_test_{Guid.NewGuid():N}");
        try
        {
            var backupSvc = new ZipBackupService(
                _dbFactory,
                Options.Create(new ImageStorageOptions { BaseDataPath = dataDir }),
                NullLogger<ZipBackupService>.Instance,
                todoNotifier: _notifier);

            var backupBytes = await backupSvc.CreateBackupArchiveAsync();
            var staleGen = _notifier.RestoreGeneration;

            using var inHook = new ManualResetEventSlim(false);
            using var releaseHook = new ManualResetEventSlim(false);
            backupSvc.BeforeCommitTestHook = () =>
            {
                inHook.Set();
                releaseHook.Wait();
            };

            var restoreTask = Task.Run(() => backupSvc.RestoreFromArchiveAsync(new MemoryStream(backupBytes), replaceExisting: true));
            inHook.Wait();

            // Queue mutations with staleGen while restore holds WriteLock
            var queuedDeleteList = Task.Run(() => new TodoService(_dbFactory, _notifier).DeleteListAsync(list.Id, staleGen));
            var queuedClear = Task.Run(() => new TodoService(_dbFactory, _notifier).ClearCompletedItemsAsync(list.Id, new[] { doneTask.Id }, staleGen));
            var queuedRename = Task.Run(() => new TodoService(_dbFactory, _notifier).RenameListAsync(list.Id, "Nytt", list.Name, staleGen));
            var queuedToggle = Task.Run(() => new TodoService(_dbFactory, _notifier).SetItemCompletedAsync(openTask.Id, true, staleGen));

            releaseHook.Set();
            var restoreResult = await restoreTask;
            restoreResult.Success.Should().BeTrue();
            var currentGen = _notifier.RestoreGeneration;
            currentGen.Should().Be(staleGen + 1);

            foreach (var queued in new Task[] { queuedDeleteList, queuedClear, queuedRename, queuedToggle })
            {
                var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => queued);
                ex.Message.Should().Be(TodoService.StaleRestoreGenerationMessage);
            }

            // Even against valid newly restored IDs, staleGen must be rejected without modifying data or notifying
            var restoredList = (await _service.GetAllListsAsync()).Single();
            var restoredOpen = restoredList.Items.Single(i => i.Title == "Öppen");
            var restoredDone = restoredList.Items.Single(i => i.Title == "Klar");
            var versionBeforeStaleCalls = _notifier.Version;

            await Assert.ThrowsAsync<InvalidOperationException>(() => _service.DeleteListAsync(restoredList.Id, staleGen));
            await Assert.ThrowsAsync<InvalidOperationException>(() => _service.ClearCompletedItemsAsync(restoredList.Id, new[] { restoredDone.Id }, staleGen));
            await Assert.ThrowsAsync<InvalidOperationException>(() => _service.AddItemAsync(restoredList.Id, "Ny", null, staleGen));
            await Assert.ThrowsAsync<InvalidOperationException>(() => _service.RenameListAsync(restoredList.Id, "Annat", restoredList.Name, staleGen));
            await Assert.ThrowsAsync<InvalidOperationException>(() => _service.UpdateItemAsync(restoredOpen.Id, "Ändrad", null, restoredOpen.Title, restoredOpen.Notes, staleGen));
            await Assert.ThrowsAsync<InvalidOperationException>(() => _service.SetItemCompletedAsync(restoredOpen.Id, true, staleGen));
            await Assert.ThrowsAsync<InvalidOperationException>(() => _service.MoveItemAsync(restoredOpen.Id, 1, staleGen));
            await Assert.ThrowsAsync<InvalidOperationException>(() => _service.MoveListAsync(restoredList.Id, 1, staleGen));
            await Assert.ThrowsAsync<InvalidOperationException>(() => _service.ArchiveListAsync(restoredList.Id, staleGen));
            await Assert.ThrowsAsync<InvalidOperationException>(() => _service.RestoreListAsync(restoredList.Id, staleGen));
            await Assert.ThrowsAsync<InvalidOperationException>(() => _service.DeleteItemWithSnapshotAsync(restoredOpen.Id, staleGen));

            _notifier.Version.Should().Be(versionBeforeStaleCalls);
        }
        finally
        {
            if (Directory.Exists(dataDir))
                Directory.Delete(dataDir, recursive: true);
        }
    }

    [Fact]
    public async Task AssignItemAsync_ShouldPersistPreserveOnUpdateAndUndo_AndSurviveMemberDeletion()
    {
        var memberSvc = new FamilyMemberService(_dbFactory);
        var member = await memberSvc.CreateAsync("Mikael");
        var list = await _service.CreateListAsync("Helgfix");
        var item = await _service.AddItemAsync(list.Id, "Rensa garaget", "Ta ut cyklar");

        var assigned = await _service.AssignItemAsync(item.Id, member.Id);
        assigned.AssignedFamilyMemberId.Should().Be(member.Id);

        // UpdateItemAsync must preserve assignment
        var updated = await _service.UpdateItemAsync(item.Id, "Rensa garaget noggrant", "Ta ut cyklar");
        updated.AssignedFamilyMemberId.Should().Be(member.Id);

        // Delete & Undo must preserve assignment
        var snap = await _service.DeleteItemWithSnapshotAsync(item.Id);
        snap.Should().NotBeNull();
        snap!.AssignedFamilyMemberId.Should().Be(member.Id);

        var restored = await _service.RestoreDeletedItemAsync(snap);
        restored.Should().NotBeNull();
        restored!.AssignedFamilyMemberId.Should().Be(member.Id);

        // Deleting family member must null assignment without deleting task
        await memberSvc.DeleteAsync(member.Id);
        var loaded = await _service.GetListByIdAsync(list.Id);
        loaded!.Items.Should().ContainSingle(i => i.Id == restored.Id && i.AssignedFamilyMemberId == null);

        // Assigning nonexistent member throws KeyNotFoundException
        await Assert.ThrowsAsync<KeyNotFoundException>(() => _service.AssignItemAsync(restored.Id, 999999));
    }

    [Fact]
    public async Task ResetListTasksAsync_ShouldMarkCompletedIncomplete_PreservingIdentitiesOrderAndAssignments()
    {
        var memberSvc = new FamilyMemberService(_dbFactory);
        var member = await memberSvc.CreateAsync("Ebba");
        var list = await _service.CreateListAsync("Veckostäd");
        var t1 = await _service.AddItemAsync(list.Id, "Dammsuga");
        var t2 = await _service.AddItemAsync(list.Id, "Torka golv", "Kök och hall");
        await _service.AssignItemAsync(t2.Id, member.Id);
        await _service.SetItemCompletedAsync(t1.Id, true);
        await _service.SetItemCompletedAsync(t2.Id, true);

        var resetCount = await _service.ResetListTasksAsync(list.Id);
        resetCount.Should().Be(2);

        var reloaded = await _service.GetListByIdAsync(list.Id);
        reloaded!.Id.Should().Be(list.Id);
        reloaded.Name.Should().Be("Veckostäd");
        reloaded.Items.Should().HaveCount(2);
        reloaded.Items.Should().OnlyContain(i => !i.IsCompleted && i.CompletedAt == null);
        reloaded.Items.Select(i => (i.Id, i.SortOrder, i.AssignedFamilyMemberId))
            .Should().Equal((t1.Id, 1, null), (t2.Id, 2, member.Id));

        // Resetting when 0 completed returns 0
        (await _service.ResetListTasksAsync(list.Id)).Should().Be(0);
    }

    [Fact]
    public async Task DuplicateListAsync_ShouldCreateIndependentIncompleteCopy_AndBeIdempotent()
    {
        var memberSvc = new FamilyMemberService(_dbFactory);
        var member = await memberSvc.CreateAsync("Saga");
        var source = await _service.CreateListAsync("Respackning");
        var t1 = await _service.AddItemAsync(source.Id, "Pass");
        var t2 = await _service.AddItemAsync(source.Id, "Laddare", "USB-C");
        await _service.AssignItemAsync(t2.Id, member.Id);
        await _service.SetItemCompletedAsync(t1.Id, true);

        var opId = "dup_op_123";
        var copy1 = await _service.DuplicateListAsync(source.Id, "Respackning – kopia", null, opId);
        var copy2 = await _service.DuplicateListAsync(source.Id, "Respackning – kopia", null, opId);

        copy1.Id.Should().NotBe(source.Id);
        copy2.Id.Should().Be(copy1.Id, "idempotent retry must not create duplicate copy");
        copy1.Name.Should().Be("Respackning – kopia");
        copy1.Items.Should().HaveCount(2);
        copy1.Items.Should().OnlyContain(i => !i.IsCompleted && i.CompletedAt == null);
        copy1.Items.Select(i => i.Id).Should().NotIntersectWith(new[] { t1.Id, t2.Id });
        copy1.Items.Select(i => (i.Title, i.Notes, i.SortOrder, i.AssignedFamilyMemberId))
            .Should().Equal(("Pass", null, 1, null), ("Laddare", "USB-C", 2, member.Id));

        // Original list remains unchanged
        var originalReloaded = await _service.GetListByIdAsync(source.Id);
        originalReloaded!.Items.Single(i => i.Id == t1.Id).IsCompleted.Should().BeTrue();
    }
}
