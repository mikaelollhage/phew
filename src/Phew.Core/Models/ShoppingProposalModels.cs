using Phew.Core.Services;

namespace Phew.Core.Models;

public enum ShoppingProposalOrigin
{
    Recipe = 0,
    WeeklyMenu = 1
}

public sealed class ShoppingProposalContext
{
    public required ShoppingProposalOrigin Origin { get; init; }

    // Recipe origin metadata
    public string? RecipeTitle { get; init; }
    public int BaseServings { get; init; }
    public int TargetServings { get; init; }
    public string? ServingsUnit { get; init; }

    // Weekly menu origin metadata
    public CalendarWeek? CalendarWeek { get; init; }
    public bool HasSavedMenu { get; init; }
    public WeeklyMenuStatus? MenuStatus { get; init; }
    public bool AllowWeekNavigation { get; init; }
    public DateOnly ReferenceToday { get; init; }

    public bool ShowDraftBanner =>
        Origin == ShoppingProposalOrigin.WeeklyMenu
        && HasSavedMenu
        && MenuStatus == WeeklyMenuStatus.Draft;
}

public sealed record ShoppingProposalItem(
    ShoppingImportSourceEntry Entry,
    bool IsSelectedByDefault);

public sealed class ShoppingProposalModel
{
    public required ShoppingProposalContext Context { get; init; }
    public required string PreviewStamp { get; init; }
    public required IReadOnlyList<ShoppingProposalItem> Items { get; init; }
    public IReadOnlyList<WeeklyMenuPlannedMealDto> PlannedMeals { get; init; } = [];
    public bool ShowReplacedMealsNotice { get; init; }
    public bool SupportsAlreadyAddedSection { get; init; }
    public bool CanConfirm { get; init; }
    public string? EmptyStateTitle { get; init; }
    public string? EmptyStateDescription { get; init; }
    public string? EmptyItemsTitle { get; init; }
}

public sealed record ShoppingProposalConfirmSelection(
    IReadOnlyList<string> SelectedPreviewItemKeys,
    IReadOnlyList<string> QuantityFreePreviewItemKeys);
