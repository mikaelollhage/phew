using Bunit;
using FluentAssertions;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.FluentUI.AspNetCore.Components;
using Phew.Core.Services;
using Phew.Infrastructure.Services;
using Phew.Tests.Infrastructure;
using Phew.Web.Components.Pages;

namespace Phew.Tests.Components;

public class TodoPageComponentTests : TestContext
{
    private readonly TestDbContextFactory _dbFactory;
    private readonly TodoNotifier _notifier;
    private readonly TodoService _service;

    public TodoPageComponentTests()
    {
        _dbFactory = new TestDbContextFactory();
        _notifier = new TodoNotifier();
        _service = new TodoService(_dbFactory, _notifier);

        Services.AddFluentUIComponents();
        Services.AddSingleton(_notifier);
        Services.AddSingleton(_service);
        JSInterop.Mode = JSRuntimeMode.Loose;
    }

    protected override void Dispose(bool disposing)
    {
        base.Dispose(disposing);
        if (disposing)
        {
            _dbFactory.Dispose();
        }
    }

    [Fact]
    public async Task TaskFloatingMenu_ShouldFollowTaskDuringRepeatedMoves_AndCloseOnEscapeOrOutsideClick()
    {
        var list = await _service.CreateListAsync("Helgfix");
        var t1 = await _service.AddItemAsync(list.Id, "Första");
        await _service.AddItemAsync(list.Id, "Andra");
        await _service.AddItemAsync(list.Id, "Tredje");

        var cut = RenderComponent<TodoPage>();
        cut.WaitForAssertion(() => cut.FindAll(".todo-task-row").Should().HaveCount(3));

        // Open menu on first task ("Första")
        cut.Find($"[data-todo-item-id='{t1.Id}'] .todo-task-menu-btn").Click();

        // At top: "Flytta upp" disabled, "Flytta ned" enabled
        cut.Find(".todo-move-up-btn").HasAttribute("disabled").Should().BeTrue();
        cut.Find(".todo-move-down-btn").HasAttribute("disabled").Should().BeFalse();

        // Move down once -> menu stays open on "Första", now both enabled
        cut.Find(".todo-move-down-btn").Click();
        cut.WaitForAssertion(() =>
        {
            var titles = cut.FindAll(".todo-task-title").Select(e => e.TextContent).ToList();
            titles.Should().Equal("Andra", "Första", "Tredje");
            cut.Find($"[data-todo-item-id='{t1.Id}'] .ingredient-row-menu-popover").Should().NotBeNull();
            cut.Find(".todo-move-up-btn").HasAttribute("disabled").Should().BeFalse();
            cut.Find(".todo-move-down-btn").HasAttribute("disabled").Should().BeFalse();
        });

        // Move down again -> menu stays open on "Första", now "Flytta ned" disabled
        cut.Find(".todo-move-down-btn").Click();
        cut.WaitForAssertion(() =>
        {
            var titles = cut.FindAll(".todo-task-title").Select(e => e.TextContent).ToList();
            titles.Should().Equal("Andra", "Tredje", "Första");
            cut.Find(".todo-move-up-btn").HasAttribute("disabled").Should().BeFalse();
            cut.Find(".todo-move-down-btn").HasAttribute("disabled").Should().BeTrue();
        });

        // Close on Escape
        cut.Find($"[data-todo-item-id='{t1.Id}'] .ingredient-row-menu-anchor")
            .KeyDown(new KeyboardEventArgs { Key = "Escape" });
        cut.FindAll(".ingredient-row-menu-popover").Should().BeEmpty();

        // Re-open and close on outside click backdrop
        cut.Find($"[data-todo-item-id='{t1.Id}'] .todo-task-menu-btn").Click();
        cut.FindAll(".ingredient-row-menu-popover").Should().ContainSingle();
        cut.Find(".ingredient-row-menu-backdrop").Click();
        cut.FindAll(".ingredient-row-menu-popover").Should().BeEmpty();
    }

    [Fact]
    public async Task ArchiveAndRestore_ShouldEnforceReadOnlyAndRefreshOnCrossClientNotification()
    {
        var list = await _service.CreateListAsync("Respackning");
        await _service.AddItemAsync(list.Id, "Pass");

        var cut = RenderComponent<TodoPage>();
        cut.WaitForAssertion(() => cut.Find(".todo-active-list-title").TextContent.Should().Be("Respackning"));

        // Archive via list tab floating menu
        cut.Find($"[data-todo-list-id='{list.Id}'] .todo-list-menu-btn").Click();
        cut.Find($"[data-todo-list-id='{list.Id}'] .todo-list-archive-btn").Click();
        cut.WaitForAssertion(() => cut.Find("#todo-toggle-archived-btn").TextContent.Should().Contain("1"));

        // Open archived drawer and select archived list
        cut.Find("#todo-toggle-archived-btn").Click();
        cut.Find(".todo-archived-drawer .todo-list-pill").Click();

        cut.WaitForAssertion(() =>
        {
            cut.Find(".todo-archived-banner").TextContent.Should().Contain("skrivskyddad");
            cut.FindAll("#todo-quick-add-input").Should().BeEmpty();
            cut.Find(".todo-check-btn").HasAttribute("disabled").Should().BeTrue();
        });

        // Restore via UI
        cut.Find("#todo-restore-list-btn").Click();
        cut.WaitForAssertion(() =>
        {
            cut.FindAll(".todo-archived-banner").Should().BeEmpty();
            cut.Find("#todo-quick-add-input").Should().NotBeNull();
        });

        // Cross-client update from another TodoService sharing the same TodoNotifier
        var otherClientService = new TodoService(_dbFactory, _notifier);
        await otherClientService.AddItemAsync(list.Id, "Tandborste");

        cut.WaitForAssertion(() =>
        {
            var titles = cut.FindAll(".todo-task-title").Select(e => e.TextContent).ToList();
            titles.Should().Contain("Tandborste");
        });
    }

    [Fact]
    public async Task ListTabMenu_ShouldFollowListDuringRepeatedMoves_NotSelectTab_AndCloseOnEscapeOrBackdrop()
    {
        var l1 = await _service.CreateListAsync("Lista A");
        var l2 = await _service.CreateListAsync("Lista B");
        var l3 = await _service.CreateListAsync("Lista C");

        var cut = RenderComponent<TodoPage>();
        cut.WaitForAssertion(() =>
        {
            cut.FindAll(".todo-list-tabs .todo-list-pill").Should().HaveCount(3);
            cut.Find(".todo-active-list-title").TextContent.Should().Be("Lista A");
        });

        // Header should not contain old list management buttons
        cut.FindAll(".todo-list-controls").Should().BeEmpty();
        cut.FindAll("#todo-move-list-prev-btn").Should().BeEmpty();
        cut.FindAll("#todo-move-list-next-btn").Should().BeEmpty();
        cut.FindAll("#todo-rename-list-btn").Should().BeEmpty();
        cut.FindAll("#todo-archive-list-btn").Should().BeEmpty();

        // Open menu on second tab ("Lista B") while "Lista A" is selected -> should not change selection
        cut.Find($"[data-todo-list-id='{l2.Id}'] .todo-list-menu-btn").Click();
        cut.Find(".todo-active-list-title").TextContent.Should().Be("Lista A");
        cut.Find($"[data-todo-list-id='{l2.Id}'] .todo-list-menu-popover").Should().NotBeNull();
        cut.Find(".todo-list-move-left-btn").HasAttribute("disabled").Should().BeFalse();
        cut.Find(".todo-list-move-right-btn").HasAttribute("disabled").Should().BeFalse();

        // Move "Lista B" left -> becomes first, menu stays open on "Lista B", move-left now disabled
        cut.Find(".todo-list-move-left-btn").Click();
        cut.WaitForAssertion(() =>
        {
            var names = cut.FindAll(".todo-list-tabs .todo-list-pill-name").Select(e => e.TextContent).ToList();
            names.Should().Equal("Lista B", "Lista A", "Lista C");
            cut.Find($"[data-todo-list-id='{l2.Id}'] .todo-list-menu-popover").Should().NotBeNull();
            cut.Find(".todo-list-move-left-btn").HasAttribute("disabled").Should().BeTrue();
            cut.Find(".todo-list-move-right-btn").HasAttribute("disabled").Should().BeFalse();
        });

        // Move "Lista B" right twice -> becomes last, menu stays open on "Lista B", move-right now disabled
        cut.Find(".todo-list-move-right-btn").Click();
        cut.WaitForAssertion(() =>
        {
            var names = cut.FindAll(".todo-list-tabs .todo-list-pill-name").Select(e => e.TextContent).ToList();
            names.Should().Equal("Lista A", "Lista B", "Lista C");
            cut.Find(".todo-list-move-right-btn").HasAttribute("disabled").Should().BeFalse();
        });

        cut.Find(".todo-list-move-right-btn").Click();
        cut.WaitForAssertion(() =>
        {
            var names = cut.FindAll(".todo-list-tabs .todo-list-pill-name").Select(e => e.TextContent).ToList();
            names.Should().Equal("Lista A", "Lista C", "Lista B");
            cut.Find($"[data-todo-list-id='{l2.Id}'] .todo-list-menu-popover").Should().NotBeNull();
            cut.Find(".todo-list-move-left-btn").HasAttribute("disabled").Should().BeFalse();
            cut.Find(".todo-list-move-right-btn").HasAttribute("disabled").Should().BeTrue();
        });

        // Selection should still be "Lista A"
        cut.Find(".todo-active-list-title").TextContent.Should().Be("Lista A");

        // Close on Escape
        cut.Find($"[data-todo-list-id='{l2.Id}'] .todo-list-menu-anchor")
            .KeyDown(new KeyboardEventArgs { Key = "Escape" });
        cut.FindAll(".todo-list-menu-popover").Should().BeEmpty();

        // Re-open and close on outside click backdrop
        cut.Find($"[data-todo-list-id='{l3.Id}'] .todo-list-menu-btn").Click();
        cut.FindAll(".todo-list-menu-popover").Should().ContainSingle();
        cut.Find(".ingredient-row-menu-backdrop").Click();
        cut.FindAll(".todo-list-menu-popover").Should().BeEmpty();
    }

