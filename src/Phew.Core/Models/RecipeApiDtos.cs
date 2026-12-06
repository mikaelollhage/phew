namespace Phew.Core.Models;

public sealed class RecipeListItemDto
{
    public int Id { get; set; }
    public string Title { get; set; } = string.Empty;
    public string? Description { get; set; }
    public string? ImagePath { get; set; }
    public int? PrepTimeMinutes { get; set; }
    public int? CookTimeMinutes { get; set; }
    public int? TotalTimeMinutes { get; set; }
    public int Servings { get; set; }
    public string ServingsUnit { get; set; } = "port";
    public bool IsFavorite { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public List<CategoryDto> Categories { get; set; } = new();
    public List<string> IngredientNames { get; set; } = new();
    public RecipeRatingSummary RatingSummary { get; set; } = RecipeRatingSummary.Empty;
}

public sealed class IngredientDto
{
    public int Id { get; set; }
    public string Name { get; set; } = string.Empty;
    public decimal? Quantity { get; set; }
    public decimal? QuantityMax { get; set; }
    public string? Unit { get; set; }
    public string? Preparation { get; set; }
    public string? Comment { get; set; }
    public string? GroupHeader { get; set; }
    public string? RawText { get; set; }
    public int SortOrder { get; set; }
}

public sealed class InstructionStepDto
{
    public int Id { get; set; }
    public int StepNumber { get; set; }
    public string Text { get; set; } = string.Empty;
    public string? GroupHeader { get; set; }
}

public sealed class RecipeDetailDto
{
    public int Id { get; set; }
    public string Title { get; set; } = string.Empty;
    public string? Description { get; set; }
    public string? ImagePath { get; set; }
    public string? SourceUrl { get; set; }
    public string? SourceHost { get; set; }
    public string? Notes { get; set; }
    public int? PrepTimeMinutes { get; set; }
    public int? CookTimeMinutes { get; set; }
    public int? TotalTimeMinutes { get; set; }
    public int Servings { get; set; }
    public string ServingsUnit { get; set; } = "port";
    public bool IsFavorite { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
    public List<CategoryDto> Categories { get; set; } = new();
    public List<IngredientDto> Ingredients { get; set; } = new();
    public List<InstructionStepDto> Instructions { get; set; } = new();
    public RecipeRatingSummary RatingSummary { get; set; } = RecipeRatingSummary.Empty;
}

public sealed class RecipeListResponseDto
{
    public List<RecipeListItemDto> Recipes { get; set; } = new();
    public List<CategoryDto> Categories { get; set; } = new();
}

public sealed class SetRecipeRatingRequest
{
    public int FamilyMemberId { get; set; }
    public int Stars { get; set; }
}

public sealed class TodaysMealDto
{
    public DateOnly Date { get; set; }
    public bool HasSavedMenu { get; set; }
    public WeeklyMenuStatus? MenuStatus { get; set; }
    public int Servings { get; set; } = 4;
    public RecipeListItemDto? Recipe { get; set; }

    public bool HasRecipe => Recipe != null;
    public bool IsConfirmed => MenuStatus == WeeklyMenuStatus.Confirmed;
    public bool IsDraft => MenuStatus == WeeklyMenuStatus.Draft;
}

public sealed class HomeDashboardDto
{
    public DateOnly Today { get; set; }
    public TodaysMealDto? TodayMeal { get; set; }
    public List<CalendarOccurrenceDto> WeekOccurrences { get; set; } = new();
}
