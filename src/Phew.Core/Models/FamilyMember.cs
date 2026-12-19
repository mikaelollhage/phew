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

    /// <summary>
    /// Default calendar visibility preference for personal calendars/events owned by this family member.
    /// Note: This is a presentation/filtering preference, not an authentication-backed security boundary.
    /// </summary>
    public CalendarVisibility DefaultCalendarVisibility { get; set; } = CalendarVisibility.Family;

    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
}
