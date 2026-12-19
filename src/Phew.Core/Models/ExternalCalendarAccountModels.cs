using System.ComponentModel.DataAnnotations.Schema;

namespace Phew.Core.Models;

/// <summary>
/// Connection lifecycle state for an <see cref="ExternalCalendarAccount"/>.
/// </summary>
public enum ExternalAccountConnectionStatus
{
    PendingAuthorization = 0,
    Connected = 1,
    NeedsAttention = 2,
    Expired = 3,
    Revoked = 4,
    Disconnected = 5,
    Error = 6
}

/// <summary>
/// Normalized application error codes for external calendar provider operations,
/// credential protection, and synchronization.
/// </summary>
public enum ExternalCalendarErrorCode
{
    None = 0,
    UnsupportedProvider = 1,
    NotImplemented = 2,
    ConfigurationMissing = 3,
    EncryptionUnavailable = 4,
    TokenDecryptionFailed = 5,
    TokenExpired = 6,
    TokenRefreshFailed = 7,
    AccessRevoked = 8,
    RateLimited = 9,
    NetworkError = 10,
    ProviderError = 11,
    InvalidState = 12,
    AccountNotFound = 13,
    InvalidUrl = 14,
    SsrfBlocked = 15,
    ResponseTooLarge = 16,
    MalformedFeed = 17,
    SyncInProgress = 18,
    RestoreInProgress = 19
}

/// <summary>
/// Represents an authenticated connection to an external calendar provider (Google, Microsoft, Apple iCloud)
/// owned either by a specific <see cref="FamilyMember"/> or by the household.
/// A family member or household may connect multiple accounts, including multiple accounts from the same provider.
/// </summary>
/// <remarks>
/// Sensitive OAuth/credential tokens are stored separately in <see cref="ExternalCalendarAccountToken"/>
/// encrypted at rest and are never included on ordinary account DTOs.
/// </remarks>
public class ExternalCalendarAccount
{
    public const int MaxDisplayNameLength = 120;
    public const int MaxExternalAccountIdentifierLength = 256;
    public const int MaxAccountHintLength = 200;
    public const int MaxLastErrorMessageLength = 500;

    public int Id { get; set; }

    public CalendarSourceProvider Provider { get; set; }

    public string DisplayName { get; set; } = string.Empty;

    /// <summary>
    /// Stable provider-assigned account identifier (e.g. OAuth subject / object ID / principal ID).
    /// Do not rely on email addresses as the sole ownership or identity key.
    /// </summary>
    public string ExternalAccountIdentifier { get; set; } = string.Empty;

    /// <summary>
    /// Optional non-secret display hint (e.g. email or username shown in UI).
    /// </summary>
    public string? AccountHint { get; set; }

    /// <summary>
    /// Required when <see cref="IsHouseholdAccount"/> is false; null when <see cref="IsHouseholdAccount"/> is true.
    /// </summary>
    public int? OwnerFamilyMemberId { get; set; }
    public FamilyMember? OwnerFamilyMember { get; set; }

    public bool IsHouseholdAccount { get; set; }

    [NotMapped]
    public CalendarOwnershipScope OwnershipScope =>
        IsHouseholdAccount ? CalendarOwnershipScope.Household : CalendarOwnershipScope.Personal;

    public ExternalAccountConnectionStatus ConnectionStatus { get; set; } = ExternalAccountConnectionStatus.PendingAuthorization;

    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset UpdatedAt { get; set; } = DateTimeOffset.UtcNow;

    public DateTimeOffset? LastSuccessfulSyncAt { get; set; }
    public DateTimeOffset? LastErrorAt { get; set; }
    public ExternalCalendarErrorCode? LastErrorCode { get; set; }
    public string? LastErrorMessage { get; set; }

    public ExternalCalendarAccountToken? Token { get; set; }
    public List<ExternalCalendar> Calendars { get; set; } = new();
    public List<CalendarSource> CalendarSources { get; set; } = new();
}

/// <summary>
/// Stores encrypted provider credentials separately from <see cref="ExternalCalendarAccount"/> metadata.
/// All token values are encrypted at rest using ASP.NET Core Data Protection API and MUST NEVER
/// be stored in plaintext or exposed through client DTOs or logs.
/// </summary>
public class ExternalCalendarAccountToken
{
    public const int CurrentEncryptionVersion = 1;
    public const int MaxEncryptedTokenLength = 4000;
    public const int MaxGrantedScopesLength = 1000;

    public int Id { get; set; }

    public int ExternalCalendarAccountId { get; set; }
    public ExternalCalendarAccount? ExternalCalendarAccount { get; set; }

    public string? EncryptedAccessToken { get; set; }
    public string? EncryptedRefreshToken { get; set; }

