using Phew.Core.Models;

namespace Phew.Core.Interfaces;

/// <summary>
/// Protects and unprotects sensitive external calendar provider tokens at rest
/// using ASP.NET Core Data Protection API with a dedicated purpose string.
/// </summary>
public interface IExternalCalendarTokenProtector
{
    public const string PurposeString = "Phew.ExternalCalendarTokens.v1";

    ExternalTokenProtectResult Protect(string plaintextToken);

    ExternalTokenUnprotectResult Unprotect(string protectedToken, int encryptionVersion = ExternalCalendarAccountToken.CurrentEncryptionVersion);
}

public sealed record ExternalTokenProtectResult(
    bool Succeeded,
    string? ProtectedToken,
    int EncryptionVersion,
    ExternalCalendarErrorCode ErrorCode = ExternalCalendarErrorCode.None,
    string? SafeDiagnostic = null);

public sealed record ExternalTokenUnprotectResult(
    bool Succeeded,
    string? PlaintextToken,
    ExternalCalendarErrorCode ErrorCode = ExternalCalendarErrorCode.None,
    string? SafeDiagnostic = null);

/// <summary>
/// Server-side-only decrypted token pair returned exclusively to trusted backend services.
/// </summary>
public sealed record DecryptedExternalAccountTokens(
    bool Succeeded,
    string? AccessToken,
    string? RefreshToken,
    DateTimeOffset? AccessTokenExpiresAtUtc,
    string? GrantedScopes,
    ExternalCalendarErrorCode ErrorCode = ExternalCalendarErrorCode.None,
    string? SafeDiagnostic = null);

public sealed record ExternalAuthorizationStartRequest(
    CalendarSourceProvider Provider,
    int? OwnerFamilyMemberId,
    bool IsHouseholdAccount,
    string RedirectUri,
    string State,
    string? CodeChallenge = null);

public sealed record ExternalAuthorizationStartResult(
    bool Succeeded,
    Uri? AuthorizationUri = null,
    ExternalCalendarErrorCode ErrorCode = ExternalCalendarErrorCode.None,
    string? ErrorMessage = null);

public sealed record ExternalAuthorizationCompleteRequest(
    CalendarSourceProvider Provider,
    string AuthorizationCode,
    string RedirectUri,
    string State,
    string? CodeVerifier = null);

public sealed record ExternalAuthorizationCompleteResult(
    bool Succeeded,
    string? ExternalAccountIdentifier = null,
    string? DisplayName = null,
    string? AccountHint = null,
    ExternalCalendarTokenInput? Tokens = null,
    ExternalCalendarErrorCode ErrorCode = ExternalCalendarErrorCode.None,
    string? ErrorMessage = null);

public sealed record ExternalCalendarDiscoveryResult(
    bool Succeeded,
    IReadOnlyList<DiscoveredExternalCalendarInput> Calendars,
    ExternalCalendarErrorCode ErrorCode = ExternalCalendarErrorCode.None,
    string? ErrorMessage = null);

public sealed record ExternalTokenRefreshResult(
    bool Succeeded,
    ExternalCalendarTokenInput? Tokens = null,
    ExternalCalendarErrorCode ErrorCode = ExternalCalendarErrorCode.None,
    string? ErrorMessage = null);

public sealed record ExternalSyncFetchRequest(
    DateTimeOffset RangeStartUtc,
    DateTimeOffset RangeEndUtc,
    string? SyncCursor = null,
    string? PageToken = null);

public sealed record ExternalCalendarEventsFetchResult(
    bool Succeeded,
    IReadOnlyList<ExternalCalendarEventInput> UpsertedEvents,
    IReadOnlyList<string> DeletedExternalEventIds,
    string? NextSyncCursor = null,
    string? NextPageToken = null,
    bool RequiresFullResync = false,
    ExternalCalendarErrorCode ErrorCode = ExternalCalendarErrorCode.None,
    string? ErrorMessage = null,
    bool NotModified = false,
    bool IsFullSnapshot = false);

public sealed record ExternalDisconnectResult(
    bool Succeeded,
    ExternalCalendarErrorCode ErrorCode = ExternalCalendarErrorCode.None,
    string? ErrorMessage = null);

/// <summary>
/// Provider-independent contract for external calendar integrations (Google, Microsoft, Apple iCloud).
/// Concrete provider implementations are introduced in subsequent CAL-2.4.x phases.
/// </summary>
public interface IExternalCalendarProvider
{
    CalendarSourceProvider Provider { get; }

