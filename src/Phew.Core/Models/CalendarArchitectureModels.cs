namespace Phew.Core.Models;

/// <summary>
/// Identifies the origin provider of a <see cref="CalendarSource"/>.
/// </summary>
public enum CalendarSourceProvider
{
    NativePhew = 0,
    GoogleCalendar = 1,
    MicrosoftOutlook = 2,
    AppleICloud = 3,
    SharedFamily = 4,
    IcsSubscription = 5
}

/// <summary>
/// Distinguishes ordinary calendar feeds from structured recurring schedules (such as school timetables).
/// Schedule subscriptions share the same ICS sync engine but are excluded from the regular family calendar.
/// </summary>
public enum CalendarSubscriptionType
{
    Calendar = 0,
    Schedule = 1
}

/// <summary>
/// Distinguishes household-owned shared calendar sources from personal family-member-owned sources.
/// </summary>
public enum CalendarOwnershipScope
{
    Household = 0,
    Personal = 1
}

/// <summary>
/// Controls how calendar events are presented to viewers other than the event owner.
/// </summary>
/// <remarks>
/// SECURITY LIMITATION: PHEW! currently does not have individual user authentication.
/// Visibility settings are presentation and filtering rules, NOT security boundaries.
/// Do not treat <see cref="OwnerOnly"/> or <see cref="BusyOnly"/> as cryptographic or
/// access-control protection against other people who can access the same PHEW! installation.
/// This model is prepared for server-side authorization once individual user accounts are introduced.
/// </remarks>
public enum CalendarVisibility
{
    /// <summary>
    /// Event details can be shown to authorized family viewers.
    /// </summary>
    Family = 0,

    /// <summary>
    /// Other viewers can see that the owner is occupied without seeing event details.
    /// </summary>
    BusyOnly = 1,

    /// <summary>
    /// Event details are intended only for the owner.
    /// </summary>
    OwnerOnly = 2
}

/// <summary>
/// Synchronization lifecycle state for a <see cref="CalendarSource"/>.
/// </summary>
public enum CalendarSyncStatus
{
    NotApplicable = 0,
    Pending = 1,
    Synced = 2,
    Syncing = 3,
    Error = 4,
    Disabled = 5
}

/// <summary>
/// Distinguishes native PHEW! calendar events from externally sourced calendar events.
/// </summary>
public enum CalendarEventOrigin
{
    Native = 0,
    External = 1
}

/// <summary>
/// Represents a single calendar source (native PHEW!, shared family, or future external provider)
/// that supplies events to PHEW!.
/// </summary>
/// <remarks>
/// Ownership is associated with <see cref="FamilyMember"/> (a personal profile, NOT an authenticated user account)
/// or with the household when <see cref="OwnershipScope"/> is <see cref="CalendarOwnershipScope.Household"/>.
/// Provider credentials and OAuth tokens MUST NOT be stored on this entity or exposed to Blazor WebAssembly;
/// future sync phases must store secrets server-side via <see cref="Phew.Core.Interfaces.ICalendarCredentialStore"/>.
/// </remarks>
public class CalendarSource
{
    public const int MaxDisplayNameLength = 120;
    public const int MaxExternalCalendarIdLength = 256;
    public const int MaxColorKeyLength = FamilyMember.MaxColorKeyLength;
    public const int MaxLastSyncErrorLength = 1000;
    public const int MaxSyncMetadataJsonLength = 4000;
    public const int MaxProviderAccountHintLength = 200;

    public int Id { get; set; }

    public CalendarSourceProvider Provider { get; set; } = CalendarSourceProvider.NativePhew;

    public CalendarSubscriptionType SubscriptionType { get; set; } = CalendarSubscriptionType.Calendar;

    public CalendarOwnershipScope OwnershipScope { get; set; } = CalendarOwnershipScope.Household;

    /// <summary>
    /// Required when <see cref="OwnershipScope"/> is <see cref="CalendarOwnershipScope.Personal"/>;
    /// null when <see cref="OwnershipScope"/> is <see cref="CalendarOwnershipScope.Household"/>.
    /// </summary>
    public int? OwnerFamilyMemberId { get; set; }
    public FamilyMember? OwnerFamilyMember { get; set; }

    /// <summary>
    /// Optional link to the <see cref="ExternalCalendarAccount"/> that owns this external calendar source.
    /// Null for native PHEW! / shared family sources.
    /// </summary>
    public int? ExternalCalendarAccountId { get; set; }
    public ExternalCalendarAccount? ExternalCalendarAccount { get; set; }
    public ExternalCalendar? ExternalCalendar { get; set; }

    /// <summary>
    /// Stable provider-assigned calendar identifier (null for native PHEW! / shared family sources).
    /// </summary>
    public string? ExternalCalendarId { get; set; }

    public string DisplayName { get; set; } = string.Empty;

    /// <summary>
    /// Optional color key or hex override (validated by <see cref="FamilyMemberColorPalette"/>).
    /// When null for a personal source, falls back to <see cref="OwnerFamilyMember"/>'s <see cref="FamilyMember.ColorKey"/>.
    /// </summary>
    public string? ColorKey { get; set; }

