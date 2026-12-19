namespace Phew.Core.Models;

public enum ShoppingImportQuantityMode
{
    QuantityFree = 0,
    WithQuantity = 1
}

public sealed class UpdateShoppingItemRequest
{
    public decimal? Quantity { get; set; }
    public decimal? QuantityMax { get; set; }
    public string? Unit { get; set; }
    public string Name { get; set; } = string.Empty;
    public string? Comment { get; set; }
}

public sealed class MoveShoppingItemRequest
{
    public int TargetIndex { get; set; }
    public long ExpectedOrderingVersion { get; set; }
}

public sealed class ShoppingItemSnapshotDto
{
    public int Id { get; set; }
    public string Name { get; set; } = string.Empty;
    public string? RawText { get; set; }
    public decimal? Quantity { get; set; }
    public decimal? QuantityMax { get; set; }
    public string? Unit { get; set; }
    public string? Comment { get; set; }
    public string? Department { get; set; }
    public bool IsChecked { get; set; }
    public bool IsUrgent { get; set; }
    public long? CheckedOrder { get; set; }
    public int SortOrder { get; set; }
    public int? RecipeId { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
}

public sealed class DeleteShoppingItemResponse
{
    public bool Deleted { get; set; }
    public ShoppingItemSnapshotDto? Snapshot { get; set; }
}

public sealed class ClearCheckedResponse
{
    public int ClearedCount { get; set; }
}

public sealed class ConfirmRecipeShoppingRequest
{
    public int RecipeId { get; set; }
    public int TargetServings { get; set; }
    public string ExpectedPreviewStamp { get; set; } = string.Empty;
    public List<string> SelectedPreviewItemKeys { get; set; } = new();
    public List<string>? QuantityFreePreviewItemKeys { get; set; }
}

public sealed class ConfirmWeeklyMenuShoppingRequest
{
    public DateOnly DateInWeek { get; set; }
    public string ExpectedPreviewStamp { get; set; } = string.Empty;
    public List<string> SelectedPreviewItemKeys { get; set; } = new();
    public List<string>? QuantityFreePreviewItemKeys { get; set; }
}

public sealed class CategoryDto
{
    public int Id { get; set; }
    public string Name { get; set; } = string.Empty;
    public string? ColorHex { get; set; }
}

public sealed class RecipePickerItemDto
{
    public int Id { get; set; }
    public string Title { get; set; } = string.Empty;
    public string? ImagePath { get; set; }
    public int? TotalMinutes { get; set; }
    public int Servings { get; set; }
    public string ServingsUnit { get; set; } = "port";
    public bool IsFavorite { get; set; }
    public RecipeRatingSummary RatingSummary { get; set; } = RecipeRatingSummary.Empty;
    public List<CategoryDto> Categories { get; set; } = new();
    public List<string> IngredientNames { get; set; } = new();
}

public sealed class RecipePickerResponseDto
{
    public List<RecipePickerItemDto> Recipes { get; set; } = new();
    public List<CategoryDto> Categories { get; set; } = new();
}
