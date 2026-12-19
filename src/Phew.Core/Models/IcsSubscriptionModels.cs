namespace Phew.Core.Models;

/// <summary>
/// Public API representation of an ICS/iCalendar subscription.
/// SECURITY: Never includes the subscription URL or any encrypted/decrypted secret.
/// Only a safe hostname hint (e.g. "skola24.se") is exposed.
/// </summary>
public sealed class IcsSubscriptionDto
{
    public int AccountId { get; set; }
    public int ExternalCalendarId { get; set; }
    public int CalendarSourceId { get; set; }
    public string DisplayName { get; set; } = string.Empty;
    public string? HostHint { get; set; }
    public CalendarSubscriptionType SubscriptionType { get; set; } = CalendarSubscriptionType.Calendar;
    public CalendarOwnershipScope OwnershipScope { get; set; } = CalendarOwnershipScope.Household;
    public int? OwnerFamilyMemberId { get; set; }
    public string? OwnerName { get; set; }
    public string? ColorKey { get; set; }
    public string EffectiveColorKey { get; set; } = FamilyMemberColorPalette.DefaultKey;
    public CalendarVisibility DefaultVisibility { get; set; } = CalendarVisibility.Family;
    public bool IsEnabled { get; set; } = true;
    public CalendarSyncStatus SyncStatus { get; set; } = CalendarSyncStatus.Pending;
    public ExternalAccountConnectionStatus ConnectionStatus { get; set; } = ExternalAccountConnectionStatus.Connected;
    public DateTimeOffset? LastSyncedAtUtc { get; set; }
    public DateTimeOffset? LastSyncAttemptAtUtc { get; set; }
    public DateTimeOffset? NextScheduledSyncAtUtc { get; set; }
    public int? SyncIntervalMinutes { get; set; }
    public int ConsecutiveFailureCount { get; set; }
    public ExternalCalendarErrorCode? LastErrorCode { get; set; }
    public string? LastErrorMessage { get; set; }
    public int EventCount { get; set; }
}

public sealed class CreateIcsSubscriptionRequest
{
    public string DisplayName { get; set; } = string.Empty;
    public string SubscriptionUrl { get; set; } = string.Empty;
    public CalendarSubscriptionType SubscriptionType { get; set; } = CalendarSubscriptionType.Calendar;
    public CalendarOwnershipScope OwnershipScope { get; set; } = CalendarOwnershipScope.Household;
    public int? OwnerFamilyMemberId { get; set; }
    public string? ColorKey { get; set; }
    public CalendarVisibility DefaultVisibility { get; set; } = CalendarVisibility.Family;
    public bool IsEnabled { get; set; } = true;
    public int? SyncIntervalMinutes { get; set; }
}

public sealed class UpdateIcsSubscriptionRequest
{
    public string DisplayName { get; set; } = string.Empty;

    /// <summary>
    /// Optional replacement URL. When null or whitespace, the existing encrypted subscription URL is preserved.
    /// </summary>
    public string? SubscriptionUrl { get; set; }

    public CalendarSubscriptionType SubscriptionType { get; set; } = CalendarSubscriptionType.Calendar;
    public CalendarOwnershipScope OwnershipScope { get; set; } = CalendarOwnershipScope.Household;
    public int? OwnerFamilyMemberId { get; set; }
    public string? ColorKey { get; set; }
    public CalendarVisibility DefaultVisibility { get; set; } = CalendarVisibility.Family;
    public bool IsEnabled { get; set; } = true;
    public int? SyncIntervalMinutes { get; set; }
}

public sealed class SetIcsSubscriptionEnabledRequest
{
    public bool IsEnabled { get; set; }
}

public sealed class IcsSyncResultDto
{
    public bool Succeeded { get; set; }
    public int AccountId { get; set; }
    public int CalendarSourceId { get; set; }
    public bool NotModified { get; set; }
    public int EventsUpserted { get; set; }
    public int EventsDeleted { get; set; }
    public DateTimeOffset? SyncedAtUtc { get; set; }
    public DateTimeOffset? NextScheduledSyncAtUtc { get; set; }
    public ExternalCalendarErrorCode ErrorCode { get; set; } = ExternalCalendarErrorCode.None;
    public string? ErrorMessage { get; set; }
}

public sealed class CreateIcsSubscriptionResponseDto
{
    public IcsSubscriptionDto Subscription { get; set; } = new();
    public IcsSyncResultDto? InitialSync { get; set; }
}

/// <summary>
/// Dedicated schedule item projection for Schedule-type ICS subscriptions (e.g. school timetables).
/// Prepared for the upcoming SCH-1 visual schedule page without leaking into the regular family calendar.
/// </summary>
public sealed class ScheduleItemDto
{
    public int ExternalCalendarEventId { get; set; }
    public int CalendarSourceId { get; set; }
    public string SourceDisplayName { get; set; } = string.Empty;
    public CalendarOwnershipScope OwnershipScope { get; set; } = CalendarOwnershipScope.Personal;
    public int? OwnerFamilyMemberId { get; set; }
    public string? OwnerName { get; set; }
    public string EffectiveColorKey { get; set; } = FamilyMemberColorPalette.DefaultKey;
    public string ExternalEventId { get; set; } = string.Empty;
    public string? ExternalSeriesMasterId { get; set; }
    public DateOnly Date { get; set; }
    public DateTimeOffset StartUtc { get; set; }
    public DateTimeOffset EndUtc { get; set; }
    public bool IsAllDay { get; set; }
    public TimeOnly? StartTime { get; set; }
    public TimeOnly? EndTime { get; set; }
    public string TimeZoneId { get; set; } = ExternalCalendarEvent.DefaultTimeZoneId;
    public string Title { get; set; } = string.Empty;
    public string? Location { get; set; }
    public string? Description { get; set; }
    public bool IsCancelled { get; set; }
    public bool IsException { get; set; }
    public bool IsRecurring { get; set; }
    public string? RecurrenceRule { get; set; }
    public DateTimeOffset LastSyncedAtUtc { get; set; }
}

public sealed class ScheduleRangeResponseDto
{
    public DateOnly RangeStart { get; set; }
    public DateOnly RangeEnd { get; set; }
    public int? FamilyMemberId { get; set; }
    public List<ScheduleItemDto> Items { get; set; } = new();
    public List<IcsSubscriptionDto> Sources { get; set; } = new();
    public List<FamilyMemberSummaryDto> FamilyMembers { get; set; } = new();
}