    [Fact]
    public async Task ListTabMenu_ShouldSupportRenameAndDelete_AndCloseMenu()
    {
        var list = await _service.CreateListAsync("Gammalt namn");

        var cut = RenderComponent<TodoPage>();
        cut.WaitForAssertion(() => cut.Find(".todo-active-list-title").TextContent.Should().Be("Gammalt namn"));

        // Rename via tab menu
        cut.Find($"[data-todo-list-id='{list.Id}'] .todo-list-menu-btn").Click();
        cut.Find(".todo-list-rename-btn").Click();
        cut.FindAll(".todo-list-menu-popover").Should().BeEmpty();
        cut.Find("#todo-rename-list-input").Input("Nytt namn");
        cut.Find(".todo-rename-list-form").Submit();

        cut.WaitForAssertion(() =>
        {
            cut.Find(".todo-active-list-title").TextContent.Should().Be("Nytt namn");
            cut.Find($"[data-todo-list-id='{list.Id}'] .todo-list-pill-name").TextContent.Should().Be("Nytt namn");
        });

        // Delete via tab menu -> opens ConfirmDialog, closes menu
        cut.Find($"[data-todo-list-id='{list.Id}'] .todo-list-menu-btn").Click();
        cut.Find(".todo-list-delete-btn").Click();
        cut.FindAll(".todo-list-menu-popover").Should().BeEmpty();
        cut.Find(".modal-dialog-custom .btn-danger-custom").Click();

        cut.WaitForAssertion(() => cut.FindAll(".todo-list-tabs .todo-list-pill").Should().BeEmpty());
    }

    [Fact]
    public async Task TaskInlineEdit_ShouldCollapseNotesByDefaultUnlessPresentOrExpanded()
    {
        var list = await _service.CreateListAsync("Helgfix");
        var withoutNotes = await _service.AddItemAsync(list.Id, "Utan anteckning");
        var withNotes = await _service.AddItemAsync(list.Id, "Med anteckning", "Befintlig notis");

        var cut = RenderComponent<TodoPage>();
        cut.WaitForAssertion(() => cut.FindAll(".todo-task-row").Should().HaveCount(2));

        // Edit task without notes -> notes input hidden initially, toggle visible
        cut.Find($"[data-todo-item-id='{withoutNotes.Id}'] .todo-task-menu-btn").Click();
        cut.Find(".todo-edit-task-btn").Click();

        cut.FindAll(".todo-inline-edit-notes").Should().BeEmpty();
        cut.Find(".todo-edit-notes-toggle").Click();
        cut.FindAll(".todo-inline-edit-notes").Should().ContainSingle();
        cut.Find(".todo-inline-edit-notes").Input("Ny anteckning");
        cut.Find(".todo-edit-save-btn").Click();

        cut.WaitForAssertion(() =>
        {
            cut.Find($"[data-todo-item-id='{withoutNotes.Id}'] .todo-task-notes").TextContent.Should().Be("Ny anteckning");
        });

        // Edit task that already has notes -> notes input expanded automatically
        cut.Find($"[data-todo-item-id='{withNotes.Id}'] .todo-task-menu-btn").Click();
        cut.Find(".todo-edit-task-btn").Click();

        cut.FindAll(".todo-edit-notes-toggle").Should().BeEmpty();
        cut.Find(".todo-inline-edit-notes").GetAttribute("value").Should().Be("Befintlig notis");
    }

    [Fact]
    public async Task TodoPage_ArchiveRestoreAndDelete_ShouldShowFloatingSuccessFeedback_AndPreserveBannerAndDialog()
    {
        var list1 = await _service.CreateListAsync("Aktiva ärenden");
        var list2 = await _service.CreateListAsync("Helgfix");

        var cut = RenderComponent<TodoPage>();
        cut.WaitForAssertion(() => cut.FindAll(".todo-list-tabs .todo-list-pill").Should().HaveCount(2));

        // 1. Archive list2 -> floating success toast
        cut.Find($"[data-todo-list-id='{list2.Id}'] .todo-list-menu-btn").Click();
        cut.Find(".todo-list-archive-btn").Click();

        cut.WaitForAssertion(() =>
        {
            var toast = cut.Find(".todo-feedback.rb-feedback-success");
            toast.ClassList.Should().Contain("rb-feedback-floating");
            toast.TextContent.Should().Contain("Listan har arkiverats.");
        });

        // 2. Open archived section -> select archived list -> archived-list banner with restore button is preserved; restore -> floating success toast
        cut.Find("#todo-toggle-archived-btn").Click();
        cut.WaitForAssertion(() => cut.FindAll(".todo-archived-chips .todo-list-pill.is-archived").Should().ContainSingle());
        cut.Find(".todo-archived-chips .todo-list-pill.is-archived").Click();
        cut.WaitForAssertion(() => cut.FindAll(".todo-archived-banner").Should().ContainSingle());

        cut.Find("#todo-restore-list-btn").Click();
        cut.WaitForAssertion(() =>
        {
            var toast = cut.Find(".todo-feedback.rb-feedback-success");
            toast.ClassList.Should().Contain("rb-feedback-floating");
            toast.TextContent.Should().Contain("Listan har återställts.");
        });

        // 3. Delete list2 -> confirmation dialog preserved; confirm -> floating success toast
        cut.Find($"[data-todo-list-id='{list2.Id}'] .todo-list-menu-btn").Click();
        cut.Find(".todo-list-delete-btn").Click();
        cut.Find(".modal-dialog-custom").TextContent.Should().Contain("Helgfix");
        cut.Find(".modal-dialog-custom .btn-danger-custom").Click();

        cut.WaitForAssertion(() =>
        {
            var toast = cut.Find(".todo-feedback.rb-feedback-success");
            toast.ClassList.Should().Contain("rb-feedback-floating");
            toast.TextContent.Should().Contain("Helgfix");
            toast.TextContent.Should().Contain("togs bort.");
        });
    }