    public bool IsEnabled { get; set; } = true;

    public CalendarVisibility DefaultVisibility { get; set; } = CalendarVisibility.Family;

    /// <summary>
    /// Prepared reminder preference for CAL-2.6.
    /// Defaults to true for native/shared PHEW! sources and false for external sources until explicitly enabled.
    /// External reminder scheduling is not implemented in CAL-2.2; existing native reminders are preserved unchanged.
    /// </summary>
    public bool RemindersEnabled { get; set; } = true;

    /// <summary>
    /// Prepared duplicate-reminder preference for CAL-2.6.
    /// When false (default), future multi-source reminder scheduling will avoid duplicate reminders for the same activity.
    /// When true, users intentionally opt in to reminders from this source even if duplicates may occur.
    /// </summary>
    public bool AllowDuplicateReminders { get; set; }

    public CalendarSyncStatus SyncStatus { get; set; } = CalendarSyncStatus.NotApplicable;

    public DateTimeOffset? LastSyncedAtUtc { get; set; }

    public string? LastSyncError { get; set; }

    /// <summary>
    /// Non-secret provider-specific synchronization state (e.g. sync token, delta link, CTag).
    /// MUST NOT contain OAuth access tokens, refresh tokens, passwords, or secrets.
    /// </summary>
    public string? SyncMetadataJson { get; set; }

    /// <summary>
    /// Optional non-secret display hint identifying the external account (e.g. "anna@example.com").
    /// </summary>
    public string? ProviderAccountHint { get; set; }

    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset UpdatedAt { get; set; } = DateTimeOffset.UtcNow;

    public List<ExternalCalendarEvent> ExternalEvents { get; set; } = new();

    public bool IsExternalProvider =>
        Provider is CalendarSourceProvider.GoogleCalendar
            or CalendarSourceProvider.MicrosoftOutlook
            or CalendarSourceProvider.AppleICloud
            or CalendarSourceProvider.IcsSubscription;
}

/// <summary>
/// Represents an externally sourced calendar event imported from a <see cref="CalendarSource"/>.
/// Stored separately from native <see cref="CalendarEvent"/> records so future sync processes
/// can update or remove external events without modifying native PHEW! events.
/// </summary>
public class ExternalCalendarEvent
{
    public const int MaxExternalEventIdLength = 256;
    public const int MaxExternalSeriesMasterIdLength = 256;
    public const int MaxTitleLength = CalendarEvent.MaxTitleLength;
    public const int MaxDescriptionLength = 4000;
    public const int MaxTimeZoneIdLength = 100;
    public const int MaxLocationLength = CalendarEvent.MaxLocationLength;
    public const int MaxRecurrenceRuleLength = 500;
    public const int MaxProviderRecurrenceReferenceLength = 256;
    public const int MaxProviderETagLength = 256;
    public const string DefaultTimeZoneId = "Europe/Stockholm";

    public int Id { get; set; }

    public int CalendarSourceId { get; set; }
    public CalendarSource? CalendarSource { get; set; }

    /// <summary>
    /// Stable provider-assigned event identifier, unique within <see cref="CalendarSourceId"/>.
    /// </summary>
    public string ExternalEventId { get; set; } = string.Empty;

    /// <summary>
    /// Optional provider identifier for the recurring series master event.
    /// </summary>
    public string? ExternalSeriesMasterId { get; set; }

    public string Title { get; set; } = string.Empty;

    public string? Description { get; set; }

    public DateTimeOffset StartUtc { get; set; }

    public DateTimeOffset EndUtc { get; set; }

    /// <summary>
    /// Local start date for all-day events to avoid timezone-shift ambiguity.
    /// </summary>
    public DateOnly? AllDayStartDate { get; set; }

    /// <summary>
    /// Optional exclusive local end date for multi-day all-day events (iCalendar convention).
    /// </summary>
    public DateOnly? AllDayEndDateExclusive { get; set; }

    public string TimeZoneId { get; set; } = DefaultTimeZoneId;

    public bool IsAllDay { get; set; }

    public string? Location { get; set; }

    public bool IsCancelled { get; set; }

    public bool IsDeletedAtProvider { get; set; }

    public string? RecurrenceRule { get; set; }

    public string? ProviderRecurrenceReference { get; set; }

    public string? ProviderETag { get; set; }

    /// <summary>
    /// True when the external provider marked this event as private/confidential or withheld details.
    /// When true, PHEW! must not expose event details to non-owners regardless of source defaults.
    /// </summary>
    public bool IsProviderPrivate { get; set; }

    /// <summary>
    /// Optional PHEW!-level visibility override. When null, inherits from <see cref="CalendarSource.DefaultVisibility"/>.
    /// </summary>
    public CalendarVisibility? VisibilityOverride { get; set; }

    /// <summary>
    /// Optional explicit owner override; when null, ownership is inherited from <see cref="CalendarSource.OwnerFamilyMemberId"/>.
    /// </summary>
    public int? OwnerFamilyMemberId { get; set; }
    public FamilyMember? OwnerFamilyMember { get; set; }

