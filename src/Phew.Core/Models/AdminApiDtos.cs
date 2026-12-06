using Phew.Core.Interfaces;

namespace Phew.Core.Models;

public sealed class CategorySummaryDto
{
    public int Id { get; set; }
    public string Name { get; set; } = string.Empty;
    public string? ColorHex { get; set; }
    public int RecipeCount { get; set; }
}

public sealed class SaveCategoryRequest
{
    public string Name { get; set; } = string.Empty;
    public string? ColorHex { get; set; }
}

public sealed class CreateFamilyMemberRequest
{
    public string Name { get; set; } = string.Empty;
}

public sealed class UpdateFamilyMemberRequest
{
    public string Name { get; set; } = string.Empty;
    public string ColorKey { get; set; } = FamilyMemberColorPalette.DefaultKey;
    public string? ExpectedOriginalName { get; set; }
    public string? ExpectedOriginalColorKey { get; set; }
}

public sealed class PushSubscribeRequest
{
    public string Endpoint { get; set; } = string.Empty;
    public string P256dh { get; set; } = string.Empty;
    public string Auth { get; set; } = string.Empty;
    public string? DeviceLabel { get; set; }
}

public sealed class PushEndpointRequest
{
    public string Endpoint { get; set; } = string.Empty;
}

public sealed class PushStatusResponseDto
{
    public bool IsSubscribed { get; set; }
    public int ActiveDeviceCount { get; set; }
    public int MaxActiveDevices { get; set; }
    public string? VapidPublicKey { get; set; }
}

public sealed class SaveRecipeRequest
{
    public string Title { get; set; } = string.Empty;
    public string? Description { get; set; }
    public string? ImagePath { get; set; }
    public string? SourceUrl { get; set; }
    public string? SourceHost { get; set; }
    public string? Notes { get; set; }
    public int? PrepTimeMinutes { get; set; }
    public int? CookTimeMinutes { get; set; }
    public int Servings { get; set; } = 4;
    public string ServingsUnit { get; set; } = "port";
    public bool IsFavorite { get; set; }
    public List<int> CategoryIds { get; set; } = new();
    public List<IngredientDto> Ingredients { get; set; } = new();
    public List<InstructionStepDto> Instructions { get; set; } = new();
}

public sealed class ImportUrlRequest
{
    public string Url { get; set; } = string.Empty;
}

public sealed class ImportTextRequest
{
    public string Text { get; set; } = string.Empty;
    public string? FallbackSourceUrl { get; set; }
    public string? Mode { get; set; }
}

public sealed class DownloadRemoteImageRequest
{
    public string RemoteImageUrl { get; set; } = string.Empty;
    public string? BaseUrl { get; set; }
}

public sealed class DeleteRecipeImageRequest
{
    public string ImagePath { get; set; } = string.Empty;
}

public sealed class ImportedRecipeDraftDto
{
    public bool Success { get; set; }
    public string? ErrorMessage { get; set; }
    public string? WarningMessage { get; set; }
    public RecipeImportFailureReason FailureReason { get; set; }
    public string? RemoteImageUrl { get; set; }
    public bool HasImageProperty { get; set; }
    public string Title { get; set; } = string.Empty;
    public string? Description { get; set; }
    public string? SourceUrl { get; set; }
    public string? SourceHost { get; set; }
    public string? Notes { get; set; }
    public string? ImagePath { get; set; }
    public int? PrepTimeMinutes { get; set; }
    public int? CookTimeMinutes { get; set; }
    public int Servings { get; set; } = 4;
    public string ServingsUnit { get; set; } = "port";
    public List<IngredientDto> Ingredients { get; set; } = new();
    public List<InstructionStepDto> Instructions { get; set; } = new();
}