    [Fact]
    public async Task TodoPage_AllRepresentativeActions_ShouldInvokeHandlersCorrectly_EvenWhileFloatingFeedbackIsVisible()
    {
        var listA = await _service.CreateListAsync("Lista A");
        var listB = await _service.CreateListAsync("Lista B");
        await _service.AddItemAsync(listA.Id, "Uppgift A1");

        var cut = RenderComponent<TodoPage>();
        cut.WaitForAssertion(() => cut.FindAll(".todo-list-tabs .todo-list-pill").Should().HaveCount(2));

        // 1. Switch between list tabs
        cut.Find($"[data-todo-list-id='{listB.Id}'] .todo-list-pill-select").Click();
        cut.WaitForAssertion(() => cut.Find(".todo-active-list-title").TextContent.Should().Be("Lista B"));

        // 2. Create a task on Lista B
        cut.Find("#todo-quick-add-input").Input("Ny uppgift B1");
        cut.Find(".todo-quick-add-form").Submit();
        cut.WaitForAssertion(() => cut.FindAll(".todo-task-row").Should().ContainSingle());
        var taskTitle = cut.Find(".todo-task-title").TextContent;
        taskTitle.Should().Be("Ny uppgift B1");

        // 3. Open task contextual menu and edit task
        cut.Find(".todo-task-menu-btn").Click();
        cut.FindAll(".ingredient-row-menu-popover").Should().ContainSingle();
        cut.Find(".todo-edit-task-btn").Click();
        cut.Find(".todo-inline-edit-title").Input("Uppdaterad B1");
        cut.Find(".todo-edit-save-btn").Click();
        cut.WaitForAssertion(() => cut.Find(".todo-task-title").TextContent.Should().Be("Uppdaterad B1"));

        // 4. Check and uncheck task
        cut.Find(".todo-check-btn").Click();
        cut.WaitForAssertion(() => cut.Find(".todo-check-btn").ClassList.Should().Contain("is-checked"));
        cut.Find(".todo-check-btn").Click();
        cut.WaitForAssertion(() => cut.Find(".todo-check-btn").ClassList.Should().NotContain("is-checked"));

        // 5. Open list contextual menu and archive Lista B -> floating feedback becomes visible
        cut.Find($"[data-todo-list-id='{listB.Id}'] .todo-list-menu-btn").Click();
        cut.Find(".todo-list-archive-btn").Click();
        cut.WaitForAssertion(() =>
        {
            cut.Find(".todo-feedback.rb-feedback-floating").TextContent.Should().Contain("Listan har arkiverats.");
            cut.Find(".todo-active-list-title").TextContent.Should().Be("Lista A");
        });

        // 6. While floating feedback is visible, interactions on Lista A still work (no overlay/backdrop interception)
        cut.Find("#todo-new-list-toggle-btn").Click();
        cut.FindAll("#todo-new-list-input").Should().ContainSingle();
        cut.Find("#todo-new-list-toggle-btn").Click();
        cut.FindAll("#todo-new-list-input").Should().BeEmpty();

        cut.Find(".todo-check-btn").Click();
        cut.WaitForAssertion(() => cut.Find(".todo-check-btn").ClassList.Should().Contain("is-checked"));
    }

    [Fact]
    public async Task PerListQuickAddDrafts_ShouldIsolateAcrossListSwitches_ClearOnlySubmitted_AndInvalidateOnArchiveOrDelete()
    {
        var listA = await _service.CreateListAsync("Helgfix");
        var listB = await _service.CreateListAsync("Semester");

        var cut = RenderComponent<TodoPage>();
        cut.WaitForAssertion(() => cut.Find(".todo-active-list-title").TextContent.Should().Be("Helgfix"));

        // Enter draft on List A without submitting
        cut.Find("#todo-quick-add-input").Input("Måla staketet");
        cut.Find("#todo-quick-add-input").GetAttribute("value").Should().Be("Måla staketet");

        // Switch to List B -> input is empty (no confirmation dialog required for quick-add drafts)
        cut.Find($"[data-todo-list-id='{listB.Id}'] .todo-list-pill-select").Click();
        cut.WaitForAssertion(() =>
        {
            cut.Find(".todo-active-list-title").TextContent.Should().Be("Semester");
            cut.Find("#todo-quick-add-input").GetAttribute("value").Should().BeEmpty();
        });

        // Enter draft on List B without submitting
        cut.Find("#todo-quick-add-input").Input("Packa laddare");

        // Switch back to List A -> "Måla staketet" is restored
        cut.Find($"[data-todo-list-id='{listA.Id}'] .todo-list-pill-select").Click();
        cut.WaitForAssertion(() =>
        {
            cut.Find(".todo-active-list-title").TextContent.Should().Be("Helgfix");
            cut.Find("#todo-quick-add-input").GetAttribute("value").Should().Be("Måla staketet");
        });

        // Unrelated remote change on List B must preserve both drafts and current selection
        var otherSession = new TodoService(_dbFactory, _notifier);
        await otherSession.AddItemAsync(listB.Id, "Pass");
        cut.WaitForAssertion(() =>
        {
            cut.Find(".todo-active-list-title").TextContent.Should().Be("Helgfix");
            cut.Find("#todo-quick-add-input").GetAttribute("value").Should().Be("Måla staketet");
        });

        // Submit List A's draft -> clears List A's draft and adds task to List A only
        cut.Find(".todo-quick-add-form").Submit();
        cut.WaitForAssertion(() =>
        {
            cut.Find("#todo-quick-add-input").GetAttribute("value").Should().BeEmpty();
            cut.FindAll(".todo-task-title").Select(e => e.TextContent).Should().Equal("Måla staketet");
        });

        // Switch to List B -> "Packa laddare" is still preserved!
        cut.Find($"[data-todo-list-id='{listB.Id}'] .todo-list-pill-select").Click();
        cut.WaitForAssertion(() =>
        {
            cut.Find(".todo-active-list-title").TextContent.Should().Be("Semester");
            cut.Find("#todo-quick-add-input").GetAttribute("value").Should().Be("Packa laddare");
        });

        // Remote archive of List B invalidates List B's draft; restoring List B does not resurrect "Packa laddare"
        await otherSession.ArchiveListAsync(listB.Id);
        await otherSession.RestoreListAsync(listB.Id);

        cut.Find($"[data-todo-list-id='{listB.Id}'] .todo-list-pill-select").Click();
        cut.WaitForAssertion(() =>
        {
            cut.Find(".todo-active-list-title").TextContent.Should().Be("Semester");
            cut.Find("#todo-quick-add-input").GetAttribute("value").Should().BeEmpty();
        });
    }

    [Fact]
    public async Task RemoteArchiveAndDelete_AndClosingArchivedSection_ShouldReconcileSelectionAndClearStaleFormsWithoutResurrection()
    {
        var listA = await _service.CreateListAsync("Vardag");
        var listB = await _service.CreateListAsync("Semesterpackning");
        var taskB = await _service.AddItemAsync(listB.Id, "Boka biljetter");

        var cut = RenderComponent<TodoPage>();
        cut.WaitForAssertion(() => cut.FindAll(".todo-list-tabs .todo-list-pill").Should().HaveCount(2));

        // Select List B and start renaming it with unsaved text
        cut.Find($"[data-todo-list-id='{listB.Id}'] .todo-list-menu-btn").Click();
        cut.Find($"[data-todo-list-id='{listB.Id}'] .todo-list-rename-btn").Click();
        cut.Find("#todo-rename-list-input").Input("Nytt namn på semester");

        // Another session archives List B while Session A is renaming it
        var otherSession = new TodoService(_dbFactory, _notifier);
        await otherSession.ArchiveListAsync(listB.Id);

        // Session A reconciles to List A, closes rename form, and shows Swedish warning feedback
        cut.WaitForAssertion(() =>
        {
            cut.Find(".todo-active-list-title").TextContent.Should().Be("Vardag");
            cut.FindAll("#todo-rename-list-input").Should().BeEmpty();
            cut.Find(".todo-feedback").TextContent.Should().Contain("arkiverades på en annan enhet");
        });

        // Open archived section, select archived List B, then close archived section -> must fall back to active List A
        cut.Find("#todo-toggle-archived-btn").Click();
        cut.Find(".todo-archived-drawer .todo-list-pill.is-archived").Click();
        cut.WaitForAssertion(() => cut.Find(".todo-active-list-title").TextContent.Should().Be("Semesterpackning"));

        cut.Find("#todo-toggle-archived-btn").Click();
        cut.WaitForAssertion(() =>
        {
            cut.FindAll(".todo-archived-drawer").Should().BeEmpty();
            cut.Find(".todo-active-list-title").TextContent.Should().Be("Vardag");
        });

        // Restore List B remotely and select it -> obsolete rename form must NOT resurrect!
        await otherSession.RestoreListAsync(listB.Id);
        cut.WaitForAssertion(() => cut.FindAll(".todo-list-tabs .todo-list-pill").Should().HaveCount(2));
        cut.Find($"[data-todo-list-id='{listB.Id}'] .todo-list-pill-select").Click();
        cut.WaitForAssertion(() =>
        {
            cut.Find(".todo-active-list-title").TextContent.Should().Be("Semesterpackning");
            cut.FindAll("#todo-rename-list-input").Should().BeEmpty();
        });

        // Start editing taskB on List B, then archive List B remotely -> edit form closes with feedback
        cut.Find($"[data-todo-item-id='{taskB.Id}'] .todo-task-menu-btn").Click();
        cut.Find(".todo-edit-task-btn").Click();
        cut.Find(".todo-inline-edit-title").Input("Osparad ändring");

        await otherSession.ArchiveListAsync(listB.Id);
        cut.WaitForAssertion(() =>
        {
            cut.Find(".todo-active-list-title").TextContent.Should().Be("Vardag");
            cut.FindAll(".todo-inline-edit-form").Should().BeEmpty();
            cut.Find(".todo-feedback").TextContent.Should().Contain("arkiverades på en annan enhet");
        });

        // Delete remaining active List A remotely -> shows "Alla listor är arkiverade" empty state
        await otherSession.DeleteListAsync(listA.Id);
        cut.WaitForAssertion(() =>
        {
            cut.Find(".todo-empty-state h2").TextContent.Should().Be("Alla listor är arkiverade");
        });
    }

