namespace Phew.Core.Models;

public sealed class FamilyMemberSummaryDto
{
    public int Id { get; set; }
    public string Name { get; set; } = string.Empty;
    public string ColorKey { get; set; } = FamilyMemberColorPalette.DefaultKey;
    public bool IsActive { get; set; }
    public int SortOrder { get; set; }
}

public sealed class CalendarWeekResponseDto
{
    public DateOnly WeekStartDate { get; set; }
    public DateOnly WeekEndDate { get; set; }
    public List<CalendarOccurrenceDto> Occurrences { get; set; } = new();
    public List<FamilyMemberSummaryDto> FamilyMembers { get; set; } = new();
}

public sealed class CalendarEventDetailDto
{
    public int Id { get; set; }
    public string Title { get; set; } = string.Empty;
    public DateOnly Date { get; set; }
    public bool IsAllDay { get; set; }
    public TimeOnly? StartTime { get; set; }
    public TimeOnly? EndTime { get; set; }
    public string? Location { get; set; }
    public string? Notes { get; set; }
    public int? ReminderMinutesBefore { get; set; }
    public bool IsRecurring { get; set; }
    public int RecurrenceIntervalWeeks { get; set; } = 1;
    public IsoWeekdayMask RecurrenceDaysOfWeekMask { get; set; }
    public DateOnly? RecurrenceEndDate { get; set; }
    public List<int> ParticipantMemberIds { get; set; } = new();
    public string? LegacyFamilyMembersCsv { get; set; }
}

public sealed class WeeklyMenuDayDto
{
    public int DayIndex { get; set; }
    public DateOnly Date { get; set; }
    public string DayName { get; set; } = string.Empty;
    public int? RecipeId { get; set; }
    public string? RecipeTitle { get; set; }
    public string? RecipeImagePath { get; set; }
    public int PlannedServings { get; set; } = 4;
    public string ServingsUnit { get; set; } = "port";
    public string? StatusMessage { get; set; }
    public List<int> SelectedCategoryIds { get; set; } = new();
}

public sealed class WeeklyMenuDto
{
    public int Id { get; set; }
    public DateOnly WeekStartDate { get; set; }
    public WeeklyMenuStatus Status { get; set; } = WeeklyMenuStatus.Draft;
    public bool HasSavedMenu { get; set; }
    public List<WeeklyMenuDayDto> Days { get; set; } = new();
    public List<string> PantryItems { get; set; } = new();
}

public sealed class SaveWeeklyMenuDayDto
{
    public int DayIndex { get; set; }
    public int? RecipeId { get; set; }
    public int PlannedServings { get; set; } = 4;
    public List<int> SelectedCategoryIds { get; set; } = new();
}

public sealed class SaveWeeklyMenuRequest
{
    public DateOnly DateInWeek { get; set; }
    public WeeklyMenuStatus Status { get; set; } = WeeklyMenuStatus.Draft;
    public List<SaveWeeklyMenuDayDto> Days { get; set; } = new();
    public List<string> PantryItems { get; set; } = new();
}

public sealed class GenerateWeeklyMenuRequest
{
    public DateOnly DateInWeek { get; set; }
    public List<SaveWeeklyMenuDayDto> Days { get; set; } = new();
    public List<string> PantryItems { get; set; } = new();
}

public sealed class RerollWeeklyMenuDayRequest
{
    public DateOnly DateInWeek { get; set; }
    public int DayIndex { get; set; }
    public List<SaveWeeklyMenuDayDto> Days { get; set; } = new();
    public List<string> PantryItems { get; set; } = new();
}
