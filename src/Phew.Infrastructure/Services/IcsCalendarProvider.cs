using System.Text.Json;
using Microsoft.Extensions.Logging;
using Phew.Core.Interfaces;
using Phew.Core.Models;
using Phew.Core.Services;

namespace Phew.Infrastructure.Services;

/// <summary>
/// Concrete <see cref="IExternalCalendarProvider"/> implementation for secure ICS/iCalendar subscriptions.
/// Integrates with <see cref="ExternalCalendarProviderRegistry"/> and <see cref="ExternalCalendarSyncService"/>.
/// The encrypted subscription URL is passed via <c>accessToken</c> from <see cref="ExternalCalendarAccountToken"/>
/// and is never logged or returned in DTOs.
/// </summary>
public sealed class IcsCalendarProvider : IExternalCalendarProvider
{
    public const string DefaultProviderCalendarId = "ics-feed";

    private readonly ISecureIcsFetcher _fetcher;
    private readonly ILogger<IcsCalendarProvider> _logger;

    public IcsCalendarProvider(
        ISecureIcsFetcher fetcher,
        ILogger<IcsCalendarProvider> logger)
    {
        _fetcher = fetcher ?? throw new ArgumentNullException(nameof(fetcher));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    public CalendarSourceProvider Provider => CalendarSourceProvider.IcsSubscription;

    public Task<ExternalAuthorizationStartResult> StartAuthorizationAsync(
        ExternalAuthorizationStartRequest request,
        CancellationToken cancellationToken = default) =>
        Task.FromResult(new ExternalAuthorizationStartResult(
            Succeeded: false,
            ErrorCode: ExternalCalendarErrorCode.NotImplemented,
            ErrorMessage: "ICS-prenumerationer använder prenumerations-URL istället för OAuth."));

    public Task<ExternalAuthorizationCompleteResult> CompleteAuthorizationAsync(
        ExternalAuthorizationCompleteRequest request,
        CancellationToken cancellationToken = default) =>
        Task.FromResult(new ExternalAuthorizationCompleteResult(
            Succeeded: false,
            ErrorCode: ExternalCalendarErrorCode.NotImplemented,
            ErrorMessage: "ICS-prenumerationer använder prenumerations-URL istället för OAuth."));

    public Task<ExternalCalendarDiscoveryResult> DiscoverCalendarsAsync(
        ExternalCalendarAccount account,
        string accessToken,
        CancellationToken cancellationToken = default) =>
        Task.FromResult(new ExternalCalendarDiscoveryResult(
            Succeeded: true,
            Calendars:
            [
                new DiscoveredExternalCalendarInput
                {
                    ProviderCalendarIdentifier = DefaultProviderCalendarId,
                    DisplayName = account.DisplayName,
                    IsEnabled = true,
                    IsReadOnly = true
                }
            ]));

    public Task<ExternalTokenRefreshResult> RefreshTokenAsync(
        ExternalCalendarAccount account,
        string refreshToken,
        CancellationToken cancellationToken = default) =>
        Task.FromResult(new ExternalTokenRefreshResult(
            Succeeded: false,
            ErrorCode: ExternalCalendarErrorCode.NotImplemented,
            ErrorMessage: "ICS-prenumerationer använder inte förnybara OAuth-tokens."));

    public async Task<ExternalCalendarEventsFetchResult> FetchEventsAsync(
        ExternalCalendarAccount account,
        ExternalCalendar calendar,
        string accessToken,
        ExternalSyncFetchRequest request,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(accessToken))
        {
            return new ExternalCalendarEventsFetchResult(
                Succeeded: false,
                UpsertedEvents: [],
                DeletedExternalEventIds: [],
                ErrorCode: ExternalCalendarErrorCode.ConfigurationMissing,
                ErrorMessage: "Prenumerations-URL saknas för ICS-prenumerationen.");
        }

        var cursorState = ParseSyncCursor(request.SyncCursor);

        var fetchResult = await _fetcher.FetchAsync(
            new IcsFetchRequest(
                SubscriptionUrl: accessToken,
                ETag: cursorState?.ETag,
                LastModified: cursorState?.LastModified),
            cancellationToken);

        if (!fetchResult.Succeeded)
        {
            return new ExternalCalendarEventsFetchResult(
                Succeeded: false,
                UpsertedEvents: [],
                DeletedExternalEventIds: [],
                ErrorCode: fetchResult.ErrorCode,
                ErrorMessage: fetchResult.SafeErrorMessage ?? "Kunde inte hämta ICS-flödet.");
        }

        var nextCursor = SerializeSyncCursor(fetchResult.ETag, fetchResult.LastModified);

        if (fetchResult.NotModified)
        {
            _logger.LogDebug("ICS-flöde för konto {AccountId} var oförändrat (304 Not Modified).", account.Id);
            return new ExternalCalendarEventsFetchResult(
                Succeeded: true,
                UpsertedEvents: [],
                DeletedExternalEventIds: [],
                NextSyncCursor: nextCursor,
                NotModified: true,
                IsFullSnapshot: false);
        }

        var parseResult = IcsCalendarParser.Parse(
            fetchResult.Content ?? string.Empty,
            request.RangeStartUtc,
            request.RangeEndUtc);

        if (!parseResult.Succeeded)
        {
            _logger.LogWarning(
                "Kunde inte tolka ICS-flöde för konto {AccountId}: {ErrorMessage}",
                account.Id, parseResult.ErrorMessage);
            return new ExternalCalendarEventsFetchResult(
                Succeeded: false,
                UpsertedEvents: [],
                DeletedExternalEventIds: [],
                ErrorCode: ExternalCalendarErrorCode.MalformedFeed,
                ErrorMessage: parseResult.ErrorMessage ?? "ICS-flödet kunde inte tolkas.");
        }

        var ownerId = calendar.CalendarSource?.OwnerFamilyMemberId ?? account.OwnerFamilyMemberId;
        IReadOnlyList<int>? defaultParticipants = ownerId.HasValue ? [ownerId.Value] : null;

        var events = parseResult.Events
            .Select(ev => new ExternalCalendarEventInput
            {
                CalendarSourceId = calendar.CalendarSourceId,
                ExternalEventId = ev.ExternalEventId,
                ExternalSeriesMasterId = ev.ExternalSeriesMasterId,
                Title = ev.Title,
                Description = ev.Description,
                StartUtc = ev.StartUtc,
                EndUtc = ev.EndUtc,
                AllDayStartDate = ev.AllDayStartDate,
                AllDayEndDateExclusive = ev.AllDayEndDateExclusive,
                TimeZoneId = ev.TimeZoneId,
                IsAllDay = ev.IsAllDay,
                Location = ev.Location,
                IsCancelled = ev.IsCancelled,
                IsDeletedAtProvider = false,
                RecurrenceRule = ev.RecurrenceRule,
                ProviderRecurrenceReference = ev.ProviderRecurrenceReference,
                IsProviderPrivate = ev.IsProviderPrivate,
                OwnerFamilyMemberId = ownerId,
                ParticipantMemberIds = defaultParticipants
            })
            .ToList();

        return new ExternalCalendarEventsFetchResult(
            Succeeded: true,
            UpsertedEvents: events,
            DeletedExternalEventIds: [],
            NextSyncCursor: nextCursor,
            NotModified: false,
            IsFullSnapshot: true);
    }

    public Task<ExternalDisconnectResult> RevokeAccessAsync(
        ExternalCalendarAccount account,
        string? accessToken,
        string? refreshToken,
        CancellationToken cancellationToken = default) =>
        Task.FromResult(new ExternalDisconnectResult(Succeeded: true));

    private static IcsCursorState? ParseSyncCursor(string? rawCursor)
    {
        if (string.IsNullOrWhiteSpace(rawCursor))
            return null;

        try
        {
            return JsonSerializer.Deserialize<IcsCursorState>(rawCursor);
        }
        catch
        {
            return null;
        }
    }

    private static string? SerializeSyncCursor(string? etag, string? lastModified)
    {
        if (string.IsNullOrWhiteSpace(etag) && string.IsNullOrWhiteSpace(lastModified))
            return null;

        return JsonSerializer.Serialize(new IcsCursorState(etag, lastModified));
    }

    private sealed record IcsCursorState(string? ETag, string? LastModified);
}