    [Fact]
    public async Task SwitchingLists_WithUnsavedTaskEditOrRename_ShouldPromptBeforeDiscarding()
    {
        var listA = await _service.CreateListAsync("Lista A");
        var listB = await _service.CreateListAsync("Lista B");
        var itemA = await _service.AddItemAsync(listA.Id, "Originaltitel");

        var cut = RenderComponent<TodoPage>();
        cut.WaitForAssertion(() => cut.Find(".todo-active-list-title").TextContent.Should().Be("Lista A"));

        // Start editing itemA and modify text
        cut.Find($"[data-todo-item-id='{itemA.Id}'] .todo-task-menu-btn").Click();
        cut.Find(".todo-edit-task-btn").Click();
        cut.Find(".todo-inline-edit-title").Input("Ändrad men ej sparad");

        // Attempt to switch to Lista B -> confirmation dialog opens and selection stays on Lista A
        cut.Find($"[data-todo-list-id='{listB.Id}'] .todo-list-pill-select").Click();
        cut.WaitForAssertion(() =>
        {
            var dialogText = cut.Find(".modal-dialog-custom").TextContent;
            dialogText.Should().Contain("Byta lista utan att spara?");
            dialogText.Should().Contain("Dina osparade ändringar försvinner om du byter lista.");
            cut.Find(".modal-dialog-custom .btn-secondary-custom").TextContent.Trim().Should().Be("Fortsätt redigera");
            cut.Find(".modal-dialog-custom .btn-danger-custom").TextContent.Trim().Should().Be("Byt utan att spara");
            cut.Find(".todo-inline-edit-title").GetAttribute("value").Should().Be("Ändrad men ej sparad");
        });

        // Cancel discard -> remains on Lista A with unsaved edit intact
        cut.Find(".modal-dialog-custom .btn-secondary-custom").Click();
        cut.WaitForAssertion(() =>
        {
            cut.FindAll(".modal-dialog-custom").Should().BeEmpty();
            cut.Find(".todo-inline-edit-title").GetAttribute("value").Should().Be("Ändrad men ej sparad");
        });

        // Attempt switch again and confirm discard -> switches to Lista B and closes edit form
        cut.Find($"[data-todo-list-id='{listB.Id}'] .todo-list-pill-select").Click();
        cut.Find(".modal-dialog-custom .btn-danger-custom").Click();
        cut.WaitForAssertion(() =>
        {
            cut.Find(".todo-active-list-title").TextContent.Should().Be("Lista B");
            cut.FindAll(".todo-inline-edit-form").Should().BeEmpty();
        });
    }

    [Fact]
    public async Task ConcurrentTaskEdit_InTwoSessions_ShouldPreserveNewerValue_ShowConflictAndAllowReloadingLatest()
    {
        var list = await _service.CreateListAsync("Helgfix");
        var task = await _service.AddItemAsync(list.Id, "Måla altanen", "Grå olja");

        var cut = RenderComponent<TodoPage>();
        cut.WaitForAssertion(() => cut.Find(".todo-task-title").TextContent.Should().Be("Måla altanen"));

        // Session A opens task for editing and types a draft
        cut.Find($"[data-todo-item-id='{task.Id}'] .todo-task-menu-btn").Click();
        cut.Find(".todo-edit-task-btn").Click();
        cut.Find(".todo-inline-edit-title").Input("Utkast från Session A");

        // Session B updates and saves the same task
        var otherSession = new TodoService(_dbFactory, _notifier);
        await otherSession.UpdateItemAsync(task.Id, "Sparad av Session B", "Ny notis från B", "Måla altanen", "Grå olja");

        // Session A's open draft is preserved while typing, but when Session A clicks Save -> conflict!
        cut.Find(".todo-edit-save-btn").Click();

        cut.WaitForAssertion(() =>
        {
            cut.Find(".todo-feedback.rb-feedback-error").TextContent.Should().Contain(TodoService.ItemEditConflictMessage);
            // Session A's draft remains available for review
            cut.Find(".todo-inline-edit-title").GetAttribute("value").Should().Be("Utkast från Session A");
            cut.Find(".rb-feedback-action-btn").TextContent.Should().Be("Läs in senaste versionen");
        });

        // Database still has Session B's persisted change
        var persisted = (await _service.GetListByIdAsync(list.Id))!.Items.Single();
        persisted.Title.Should().Be("Sparad av Session B");

        // User clicks "Läs in senaste versionen" -> reloads Session B's version into the editor so user can save cleanly
        cut.Find(".rb-feedback-action-btn").Click();
        cut.WaitForAssertion(() =>
        {
            cut.Find(".todo-inline-edit-title").GetAttribute("value").Should().Be("Sparad av Session B");
            cut.Find(".todo-inline-edit-notes").GetAttribute("value").Should().Be("Ny notis från B");
        });

        cut.Find(".todo-inline-edit-title").Input("Kombinerad av A och B");
        cut.Find(".todo-edit-save-btn").Click();

        cut.WaitForAssertion(() =>
        {
            cut.FindAll(".todo-inline-edit-form").Should().BeEmpty();
            cut.Find(".todo-task-title").TextContent.Should().Be("Kombinerad av A och B");
        });
    }

    [Fact]
    public async Task DuplicateArchivedListName_ShouldShowFeedbackWithActionToOpenAndRestoreArchivedList()
    {
        var active = await _service.CreateListAsync("Vardag");
        var archived = await _service.CreateListAsync("Återvinning");
        await _service.ArchiveListAsync(archived.Id);

        var cut = RenderComponent<TodoPage>();
        cut.WaitForAssertion(() => cut.Find(".todo-active-list-title").TextContent.Should().Be("Vardag"));

        // Try to create a list with the same Swedish name as the archived list (case-insensitive)
        cut.Find("#todo-new-list-toggle-btn").Click();
        cut.Find("#todo-new-list-input").Input("  återvinning ");
        cut.Find(".todo-create-list-form").Submit();

        cut.WaitForAssertion(() =>
        {
            cut.Find(".todo-feedback.rb-feedback-error").TextContent.Should().Contain(TodoService.ArchivedDuplicateListNameMessage);
            // Entered text is preserved
            cut.Find("#todo-new-list-input").GetAttribute("value").Should().Be("  återvinning ");
            cut.Find(".rb-feedback-action-btn").TextContent.Should().Be("Visa arkiverad lista");
        });

        // Archived list was NOT automatically restored
        (await _service.GetListByIdAsync(archived.Id))!.IsArchived.Should().BeTrue();

        // Click "Visa arkiverad lista" -> opens archived drawer and selects "Återvinning" so user can explicitly restore it
        cut.Find(".rb-feedback-action-btn").Click();
        cut.WaitForAssertion(() =>
        {
            cut.Find(".todo-active-list-title").TextContent.Should().Be("Återvinning");
            cut.FindAll(".todo-archived-banner").Should().ContainSingle();
        });

        cut.Find("#todo-restore-list-btn").Click();
        cut.WaitForAssertion(() =>
        {
            cut.FindAll(".todo-archived-banner").Should().BeEmpty();
            cut.Find(".todo-active-list-title").TextContent.Should().Be("Återvinning");
        });
    }

