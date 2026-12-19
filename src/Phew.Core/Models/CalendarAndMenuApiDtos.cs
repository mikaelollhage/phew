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

public sealed class CalendarSourceDto
{
    public int Id { get; set; }
    public CalendarSourceProvider Provider { get; set; }
    public CalendarSubscriptionType SubscriptionType { get; set; } = CalendarSubscriptionType.Calendar;
    public CalendarOwnershipScope OwnershipScope { get; set; }
    public int? OwnerFamilyMemberId { get; set; }
    public string? OwnerName { get; set; }
    public int? ExternalCalendarAccountId { get; set; }
    public string DisplayName { get; set; } = string.Empty;
    public string? ColorKey { get; set; }
    public string EffectiveColorKey { get; set; } = FamilyMemberColorPalette.DefaultKey;
    public bool IsEnabled { get; set; } = true;
    public CalendarVisibility DefaultVisibility { get; set; } = CalendarVisibility.Family;
    public bool RemindersEnabled { get; set; } = true;
    public bool AllowDuplicateReminders { get; set; }
    public CalendarSyncStatus SyncStatus { get; set; } = CalendarSyncStatus.NotApplicable;
    public DateTimeOffset? LastSyncedAtUtc { get; set; }
    public string? ProviderAccountHint { get; set; }
    public bool IsExternal { get; set; }
    public int EventCount { get; set; }
    public bool CanDelete { get; set; }
}

public sealed class CalendarSourceTargetOptionDto
{
    public int Id { get; set; }
    public string DisplayName { get; set; } = string.Empty;
    public CalendarOwnershipScope OwnershipScope { get; set; }
    public string? OwnerName { get; set; }
}

public sealed class CalendarSourceDeletePreviewDto
{
    public int SourceId { get; set; }
    public string DisplayName { get; set; } = string.Empty;
    public int EventCount { get; set; }
    public bool CanDelete { get; set; }
    public string? BlockReason { get; set; }
    public List<CalendarSourceTargetOptionDto> AvailableMoveTargets { get; set; } = new();
}

public sealed class CalendarSourceDeleteResultDto
{
    public bool Deleted { get; set; }
    public int DeletedSourceId { get; set; }
    public int MovedEventCount { get; set; }
    public int? MovedToSourceId { get; set; }
}

public sealed class CalendarProviderSummaryDto
{
    public CalendarSourceProvider Provider { get; set; }
    public string DisplayName { get; set; } = string.Empty;
    public bool IsExternal { get; set; }
    public bool SupportsIncrementalSync { get; set; }
    public bool RequiresServerSideCredentials { get; set; }
}

public sealed class ExternalCalendarSummaryDto
{
    public int Id { get; set; }
    public int ExternalCalendarAccountId { get; set; }
    public int CalendarSourceId { get; set; }
    public string DisplayName { get; set; } = string.Empty;
    public string? Description { get; set; }
    public string? ProviderColorHex { get; set; }
    public bool IsReadOnly { get; set; } = true;
    public DateTimeOffset? LastSuccessfulSyncAt { get; set; }
    public ExternalCalendarErrorCode? LastSyncErrorCode { get; set; }
}

public sealed class ExternalCalendarAccountDto
{
    public int Id { get; set; }
    public CalendarSourceProvider Provider { get; set; }
    public string DisplayName { get; set; } = string.Empty;
    public string? AccountHint { get; set; }
    public CalendarOwnershipScope OwnershipScope { get; set; }
    public int? OwnerFamilyMemberId { get; set; }
    public string? OwnerName { get; set; }
    public ExternalAccountConnectionStatus ConnectionStatus { get; set; }
    public DateTimeOffset? LastSuccessfulSyncAt { get; set; }
    public ExternalCalendarErrorCode? LastErrorCode { get; set; }
    public string? LastErrorMessage { get; set; }
    public List<ExternalCalendarSummaryDto> Calendars { get; set; } = new();
}

public sealed class CalendarSourcesResponseDto
{
    public List<CalendarSourceDto> Sources { get; set; } = new();
    public List<FamilyMemberSummaryDto> FamilyMembers { get; set; } = new();
    public List<CalendarProviderSummaryDto> ExternalProviders { get; set; } = new();
    public List<ExternalCalendarAccountDto> ExternalAccounts { get; set; } = new();
    public List<IcsSubscriptionDto> IcsSubscriptions { get; set; } = new();
}

public sealed class UpdateCalendarSourceRequest
{
    public string DisplayName { get; set; } = string.Empty;
    public string? ColorKey { get; set; }
    public bool IsEnabled { get; set; } = true;
    public CalendarVisibility DefaultVisibility { get; set; } = CalendarVisibility.Family;
    public bool RemindersEnabled { get; set; } = true;
    public bool AllowDuplicateReminders { get; set; }
}

public sealed class SetCalendarSourceEnabledRequest
{
    public bool IsEnabled { get; set; }
}

public sealed class CalendarTimelineResponseDto
{
    public DateOnly RangeStart { get; set; }
    public DateOnly RangeEnd { get; set; }
    public int? ActiveFamilyMemberId { get; set; }
    public List<CalendarTimelineItem> Items { get; set; } = new();
    public List<CalendarSourceDto> Sources { get; set; } = new();
    public List<FamilyMemberSummaryDto> FamilyMembers { get; set; } = new();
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
