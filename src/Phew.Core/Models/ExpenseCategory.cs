namespace Phew.Core.Models;

/// <summary>
/// Represents a household finance expense category.
/// Separated from recipe <see cref="Category"/> so financial categories can evolve independently
/// (e.g., icons, archiving, analytics grouping, OCR mapping) without affecting recipes or weekly menus.
/// </summary>
public class ExpenseCategory
{
    public const int MaxKeyLength = 50;
    public const int MaxNameLength = 100;
    public const int MaxIconKeyLength = 50;
    public const int MaxColorHexLength = 9;

    public int Id { get; set; }

    /// <summary>
    /// Stable semantic key (e.g. "groceries", "housing") used for analytics, icons, and future OCR mapping.
    /// </summary>
    public string Key { get; set; } = string.Empty;

    public string Name { get; set; } = string.Empty;
    public string? IconKey { get; set; }
    public string? ColorHex { get; set; }
    public int SortOrder { get; set; }
    public bool IsSystem { get; set; } = true;
    public bool IsArchived { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }

    public List<Expense> Expenses { get; set; } = new();
}

/// <summary>
/// Default household finance categories seeded on initialization.
/// </summary>
public static class DefaultExpenseCategories
{
    public sealed record Definition(string Key, string Name, string IconKey, string ColorHex, int SortOrder);

    public static readonly IReadOnlyList<Definition> All =
    [
        new("housing", "Boende", "home", "#397b4d", 1),
        new("groceries", "Mat & livsmedel", "cart", "#2a9d8f", 2),
        new("transportation", "Transport", "vehicle", "#457b9d", 3),
        new("children-activities", "Barn & fritid", "people", "#e9c46a", 4),
        new("subscriptions", "Abonnemang", "repeat", "#6c757d", 5),
        new("healthcare", "Hälsa", "heart", "#e07a5f", 6),
        new("clothing", "Kläder", "shirt", "#8e6c88", 7),
        new("restaurants-entertainment", "Restaurang & nöje", "food", "#f2a65a", 8),
        new("travel-holidays", "Resor & semester", "airplane", "#3a86a8", 9),
        new("insurance", "Försäkringar", "shield", "#4f6d7a", 10),
        new("home-garden", "Hem & trädgård", "leaf", "#588157", 11),
        new("other", "Övrigt", "more", "#7f8c8d", 12)
    ];
}