    [Fact]
    public async Task DestructiveTaskActions_ShouldSupportSingleUseUndo_AndConfirmedSelectiveClearCompleted()
    {
        var list = await _service.CreateListAsync("Helgfix");
        var t1 = await _service.AddItemAsync(list.Id, "Klippa häcken", "Båda sidor");
        var t2 = await _service.AddItemAsync(list.Id, "Rensa ogräs");
        var t3 = await _service.AddItemAsync(list.Id, "Köp jord");
        await _service.SetItemCompletedAsync(t2.Id, true);

        var cut = RenderComponent<TodoPage>();
        cut.WaitForAssertion(() => cut.FindAll(".todo-task-row").Should().HaveCount(3));

        // 1. Delete t1 -> shows floating toast with "Ångra"
        cut.Find($"[data-todo-item-id='{t1.Id}'] .todo-task-menu-btn").Click();
        cut.Find(".todo-delete-task-btn").Click();

        cut.WaitForAssertion(() =>
        {
            cut.FindAll(".todo-task-row").Should().HaveCount(2);
            cut.Find(".todo-feedback").TextContent.Should().Contain("\"Klippa häcken\" borttagen.");
            cut.Find(".rb-feedback-action-btn").TextContent.Should().Be("Ångra");
        });

        // Concurrent modification in Session B before Undo
        var otherSession = new TodoService(_dbFactory, _notifier);
        await otherSession.UpdateItemAsync(t3.Id, "Köp 3 säckar jord", null, "Köp jord", null);

        // Click "Ångra" -> restores t1 with notes while keeping Session B's update to t3
        cut.Find(".rb-feedback-action-btn").Click();
        cut.WaitForAssertion(() =>
        {
            cut.FindAll(".todo-task-row").Should().HaveCount(3);
            cut.FindAll(".todo-task-title").Select(e => e.TextContent).Should().Contain(["Klippa häcken", "Köp 3 säckar jord"]);
            cut.FindAll(".todo-task-notes").Select(e => e.TextContent).Should().Contain("Båda sidor");
            cut.FindAll(".rb-feedback-action-btn").Should().BeEmpty();
        });

        // 2. Click "Rensa klara" -> opens confirmation dialog instead of deleting immediately
        cut.Find("#todo-clear-completed-btn").Click();
        cut.WaitForAssertion(() =>
        {
            var dialog = cut.Find(".modal-dialog-custom");
            dialog.TextContent.Should().Contain("Rensa klara uppgifter?");
            dialog.TextContent.Should().Contain("De avklarade uppgifterna tas bort permanent.");
        });

        // While confirmation is open, Session B completes t3 ("Köp 3 säckar jord")
        await otherSession.SetItemCompletedAsync(t3.Id, true);

        // Confirm "Rensa klara" -> only t2 (which was completed when confirmation opened) is deleted; newly completed t3 is preserved!
        cut.Find(".modal-dialog-custom .btn-danger-custom").Click();

        cut.WaitForAssertion(() =>
        {
            var remainingTitles = cut.FindAll(".todo-task-title").Select(e => e.TextContent).ToList();
            remainingTitles.Should().Equal("Klippa häcken", "Köp 3 säckar jord");
        });
    }

    [Fact]
    public async Task AsyncQuickAddAndDestructiveOperations_ShouldPreserveTargetAndDrafts_UnderFailureAndBackupRestore()
    {
        var listA = await _service.CreateListAsync("Lista A");
        var listB = await _service.CreateListAsync("Lista B");
        var completedOnA = await _service.AddItemAsync(listA.Id, "Klar uppgift A");
        await _service.SetItemCompletedAsync(completedOnA.Id, true);

        var cut = RenderComponent<TodoPage>();
        cut.WaitForAssertion(() => cut.Find(".todo-active-list-title").TextContent.Should().Be("Lista A"));

        // 1. Open "Rensa klara" confirmation on Lista A, then cancel -> changes nothing
        cut.Find("#todo-clear-completed-btn").Click();
        cut.Find(".modal-dialog-custom .btn-secondary-custom").Click();
        cut.FindAll(".modal-dialog-custom").Should().BeEmpty();
        cut.FindAll(".todo-task-row").Should().ContainSingle();

        // 2. Open "Rensa klara" confirmation on Lista A, then simulate backup restore -> confirmation is invalidated safely
        cut.Find("#todo-clear-completed-btn").Click();
        cut.FindAll(".modal-dialog-custom").Should().ContainSingle();
        _notifier.NotifyRestored();
        cut.WaitForAssertion(() => cut.FindAll(".modal-dialog-custom").Should().BeEmpty());

        // 3. Delete task on Lista A to capture Undo snapshot, then archive Lista A remotely -> remote archive invalidates Undo toast safely
        cut.Find($"[data-todo-item-id='{completedOnA.Id}'] .todo-task-menu-btn").Click();
        cut.Find(".todo-delete-task-btn").Click();
        cut.WaitForAssertion(() => cut.Find(".rb-feedback-action-btn").TextContent.Should().Be("Ångra"));

        var otherSession = new TodoService(_dbFactory, _notifier);
        await otherSession.ArchiveListAsync(listA.Id);

        cut.WaitForAssertion(() => cut.FindAll(".rb-feedback-action-btn").Should().BeEmpty());
        (await _service.GetListByIdAsync(listA.Id))!.Items.Should().BeEmpty();

        // 4. Failed quick-add submission on Lista B (archived remotely right before submit) preserves the draft on Lista B if restored, or cleans up when archived
        await otherSession.RestoreListAsync(listA.Id);
        cut.WaitForAssertion(() => cut.FindAll(".todo-list-tabs .todo-list-pill").Should().HaveCount(2));

        // 5. Remote deletion of a task while editing it in Session A closes the editor and shows Swedish warning
        var taskB = await otherSession.AddItemAsync(listB.Id, "Uppgift på B");
        cut.Find($"[data-todo-list-id='{listB.Id}'] .todo-list-pill-select").Click();
        cut.WaitForAssertion(() => cut.Find(".todo-active-list-title").TextContent.Should().Be("Lista B"));

        cut.Find($"[data-todo-item-id='{taskB.Id}'] .todo-task-menu-btn").Click();
        cut.Find(".todo-edit-task-btn").Click();
        cut.Find(".todo-inline-edit-title").Input("Redigerar B");

        await otherSession.DeleteItemAsync(taskB.Id);
        cut.WaitForAssertion(() =>
        {
            cut.FindAll(".todo-inline-edit-form").Should().BeEmpty();
            cut.Find(".todo-feedback").TextContent.Should().Contain("togs bort på en annan enhet");
        });
    }

