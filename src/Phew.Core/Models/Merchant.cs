namespace Phew.Core.Models;

/// <summary>
/// Persistent household finance merchant or payment recipient.
/// </summary>
public class Merchant
{
    public const int MaxNameLength = 150;

    public int Id { get; set; }
    public string Name { get; set; } = string.Empty;
    public string NormalizedName { get; set; } = string.Empty;
    public int DefaultCategoryId { get; set; }
    public ExpenseCategory DefaultCategory { get; set; } = null!;
    public bool IsArchived { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }

    public List<MerchantAlias> Aliases { get; set; } = new();
    public List<Expense> Expenses { get; set; } = new();
}