    public DateTimeOffset? AccessTokenExpiresAtUtc { get; set; }

    public string? GrantedScopes { get; set; }

    public int EncryptionVersion { get; set; } = CurrentEncryptionVersion;

    public DateTimeOffset UpdatedAt { get; set; } = DateTimeOffset.UtcNow;
}

/// <summary>
/// Represents an individual calendar discovered within an <see cref="ExternalCalendarAccount"/>,
/// linked 1:1 to a <see cref="CalendarSource"/> so it participates in unified querying,
/// filtering, visibility, color, and reminder configuration without duplicating source settings.
/// </summary>
public class ExternalCalendar
{
    public const int MaxProviderCalendarIdentifierLength = 256;
    public const int MaxDisplayNameLength = 120;
    public const int MaxDescriptionLength = 500;
    public const int MaxColorHexLength = 9;
    public const int MaxSyncCursorLength = 2000;
    public const int MaxLastSyncErrorLength = 1000;
    public const int MaxLastSyncOutcomeMessageLength = 500;

    public int Id { get; set; }

    public int ExternalCalendarAccountId { get; set; }
    public ExternalCalendarAccount? ExternalCalendarAccount { get; set; }

    public int CalendarSourceId { get; set; }
    public CalendarSource? CalendarSource { get; set; }

    /// <summary>
    /// Stable provider-assigned calendar identifier, unique within <see cref="ExternalCalendarAccountId"/>.
    /// </summary>
    public string ProviderCalendarIdentifier { get; set; } = string.Empty;

    public string DisplayName { get; set; } = string.Empty;

    public string? Description { get; set; }

    /// <summary>
    /// Optional hex color reported by the provider (e.g. "#3b82f6").
    /// </summary>
    public string? ProviderColorHex { get; set; }

    /// <summary>
    /// External calendars in PHEW! are read-only by default; external events are never editable in PHEW!.
    /// </summary>
    public bool IsReadOnly { get; set; } = true;

    /// <summary>
    /// Provider-issued incremental synchronization cursor (e.g. syncToken, deltaLink, CTag).
    /// </summary>
    public string? SyncCursor { get; set; }

    public DateTimeOffset? LastSuccessfulSyncAt { get; set; }
    public DateTimeOffset? LastSyncAttemptAtUtc { get; set; }
    public DateTimeOffset? NextScheduledSyncAtUtc { get; set; }
    public int? SyncIntervalMinutes { get; set; }
    public int ConsecutiveFailureCount { get; set; }
    public ExternalCalendarErrorCode? LastSyncErrorCode { get; set; }
    public string? LastSyncError { get; set; }
    public string? LastSyncOutcomeMessage { get; set; }

    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset UpdatedAt { get; set; } = DateTimeOffset.UtcNow;
}

/// <summary>
/// Server-side input for registering or updating an <see cref="ExternalCalendarAccount"/>.
/// </summary>
public sealed class ExternalCalendarAccountInput
{
    public CalendarSourceProvider Provider { get; set; }
    public string DisplayName { get; set; } = string.Empty;
    public string ExternalAccountIdentifier { get; set; } = string.Empty;
    public string? AccountHint { get; set; }
    public int? OwnerFamilyMemberId { get; set; }
    public bool IsHouseholdAccount { get; set; }
    public ExternalAccountConnectionStatus ConnectionStatus { get; set; } = ExternalAccountConnectionStatus.Connected;
}

/// <summary>
/// Server-side-only input containing plaintext tokens prior to encryption at rest.
/// Must never be serialized to HTTP responses, SSE payloads, or logs.
/// </summary>
public sealed class ExternalCalendarTokenInput
{
    public string? AccessToken { get; set; }
    public string? RefreshToken { get; set; }
    public DateTimeOffset? AccessTokenExpiresAtUtc { get; set; }
    public string? GrantedScopes { get; set; }
}

/// <summary>
/// Server-side input representing a calendar discovered from an external provider.
/// </summary>
public sealed class DiscoveredExternalCalendarInput
{
    public string ProviderCalendarIdentifier { get; set; } = string.Empty;
    public string DisplayName { get; set; } = string.Empty;
    public string? Description { get; set; }
    public string? ProviderColorHex { get; set; }
    public string? ColorKey { get; set; }
    public bool IsEnabled { get; set; } = true;
    public bool IsReadOnly { get; set; } = true;
    public CalendarSubscriptionType SubscriptionType { get; set; } = CalendarSubscriptionType.Calendar;
    public CalendarVisibility DefaultVisibility { get; set; } = CalendarVisibility.Family;
    public bool DefaultReminderEnabled { get; set; }
    public bool AllowDuplicateReminders { get; set; }
    public int? SyncIntervalMinutes { get; set; }
}
