using Phew.Core.Models;

namespace Phew.Core.Services;

public static class ShoppingProposalAdapters
{
    public static ShoppingProposalModel FromRecipePreview(RecipeShoppingPreview? preview)
    {
        if (preview == null)
        {
            return new ShoppingProposalModel
            {
                Context = new ShoppingProposalContext
                {
                    Origin = ShoppingProposalOrigin.Recipe
                },
                PreviewStamp = string.Empty,
                Items = [],
                SupportsAlreadyAddedSection = false,
                CanConfirm = false,
                EmptyStateTitle = "Receptet innehåller inga ingredienser."
            };
        }

        var items = preview.Items
            .Select(item => new ShoppingProposalItem(
                ShoppingImportPreviewHelper.FromRecipeItem(item),
                item.IsSelectedByDefault))
            .ToList();

        return new ShoppingProposalModel
        {
            Context = new ShoppingProposalContext
            {
                Origin = ShoppingProposalOrigin.Recipe,
                RecipeTitle = preview.RecipeTitle,
                BaseServings = preview.BaseServings,
                TargetServings = preview.TargetServings,
                ServingsUnit = preview.ServingsUnit
            },
            PreviewStamp = preview.PreviewStamp,
            Items = items,
            SupportsAlreadyAddedSection = false,
            CanConfirm = items.Count > 0,
            EmptyItemsTitle = items.Count == 0 ? "Receptet innehåller inga ingredienser." : null
        };
    }

    public static ShoppingProposalModel FromWeeklyMenuPreview(
        WeeklyMenuShoppingPreview? preview,
        CalendarWeek currentWeek,
        DateOnly referenceToday,
        bool allowWeekNavigation)
    {
        var effectiveWeek = preview is { CalendarWeek.IsoYear: > 0 }
            ? preview.CalendarWeek
            : currentWeek;

        if (preview == null || !preview.HasSavedMenu)
        {
            return new ShoppingProposalModel
            {
                Context = new ShoppingProposalContext
                {
                    Origin = ShoppingProposalOrigin.WeeklyMenu,
                    CalendarWeek = effectiveWeek,
                    HasSavedMenu = false,
                    MenuStatus = WeeklyMenuStatus.Draft,
                    AllowWeekNavigation = allowWeekNavigation,
                    ReferenceToday = referenceToday
                },
                PreviewStamp = preview?.PreviewStamp ?? string.Empty,
                Items = [],
                SupportsAlreadyAddedSection = true,
                CanConfirm = false,
                EmptyStateTitle = $"Ingen sparad veckomeny för vecka {effectiveWeek.IsoWeek}, {effectiveWeek.IsoYear}.",
                EmptyStateDescription = "Planera och spara en veckomeny under Veckomeny för att kunna lägga till dess ingredienser härifrån."
            };
        }

        if (preview.PlannedMeals.Count == 0)
        {
            return new ShoppingProposalModel
            {
                Context = new ShoppingProposalContext
                {
                    Origin = ShoppingProposalOrigin.WeeklyMenu,
                    CalendarWeek = effectiveWeek,
                    HasSavedMenu = true,
                    MenuStatus = preview.Status,
                    AllowWeekNavigation = allowWeekNavigation,
                    ReferenceToday = referenceToday
                },
                PreviewStamp = preview.PreviewStamp,
                Items = [],
                SupportsAlreadyAddedSection = true,
                CanConfirm = false,
                EmptyStateTitle = $"Inga planerade recept under vecka {effectiveWeek.IsoWeek}.",
                EmptyStateDescription = "Alla sju dagar i veckomenyn är tomma."
            };
        }

        var items = preview.Items
            .Select(item => new ShoppingProposalItem(
                ShoppingImportPreviewHelper.FromWeeklyMenuItem(item, GetShortItemStatus(item)),
                item.IsSelectedByDefault))
            .ToList();

        return new ShoppingProposalModel
        {
            Context = new ShoppingProposalContext
            {
                Origin = ShoppingProposalOrigin.WeeklyMenu,
                CalendarWeek = effectiveWeek,
                HasSavedMenu = true,
                MenuStatus = preview.Status,
                AllowWeekNavigation = allowWeekNavigation,
                ReferenceToday = referenceToday
            },
            PreviewStamp = preview.PreviewStamp,
            Items = items,
            PlannedMeals = preview.PlannedMeals,
            ShowReplacedMealsNotice = preview.HasReplacedOrClearedMealsWithPriorAdditions,
            SupportsAlreadyAddedSection = true,
            CanConfirm = preview.Status == WeeklyMenuStatus.Confirmed && items.Count > 0,
            EmptyItemsTitle = items.Count == 0 ? "De valda recepten innehåller inga ingredienser." : null
        };
    }

    public static string? GetShortItemStatus(WeeklyMenuPreviewItemDto row)
    {
        if (row.IsAlreadyAdded)
        {
            return row.WasRemovedFromShoppingList
                ? "Borttagen ur inköpslistan · Kryssa i för att lägga till på nytt"
                : "Redan tillagd";
        }

        var deltaDays = row.SourceContributions
            .Where(c => c.IsPortionIncreaseDelta)
            .Select(c => GetSwedishDayNameLower(c.DayIndex))
            .Distinct()
            .ToList();

        if (deltaDays.Count > 0)
        {
            return $"Komplettering för {string.Join(", ", deltaDays)}";
        }

        if (!string.IsNullOrWhiteSpace(row.AlreadyAddedSummary))
        {
            var allDays = row.SourceContributions
                .Select(c => GetSwedishDayNameLower(c.DayIndex))
                .Distinct()
                .ToList();
            return allDays.Count > 0
                ? $"Komplettering för {string.Join(", ", allDays)}"
                : "Komplettering";
        }

        return null;
    }

    private static string GetSwedishDayNameLower(int dayIndex) => dayIndex switch
    {
        0 => "måndag",
        1 => "tisdag",
        2 => "onsdag",
        3 => "torsdag",
        4 => "fredag",
        5 => "lördag",
        6 => "söndag",
        _ => $"dag {dayIndex + 1}"
    };
}