    Task<ExternalAuthorizationStartResult> StartAuthorizationAsync(
        ExternalAuthorizationStartRequest request,
        CancellationToken cancellationToken = default);

    Task<ExternalAuthorizationCompleteResult> CompleteAuthorizationAsync(
        ExternalAuthorizationCompleteRequest request,
        CancellationToken cancellationToken = default);

    Task<ExternalCalendarDiscoveryResult> DiscoverCalendarsAsync(
        ExternalCalendarAccount account,
        string accessToken,
        CancellationToken cancellationToken = default);

    Task<ExternalTokenRefreshResult> RefreshTokenAsync(
        ExternalCalendarAccount account,
        string refreshToken,
        CancellationToken cancellationToken = default);

    Task<ExternalCalendarEventsFetchResult> FetchEventsAsync(
        ExternalCalendarAccount account,
        ExternalCalendar calendar,
        string accessToken,
        ExternalSyncFetchRequest request,
        CancellationToken cancellationToken = default);

    Task<ExternalDisconnectResult> RevokeAccessAsync(
        ExternalCalendarAccount account,
        string? accessToken,
        string? refreshToken,
        CancellationToken cancellationToken = default);
}

/// <summary>
/// Resolves registered <see cref="IExternalCalendarProvider"/> implementations by <see cref="CalendarSourceProvider"/>.
/// </summary>
public interface IExternalCalendarProviderRegistry
{
    IReadOnlyCollection<CalendarSourceProvider> RegisteredProviders { get; }

    bool TryGetProvider(CalendarSourceProvider provider, out IExternalCalendarProvider? instance);

    IExternalCalendarProvider GetRequiredProvider(CalendarSourceProvider provider);
}

/// <summary>
/// Manages <see cref="ExternalCalendarAccount"/> records, encrypted credential persistence,
/// discovered <see cref="ExternalCalendar"/> entries, and account disconnection.
/// </summary>
public interface IExternalCalendarAccountService
{
    Task<List<ExternalCalendarAccount>> GetAccountsAsync(
        bool includeDisconnected = false,
        CancellationToken cancellationToken = default);

    Task<ExternalCalendarAccount?> GetAccountByIdAsync(
        int accountId,
        CancellationToken cancellationToken = default);

    Task<ExternalCalendarAccount> CreateOrUpdateAccountAsync(
        ExternalCalendarAccountInput input,
        ExternalCalendarTokenInput? tokens = null,
        CancellationToken cancellationToken = default);

    Task StoreAccountTokensAsync(
        int accountId,
        ExternalCalendarTokenInput tokens,
        CancellationToken cancellationToken = default);

    Task<DecryptedExternalAccountTokens> GetDecryptedTokensForBackendAsync(
        int accountId,
        CancellationToken cancellationToken = default);

    Task<List<ExternalCalendar>> RegisterDiscoveredCalendarsAsync(
        int accountId,
        IReadOnlyList<DiscoveredExternalCalendarInput> discoveredCalendars,
        CancellationToken cancellationToken = default);

    Task<ExternalCalendarAccount> UpdateConnectionStatusAsync(
        int accountId,
        ExternalAccountConnectionStatus status,
        ExternalCalendarErrorCode? errorCode = null,
        string? safeErrorMessage = null,
        CancellationToken cancellationToken = default);

    Task<bool> DisconnectAccountAsync(
        int accountId,
        CancellationToken cancellationToken = default);
}

public sealed record ExternalCalendarSyncOutcome(
    bool Succeeded,
    int AccountId,
    int CalendarsProcessed,
    int EventsUpserted,
    int EventsDeleted,
    ExternalCalendarErrorCode ErrorCode = ExternalCalendarErrorCode.None,
    string? ErrorMessage = null,
    bool NotModified = false);

/// <summary>
/// Prepares provider-independent synchronization orchestration for external calendar accounts and calendars.
/// </summary>
public interface IExternalCalendarSyncService
{
    Task<ExternalCalendarSyncOutcome> SyncAccountAsync(
        int accountId,
        DateTimeOffset rangeStartUtc,
        DateTimeOffset rangeEndUtc,
        CancellationToken cancellationToken = default);

    Task<ExternalCalendarSyncOutcome> SyncCalendarAsync(
        int externalCalendarId,
        DateTimeOffset rangeStartUtc,
        DateTimeOffset rangeEndUtc,
        CancellationToken cancellationToken = default);
}