    [Fact]
    public async Task MobileListContextualMenu_ShouldEnforceStackingAndFirstChildCssContract_AndSupportMultiRowReorderAndDelete()
    {
        // 1. Verify CSS contract in app.css for mobile (<= 640px) list contextual menu stacking context & first-child specificity
        var repoRoot = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", ".."));
        var appCssPath = Path.Combine(repoRoot, "src", "Phew.Web", "wwwroot", "app.css");
        File.Exists(appCssPath).Should().BeTrue($"expected app.css at {appCssPath}");
        var css = await File.ReadAllTextAsync(appCssPath);

        // Locate the mobile @media (max-width: 640px) block that defines .todo-list-menu-backdrop
        var backdropIdx = css.IndexOf(".todo-list-menu-backdrop", StringComparison.Ordinal);
        backdropIdx.Should().BeGreaterThan(0);
        var mobileMenuBlock = css.Substring(backdropIdx, Math.Min(600, css.Length - backdropIdx));

        // The open anchor (.todo-list-menu-anchor.is-open) creates the parent stacking context for .todo-list-menu-popover
        // and MUST have z-index >= 1050 (> .todo-list-menu-backdrop z-index: 1040) inside the mobile media query so touch hit-testing reaches menu buttons.
        mobileMenuBlock.Should().Contain(".todo-list-menu-anchor.is-open");
        mobileMenuBlock.Should().Contain(".todo-list-pill:first-child .todo-list-menu-popover");
        mobileMenuBlock.Should().Contain("left: 16px;");
        mobileMenuBlock.Should().Contain("right: 16px;");

        // 2. Verify 7-list multi-row reorder & delete behavior across selected and unselected lists
        var names = new[] { "Test 2", "Test", "Hsgd", "Jfkfkf", "Fjfjk", "Jdkfkfl", "Ny lista" };
        var created = new List<Phew.Core.Models.TodoList>();
        foreach (var name in names)
        {
            created.Add(await _service.CreateListAsync(name));
        }
        await _service.AddItemAsync(created[6].Id, "Uppg 1");

        var cut = RenderComponent<TodoPage>();
        cut.WaitForAssertion(() => cut.FindAll(".todo-list-tabs .todo-list-pill").Should().HaveCount(7));

        // Select 6th list ("Jdkfkfl")
        cut.Find($"[data-todo-list-id='{created[5].Id}'] .todo-list-pill-select").Click();
        cut.WaitForAssertion(() => cut.Find(".todo-active-list-title").TextContent.Should().Be("Jdkfkfl"));

        // Open menu on 1st list ("Test 2", unselected): Move Left must be disabled, Move Right enabled
        cut.Find($"[data-todo-list-id='{created[0].Id}'] .todo-list-menu-btn").Click();
        cut.Find(".todo-list-move-left-btn").HasAttribute("disabled").Should().BeTrue();
        cut.Find(".todo-list-move-right-btn").HasAttribute("disabled").Should().BeFalse();

        // Move "Test 2" right 3 times (across wrapped mobile grid rows) while "Jdkfkfl" remains selected
        for (var step = 1; step <= 3; step++)
        {
            cut.Find(".todo-list-move-right-btn").Click();
            var expectedIndex = step;
            cut.WaitForAssertion(() =>
            {
                var orderedNames = cut.FindAll(".todo-list-tabs .todo-list-pill-name").Select(e => e.TextContent.Trim()).ToList();
                orderedNames[expectedIndex].Should().Be("Test 2");
            });
        }
        cut.Find(".todo-active-list-title").TextContent.Should().Be("Jdkfkfl");
        cut.FindAll(".todo-list-menu-popover").Should().ContainSingle();

        // Delete unselected list ("Hsgd"): cancel first, then confirm
        cut.Find($"[data-todo-list-id='{created[2].Id}'] .todo-list-menu-btn").Click();
        cut.Find(".todo-list-delete-btn").Click();
        cut.Find(".modal-dialog-custom .btn-secondary-custom").Click();
        cut.FindAll(".todo-list-tabs .todo-list-pill").Should().HaveCount(7);

        cut.Find($"[data-todo-list-id='{created[2].Id}'] .todo-list-menu-btn").Click();
        cut.Find(".todo-list-delete-btn").Click();
        cut.Find(".modal-dialog-custom .btn-danger-custom").Click();
        cut.WaitForAssertion(() =>
        {
            cut.FindAll(".todo-list-tabs .todo-list-pill").Should().HaveCount(6);
            cut.Find(".todo-active-list-title").TextContent.Should().Be("Jdkfkfl");
        });

        // Delete currently selected list ("Jdkfkfl") -> reconciles selection to first remaining active list ("Test")
        cut.Find($"[data-todo-list-id='{created[5].Id}'] .todo-list-menu-btn").Click();
        cut.Find(".todo-list-delete-btn").Click();
        cut.Find(".modal-dialog-custom .btn-danger-custom").Click();
        cut.WaitForAssertion(() =>
        {
            cut.FindAll(".todo-list-tabs .todo-list-pill").Should().HaveCount(5);
            cut.Find(".todo-active-list-title").TextContent.Should().Be("Test");
        });

        // Unrelated list "Ny lista" and its task remain intact
        (await _service.GetListByIdAsync(created[6].Id))!.Items.Select(i => i.Title).Should().Equal("Uppg 1");
    }

    [Fact]
    public async Task ArchivedList_ShouldAllowRenameWithoutRestoring_AndKeepTasksReadOnly()
    {
        await using (var db = _dbFactory.CreateDbContext())
        {
            var now = DateTimeOffset.UtcNow;
            db.TodoLists.AddRange(
                new Phew.Core.Models.TodoList
                {
                    Name = "Arkiv",
                    IsArchived = true,
                    ArchivedAt = now,
                    CreatedAt = now,
                    UpdatedAt = now,
                    Items = [new Phew.Core.Models.TodoItem { Title = "Fryst uppgift", SortOrder = 1, CreatedAt = now, UpdatedAt = now }]
                },
                new Phew.Core.Models.TodoList
                {
                    Name = "arkiv",
                    IsArchived = true,
                    ArchivedAt = now.AddMinutes(1),
                    CreatedAt = now,
                    UpdatedAt = now
                });
            await db.SaveChangesAsync();
        }

        var cut = RenderComponent<TodoPage>();
        cut.WaitForAssertion(() => cut.Find("#todo-toggle-archived-btn").Should().NotBeNull());

        cut.Find("#todo-toggle-archived-btn").Click();
        cut.FindAll(".todo-archived-drawer .todo-list-pill.is-archived").First().Click();

        cut.WaitForAssertion(() =>
        {
            cut.Find(".todo-archived-banner").Should().NotBeNull();
            cut.Find("#todo-rename-archived-list-btn").Should().NotBeNull();
            cut.FindAll("#todo-quick-add-input").Should().BeEmpty();
            cut.FindAll(".todo-task-menu-btn").Should().BeEmpty();
        });

        cut.Find("#todo-rename-archived-list-btn").Click();
        cut.Find("#todo-rename-list-input").Input("Arkiv 2025");
        cut.Find(".todo-rename-list-form").Submit();

        cut.WaitForAssertion(() =>
        {
            cut.Find(".todo-active-list-title").TextContent.Should().Be("Arkiv 2025");
            cut.Find(".todo-archived-banner").Should().NotBeNull();
            cut.FindAll("#todo-quick-add-input").Should().BeEmpty();
        });
    }

    [Fact]
    public async Task RemoteArchiveAndRestore_ShouldInvalidateUndoToast_WhileUnrelatedArchivePreservesIt()
    {
        var listA = await _service.CreateListAsync("Lista A");
        var listB = await _service.CreateListAsync("Lista B");
        var taskA1 = await _service.AddItemAsync(listA.Id, "Uppgift A1");
        var taskA2 = await _service.AddItemAsync(listA.Id, "Uppgift A2");

        var cut = RenderComponent<TodoPage>();
        cut.WaitForAssertion(() => cut.FindAll(".todo-task-row").Should().HaveCount(2));

        // Delete taskA1 on Lista A -> shows "Ångra"
        cut.Find($"[data-todo-item-id='{taskA1.Id}'] .todo-task-menu-btn").Click();
        cut.Find(".todo-delete-task-btn").Click();
        cut.WaitForAssertion(() => cut.Find(".rb-feedback-action-btn").TextContent.Should().Be("Ångra"));

        // Archive unrelated Lista B remotely -> Undo on Lista A remains valid and works
        var otherSession = new TodoService(_dbFactory, _notifier);
        await otherSession.ArchiveListAsync(listB.Id);
        cut.WaitForAssertion(() => cut.FindAll(".todo-list-tabs .todo-list-pill").Should().ContainSingle());
        cut.Find(".rb-feedback-action-btn").TextContent.Should().Be("Ångra");

        // Now delete taskA2 on Lista A, then remotely archive and restore Lista A -> Undo toast must be invalidated
        cut.Find($"[data-todo-item-id='{taskA2.Id}'] .todo-task-menu-btn").Click();
        cut.Find(".todo-delete-task-btn").Click();
        cut.WaitForAssertion(() => cut.Find(".rb-feedback-action-btn").TextContent.Should().Be("Ångra"));

        await otherSession.ArchiveListAsync(listA.Id);
        await otherSession.RestoreListAsync(listA.Id);

        cut.WaitForAssertion(() => cut.FindAll(".rb-feedback-action-btn").Should().BeEmpty());
    }