    public DateTimeOffset LastSyncedAtUtc { get; set; } = DateTimeOffset.UtcNow;

    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset UpdatedAt { get; set; } = DateTimeOffset.UtcNow;

    /// <summary>
    /// Family members participating in this external event (separate from calendar ownership).
    /// External providers may not supply reliable participant data; participation can be mapped independently.
    /// </summary>
    public List<ExternalCalendarEventParticipant> Participants { get; set; } = new();
}

/// <summary>
/// Join entity linking an <see cref="ExternalCalendarEvent"/> to a participating <see cref="FamilyMember"/>.
/// Kept separate from calendar ownership.
/// </summary>
public class ExternalCalendarEventParticipant
{
    public int ExternalCalendarEventId { get; set; }
    public ExternalCalendarEvent? ExternalCalendarEvent { get; set; }

    public int FamilyMemberId { get; set; }
    public FamilyMember? FamilyMember { get; set; }
}

/// <summary>
/// Input model for creating or updating a <see cref="CalendarSource"/>.
/// </summary>
public sealed class CalendarSourceInput
{
    public CalendarSourceProvider Provider { get; set; } = CalendarSourceProvider.NativePhew;
    public CalendarSubscriptionType SubscriptionType { get; set; } = CalendarSubscriptionType.Calendar;
    public CalendarOwnershipScope OwnershipScope { get; set; } = CalendarOwnershipScope.Household;
    public int? OwnerFamilyMemberId { get; set; }
    public int? ExternalCalendarAccountId { get; set; }
    public string? ExternalCalendarId { get; set; }
    public string DisplayName { get; set; } = string.Empty;
    public string? ColorKey { get; set; }
    public bool IsEnabled { get; set; } = true;
    public CalendarVisibility DefaultVisibility { get; set; } = CalendarVisibility.Family;
    public bool? RemindersEnabled { get; set; }
    public bool AllowDuplicateReminders { get; set; }
    public string? SyncMetadataJson { get; set; }
    public string? ProviderAccountHint { get; set; }
}

/// <summary>
/// Input model for upserting an <see cref="ExternalCalendarEvent"/>.
/// </summary>
public sealed class ExternalCalendarEventInput
{
    public int CalendarSourceId { get; set; }
    public string ExternalEventId { get; set; } = string.Empty;
    public string? ExternalSeriesMasterId { get; set; }
    public string Title { get; set; } = string.Empty;
    public string? Description { get; set; }
    public DateTimeOffset StartUtc { get; set; }
    public DateTimeOffset EndUtc { get; set; }
    public DateOnly? AllDayStartDate { get; set; }
    public DateOnly? AllDayEndDateExclusive { get; set; }
    public string? TimeZoneId { get; set; }
    public bool IsAllDay { get; set; }
    public string? Location { get; set; }
    public bool IsCancelled { get; set; }
    public bool IsDeletedAtProvider { get; set; }
    public string? RecurrenceRule { get; set; }
    public string? ProviderRecurrenceReference { get; set; }
    public string? ProviderETag { get; set; }
    public bool IsProviderPrivate { get; set; }
    public CalendarVisibility? VisibilityOverride { get; set; }
    public int? OwnerFamilyMemberId { get; set; }
    public IReadOnlyList<int>? ParticipantMemberIds { get; set; }
    public DateTimeOffset? LastSyncedAtUtc { get; set; }
}

/// <summary>
/// Unified, read-only projection representing either a native PHEW! occurrence or an external calendar event
/// for visibility evaluation and combinable filtering without conflating their underlying storage models.
/// </summary>
public sealed record CalendarTimelineItem
{
    public DateOnly? OriginalDate { get; init; }
    public int? ReminderMinutesBefore { get; init; }
    public CalendarEventOrigin Origin { get; init; }
    public int? NativeCalendarEventId { get; init; }
    public int? ExternalCalendarEventId { get; init; }
    public int? CalendarSourceId { get; init; }
    public CalendarSourceProvider SourceProvider { get; init; } = CalendarSourceProvider.NativePhew;
    public string? SourceDisplayName { get; init; }
    public bool IsSourceEnabled { get; init; } = true;
    public CalendarOwnershipScope OwnershipScope { get; init; } = CalendarOwnershipScope.Household;
    public int? OwnerFamilyMemberId { get; init; }
    public IReadOnlyList<int> ParticipantMemberIds { get; init; } = [];
    public IReadOnlyList<string> LegacyFamilyMemberNames { get; init; } = [];
    public CalendarVisibility EffectiveVisibility { get; init; } = CalendarVisibility.Family;
    public bool IsProviderPrivate { get; init; }
    public bool IsDetailsRedacted { get; init; }
    public DateOnly Date { get; init; }
    public DateTimeOffset? StartUtc { get; init; }
    public DateTimeOffset? EndUtc { get; init; }
    public bool IsAllDay { get; init; }
    public TimeOnly? StartTime { get; init; }
    public TimeOnly? EndTime { get; init; }
    public string Title { get; init; } = string.Empty;
    public string? Location { get; init; }
    public string? Notes { get; init; }
    public string? ColorKey { get; init; }
    public bool IsCancelled { get; init; }
}
