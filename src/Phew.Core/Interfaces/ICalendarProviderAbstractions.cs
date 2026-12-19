using Phew.Core.Models;

namespace Phew.Core.Interfaces;

/// <summary>
/// Describes static capabilities of a calendar source provider without coupling to any provider SDK.
/// </summary>
public sealed record CalendarProviderDescriptor(
    CalendarSourceProvider Provider,
    string DisplayName,
    bool IsExternal,
    bool SupportsIncrementalSync,
    bool SupportsWriteBack,
    bool RequiresServerSideCredentials);

/// <summary>
/// Request parameters for future external calendar synchronization providers.
/// </summary>
public sealed record CalendarSyncRequest(
    DateTimeOffset RangeStartUtc,
    DateTimeOffset RangeEndUtc,
    string? SyncToken = null);

/// <summary>
/// Result returned by a future external calendar synchronization provider.
/// </summary>
public sealed record CalendarProviderSyncResult(
    bool Succeeded,
    IReadOnlyList<ExternalCalendarEventInput> UpsertedEvents,
    IReadOnlyList<string> DeletedExternalEventIds,
    string? NextSyncToken = null,
    string? ErrorMessage = null);

/// <summary>
/// Future-ready provider contract for external calendar integrations (Google, Microsoft, Apple iCloud).
/// Concrete provider implementations are intentionally deferred to later CAL-2 phases.
/// </summary>
public interface ICalendarSyncProvider
{
    CalendarSourceProvider Provider { get; }

    Task<CalendarProviderSyncResult> FetchChangesAsync(
        CalendarSource source,
        CalendarSyncRequest request,
        CancellationToken cancellationToken = default);
}

/// <summary>
/// Server-side-only contract for encrypted storage of external calendar provider credentials
/// (e.g. OAuth refresh tokens or app-specific passwords).
/// </summary>
/// <remarks>
/// Implementations MUST live exclusively in server-side infrastructure (never in <c>Phew.Client</c> / Blazor WebAssembly)
/// and MUST encrypt credentials at rest (compatible with both self-hosted Docker and future cloud deployments).
/// No concrete credential storage or OAuth flow is implemented in CAL-2.1.
/// </remarks>
public interface ICalendarCredentialStore
{
    Task StoreEncryptedCredentialAsync(
        int calendarSourceId,
        string protectedPayload,
        CancellationToken cancellationToken = default);

    Task<string?> GetEncryptedCredentialAsync(
        int calendarSourceId,
        CancellationToken cancellationToken = default);

    Task DeleteCredentialAsync(
        int calendarSourceId,
        CancellationToken cancellationToken = default);
}