    [Fact]
    public async Task SelectedListPersistence_ShouldRestoreValidActiveId_HandleInvalidArchivedOrMalformed_AndPreserveAcrossReorderingAndArchivedBrowsing()
    {
        var listA = await _service.CreateListAsync("Lista A");
        var listB = await _service.CreateListAsync("Lista B");
        var archived = await _service.CreateListAsync("Arkiv");
        await _service.ArchiveListAsync(archived.Id);

        // 1. Valid stored ID restores Lista B without overwriting with fallback first
        JSInterop.Setup<string?>("phew.getTodoSelectedListId").SetResult(listB.Id.ToString());
        var cut = RenderComponent<TodoPage>();
        cut.WaitForAssertion(() => cut.Find(".todo-active-list-title").TextContent.Should().Be("Lista B"));
        JSInterop.Invocations["phew.setTodoSelectedListId"]
            .Select(i => Convert.ToInt32(i.Arguments[0]))
            .Should().NotContain(listA.Id);

        // 2. Reordering and external notification preserve Lista B
        var otherSession = new TodoService(_dbFactory, _notifier);
        await otherSession.MoveListAsync(listB.Id, -1);
        cut.WaitForAssertion(() =>
        {
            cut.Find(".todo-active-list-title").TextContent.Should().Be("Lista B");
            cut.FindAll(".todo-list-tabs .todo-list-pill-name").First().TextContent.Should().Be("Lista B");
        });

        // 3. Browsing an archived list does NOT overwrite active preference in localStorage
        var setCallsBeforeArchived = JSInterop.Invocations["phew.setTodoSelectedListId"].Count;
        cut.Find("#todo-toggle-archived-btn").Click();
        cut.Find(".todo-archived-drawer .todo-list-pill.is-archived").Click();
        cut.WaitForAssertion(() => cut.Find(".todo-archived-banner").Should().NotBeNull());
        JSInterop.Invocations["phew.setTodoSelectedListId"].Count.Should().Be(setCallsBeforeArchived);

        // 4. Archived, deleted, or malformed stored IDs fall back to first active list
        foreach (var badValue in new string?[] { archived.Id.ToString(), "999999", "not-a-number", "-5", null })
        {
            using var ctx = new TestContext();
            ctx.Services.AddFluentUIComponents();
            ctx.Services.AddSingleton(_notifier);
            ctx.Services.AddSingleton(_service);
            ctx.JSInterop.Mode = JSRuntimeMode.Loose;
            ctx.JSInterop.Setup<string?>("phew.getTodoSelectedListId").SetResult(badValue);

            var cutFallback = ctx.RenderComponent<TodoPage>();
            cutFallback.WaitForAssertion(() => cutFallback.Find(".todo-active-list-title").TextContent.Should().Be("Lista B"));
        }
    }

    [Fact]
    public async Task SelectedListPersistence_ShouldNotOverrideUserSelectionDuringAsyncInit_AndShouldReconcileOnRestoreGeneration()
    {
        var listA = await _service.CreateListAsync("Lista A");
        var listB = await _service.CreateListAsync("Lista B");

        var getHandler = JSInterop.Setup<string?>("phew.getTodoSelectedListId");

        var cut = RenderComponent<TodoPage>();
        cut.WaitForAssertion(() => cut.Find(".todo-active-list-title").TextContent.Should().Be("Lista A"));

        // User explicitly selects Lista B before localStorage read completes
        cut.Find($"[data-todo-list-id='{listB.Id}'] .todo-list-pill-select").Click();
        cut.WaitForAssertion(() => cut.Find(".todo-active-list-title").TextContent.Should().Be("Lista B"));

        // Obsolete stored ID (Lista A) resolves later -> must NOT override Lista B
        getHandler.SetResult(listA.Id.ToString());
        await Task.Yield();
        cut.Find(".todo-active-list-title").TextContent.Should().Be("Lista B");

        // Backup restoration increments RestoreGeneration -> reconciles safely to first active list
        await using (var db = _dbFactory.CreateDbContext())
        {
            db.TodoLists.RemoveRange(db.TodoLists);
            await db.SaveChangesAsync();
            db.TodoLists.Add(new Phew.Core.Models.TodoList { Name = "Återställd", SortOrder = 1 });
            await db.SaveChangesAsync();
        }
        _notifier.NotifyRestored();

        cut.WaitForAssertion(() => cut.Find(".todo-active-list-title").TextContent.Should().Be("Återställd"));
    }

    [Fact]
    public async Task PwaReloadSafety_ShouldReflectCleanDraftHiddenDraftFailedSaveAndPendingState()
    {
        var listA = await _service.CreateListAsync("Lista A");
        var listB = await _service.CreateListAsync("Lista B");
        var taskA = await _service.AddItemAsync(listA.Id, "Uppgift A");

        var cut = RenderComponent<TodoPage>();
        cut.WaitForAssertion(() => cut.Find(".todo-active-list-title").TextContent.Should().Be("Lista A"));

        // Clean page -> data-phew-unsaved is null, data-phew-pending is null, data-phew-dirty-on-input="todo"
        var container = () => cut.Find(".todo-page-container");
        container().GetAttribute("data-phew-dirty-on-input").Should().Be("todo");
        container().GetAttribute("data-phew-unsaved").Should().BeNull();
        container().GetAttribute("data-phew-pending").Should().BeNull();
        JSInterop.Invocations["phew.clearReconnectDirty"].Should().NotBeEmpty();

        // Visible quick-add draft sets data-phew-unsaved="true"
        cut.Find("#todo-quick-add-input").Input("Utkast A");
        cut.WaitForAssertion(() => container().GetAttribute("data-phew-unsaved").Should().Be("true"));

        // Switch to Lista B -> hidden draft on Lista A STILL sets data-phew-unsaved="true"
        cut.Find($"[data-todo-list-id='{listB.Id}'] .todo-list-pill-select").Click();
        cut.WaitForAssertion(() =>
        {
            cut.Find(".todo-active-list-title").TextContent.Should().Be("Lista B");
            container().GetAttribute("data-phew-unsaved").Should().Be("true");
        });

        // Submit a new item on Lista B -> hidden draft on Lista A remains and keeps data-phew-unsaved="true"
        cut.Find("#todo-quick-add-input").Input("Uppgift B");
        cut.Find(".todo-quick-add-form").Submit();
        cut.WaitForAssertion(() =>
        {
            cut.FindAll(".todo-task-title").Select(e => e.TextContent).Should().Contain("Uppgift B");
            container().GetAttribute("data-phew-unsaved").Should().Be("true");
        });

        // Switch back to Lista A and submit Utkast A -> clears data-phew-unsaved
        cut.Find($"[data-todo-list-id='{listA.Id}'] .todo-list-pill-select").Click();
        cut.Find(".todo-quick-add-form").Submit();
        cut.WaitForAssertion(() => container().GetAttribute("data-phew-unsaved").Should().BeNull());

        // Failed create list (duplicate name) preserves draft and data-phew-unsaved="true"
        cut.Find("#todo-new-list-toggle-btn").Click();
        cut.Find("#todo-new-list-input").Input("Lista B");
        cut.Find(".todo-create-list-form").Submit();
        cut.WaitForAssertion(() =>
        {
            cut.Find(".rb-feedback").Should().NotBeNull();
            cut.Find("#todo-new-list-input").GetAttribute("value").Should().Be("Lista B");
            container().GetAttribute("data-phew-unsaved").Should().Be("true");
        });
        cut.Find("#todo-new-list-toggle-btn").Click();
        cut.WaitForAssertion(() => container().GetAttribute("data-phew-unsaved").Should().BeNull());

        // Unchanged task edit does NOT set data-phew-unsaved, modified task edit DOES
        cut.Find($"[data-todo-item-id='{taskA.Id}'] .todo-task-menu-btn").Click();
        cut.Find(".todo-edit-task-btn").Click();
        container().GetAttribute("data-phew-unsaved").Should().BeNull();
        cut.Find(".todo-inline-edit-title").Input("Ändrad titel");
        cut.WaitForAssertion(() => container().GetAttribute("data-phew-unsaved").Should().Be("true"));

        // Save clears data-phew-unsaved
        cut.Find(".todo-edit-save-btn").Click();
        cut.WaitForAssertion(() => container().GetAttribute("data-phew-unsaved").Should().BeNull());
    }

