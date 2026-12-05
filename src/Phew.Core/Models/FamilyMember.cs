namespace Phew.Core.Models;

public class FamilyMember
{
    public const int MaxNameLength = 80;
    public const int MaxColorKeyLength = 32;

    public int Id { get; set; }
    public string Name { get; set; } = string.Empty;
    public string ColorKey { get; set; } = FamilyMemberColorPalette.DefaultKey;
    public bool IsActive { get; set; } = true;
    public int SortOrder { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
}