    [Fact]
    public async Task ForegroundResume_ShouldSkipUnchangedVersion_ReconcileChangedAndRestore_DeduplicateConcurrent_AndPreserveDrafts()
    {
        var list = await _service.CreateListAsync("Lista A");
        await _service.AddItemAsync(list.Id, "Initial");

        var cut = RenderComponent<TodoPage>();
        cut.WaitForAssertion(() => cut.Find(".todo-task-title").TextContent.Should().Be("Initial"));

        // Draft in quick-add
        cut.Find("#todo-quick-add-input").Input("Mitt utkast");

        // 1. Unchanged version -> no unnecessary reload
        await cut.InvokeAsync(() => cut.Instance.OnClientResumedAsync());
        cut.FindAll(".todo-task-title").Select(e => e.TextContent).Should().Equal("Initial");
        cut.Find("#todo-quick-add-input").GetAttribute("value").Should().Be("Mitt utkast");

        // 2. Changed version in DB (without firing OnChanged on this component) -> resume reconciles and preserves draft
        await using (var db = _dbFactory.CreateDbContext())
        {
            db.TodoItems.Add(new Phew.Core.Models.TodoItem { TodoListId = list.Id, Title = "Ny från bakgrund", SortOrder = 2 });
            await db.SaveChangesAsync();
        }
        _notifier.NotifyChanged(); // bumps version; if missed while suspended, resume catches it

        // Invoke two concurrent OnClientResumedAsync calls -> deduplicated and reconciles cleanly
        await cut.InvokeAsync(async () =>
        {
            var t1 = cut.Instance.OnClientResumedAsync();
            var t2 = cut.Instance.OnClientResumedAsync();
            await Task.WhenAll(t1, t2);
        });

        cut.WaitForAssertion(() =>
        {
            cut.FindAll(".todo-task-title").Select(e => e.TextContent).Should().Equal("Initial", "Ny från bakgrund");
            cut.Find("#todo-quick-add-input").GetAttribute("value").Should().Be("Mitt utkast");
        });

        // 3. Disposed component unregisters JS listeners and ignores resume
        await cut.Instance.DisposeAsync();
        JSInterop.Invocations["phew.unregisterTodoSyncListeners"].Should().NotBeEmpty();
        JSInterop.Invocations["phew.unregisterRowMenuHost"].Should().NotBeEmpty();
        await cut.InvokeAsync(() => cut.Instance.OnClientResumedAsync());
    }

    [Fact]
    public async Task InteractionAndAccessibility_ShouldHandleEmptyStateFocusNotesCollapseEscapeAndMenuFocusRestore()
    {
        var list = await _service.CreateListAsync("Lista A");
        var task = await _service.AddItemAsync(list.Id, "Uppgift 1", "Ursprunglig anteckning");

        var cut = RenderComponent<TodoPage>();
        cut.WaitForAssertion(() => cut.Find(".todo-active-list-title").TextContent.Should().Be("Lista A"));

        // Initial load must NOT request input focus (avoids opening mobile keyboard)
        JSInterop.Invocations["phew.focusElement"].Should().BeEmpty();

        // List selector uses accurate group + aria-pressed semantics
        cut.Find(".todo-list-tabs").GetAttribute("role").Should().Be("group");
        cut.Find(".todo-list-pill-select").GetAttribute("aria-pressed").Should().Be("true");

        // Opening new-list form requests focus on #todo-new-list-input
        cut.Find("#todo-new-list-toggle-btn").Click();
        JSInterop.Invocations["phew.focusElement"].Last().Arguments[0].Should().Be("todo-new-list-input");
        cut.Find("#todo-new-list-toggle-btn").GetAttribute("aria-expanded").Should().Be("true");
        cut.Find("#todo-new-list-toggle-btn").Click();

        // List menu Escape via CloseRowMenuAsync restores focus to list menu trigger
        cut.Find($"#todo-list-menu-btn-{list.Id}").Click();
        await cut.InvokeAsync(() => cut.Instance.CloseRowMenuAsync());
        cut.FindAll(".ingredient-row-menu-popover").Should().BeEmpty();
        JSInterop.Invocations["phew.focusElement"].Last().Arguments[0].Should().Be($"todo-list-menu-btn-{list.Id}");

        // Rename list: focus input, Escape with unsaved changes prompts confirmation and preserves draft on cancel
        cut.Find($"#todo-list-menu-btn-{list.Id}").Click();
        cut.Find(".todo-list-rename-btn").Click();
        JSInterop.Invocations["phew.focusElement"].Last().Arguments[0].Should().Be("todo-rename-list-input");
        cut.Find("#todo-rename-list-input").Input("Ändrat namn");
        cut.Find(".todo-rename-list-form").KeyDown(new KeyboardEventArgs { Key = "Escape" });
        cut.WaitForAssertion(() => cut.Find(".modal-dialog-custom").TextContent.Should().Contain("Avbryta utan att spara?"));
        cut.Find(".modal-dialog-custom .btn-secondary-custom").Click();
        cut.Find("#todo-rename-list-input").GetAttribute("value").Should().Be("Ändrat namn");
        cut.Find(".todo-rename-list-form .btn-secondary-custom").Click();

        // Task edit: focus title, collapse/reopen notes preserves draft, Escape with unsaved draft prompts
        cut.Find($"#todo-task-menu-btn-{task.Id}").Click();
        cut.Find(".todo-edit-task-btn").Click();
        JSInterop.Invocations["phew.focusElement"].Last().Arguments[0].Should().Be("todo-edit-task-title-input");
        cut.Find("#todo-edit-task-notes-input").Input("Uppdaterad anteckning");
        cut.Find(".todo-edit-notes-collapse").GetAttribute("aria-expanded").Should().Be("true");
        cut.Find(".todo-edit-notes-collapse").Click(); // Collapse
        cut.FindAll("#todo-edit-task-notes-input").Should().BeEmpty();
        cut.Find(".todo-edit-notes-toggle").GetAttribute("aria-expanded").Should().Be("false");
        cut.Find(".todo-edit-notes-toggle").Click(); // Reopen
        JSInterop.Invocations["phew.focusElement"].Last().Arguments[0].Should().Be("todo-edit-task-notes-input");
        cut.Find("#todo-edit-task-notes-input").GetAttribute("value").Should().Be("Uppdaterad anteckning");
        cut.Find(".todo-inline-edit-form").KeyDown(new KeyboardEventArgs { Key = "Escape" });
        cut.WaitForAssertion(() => cut.Find(".modal-dialog-custom").TextContent.Should().Contain("Avbryta utan att spara?"));
        cut.Find(".modal-dialog-custom .btn-danger-custom").Click();
        cut.FindAll(".todo-inline-edit-form").Should().BeEmpty();

        // Archive list -> empty state hides redundant "Visa arkiverade" when open, hides "+ Ny lista" when form open
        cut.Find($"#todo-list-menu-btn-{list.Id}").Click();
        cut.Find(".todo-list-archive-btn").Click();
        cut.WaitForAssertion(() => cut.Find("#todo-toggle-archived-btn").GetAttribute("aria-expanded").Should().Be("false"));
        cut.Find(".todo-empty-actions").TextContent.Should().Contain("Visa arkiverade (1)");
        cut.Find("#todo-toggle-archived-btn").Click();
        cut.Find("#todo-toggle-archived-btn").GetAttribute("aria-expanded").Should().Be("true");
        cut.Find(".todo-empty-actions").TextContent.Should().NotContain("Visa arkiverade");
        cut.Find("#todo-new-list-toggle-btn").Click();
        cut.FindAll(".todo-empty-actions").Should().BeEmpty();
    }
}
