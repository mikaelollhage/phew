using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Phew.Core.Interfaces;
using Phew.Core.Models;
using Phew.Infrastructure.Data;

namespace Phew.Infrastructure.Services;

/// <summary>
/// Provider-independent synchronization orchestration foundation for external calendars.
/// Concrete provider adapters and background scheduling will be enabled in CAL-2.4.1+.
/// </summary>
public sealed class ExternalCalendarSyncService : IExternalCalendarSyncService
{
    private readonly IDbContextFactory<AppDbContext> _dbFactory;
    private readonly IExternalCalendarProviderRegistry _providerRegistry;
    private readonly IExternalCalendarAccountService _accountService;
    private readonly ExternalCalendarEventService _externalEventService;
    private readonly ILogger<ExternalCalendarSyncService> _logger;
    private readonly TimeProvider _timeProvider;

    public ExternalCalendarSyncService(
        IDbContextFactory<AppDbContext> dbFactory,
        IExternalCalendarProviderRegistry providerRegistry,
        IExternalCalendarAccountService accountService,
        ExternalCalendarEventService externalEventService,
        ILogger<ExternalCalendarSyncService> logger,
        TimeProvider? timeProvider = null)
    {
        _dbFactory = dbFactory;
        _providerRegistry = providerRegistry;
        _accountService = accountService;
        _externalEventService = externalEventService;
        _logger = logger;
        _timeProvider = timeProvider ?? TimeProvider.System;
    }

    public async Task<ExternalCalendarSyncOutcome> SyncAccountAsync(
        int accountId,
        DateTimeOffset rangeStartUtc,
        DateTimeOffset rangeEndUtc,
        CancellationToken cancellationToken = default)
    {
        var account = await _accountService.GetAccountByIdAsync(accountId, cancellationToken);
        if (account == null)
        {
            return new ExternalCalendarSyncOutcome(
                Succeeded: false,
                AccountId: accountId,
                CalendarsProcessed: 0,
                EventsUpserted: 0,
                EventsDeleted: 0,
                ErrorCode: ExternalCalendarErrorCode.AccountNotFound,
                ErrorMessage: "Externt kalenderkonto hittades inte.");
        }

        if (!_providerRegistry.TryGetProvider(account.Provider, out var provider) || provider == null)
        {
            return new ExternalCalendarSyncOutcome(
                Succeeded: false,
                AccountId: accountId,
                CalendarsProcessed: 0,
                EventsUpserted: 0,
                EventsDeleted: 0,
                ErrorCode: ExternalCalendarErrorCode.UnsupportedProvider,
                ErrorMessage: $"Leverantören {account.Provider} är inte tillgänglig.");
        }

        var tokenResult = await _accountService.GetDecryptedTokensForBackendAsync(accountId, cancellationToken);
        if (!tokenResult.Succeeded)
        {
            return new ExternalCalendarSyncOutcome(
                Succeeded: false,
                AccountId: accountId,
                CalendarsProcessed: 0,
                EventsUpserted: 0,
                EventsDeleted: 0,
                ErrorCode: tokenResult.ErrorCode,
                ErrorMessage: tokenResult.SafeDiagnostic ?? "Åtkomsttoken är inte tillgänglig.");
        }

        var accessToken = tokenResult.AccessToken;
        if (string.IsNullOrEmpty(accessToken) ||
            (tokenResult.AccessTokenExpiresAtUtc.HasValue && tokenResult.AccessTokenExpiresAtUtc.Value <= _timeProvider.GetUtcNow().AddMinutes(1)))
        {
            if (string.IsNullOrEmpty(tokenResult.RefreshToken))
            {
                await _accountService.UpdateConnectionStatusAsync(
                    accountId,
                    ExternalAccountConnectionStatus.Expired,
                    ExternalCalendarErrorCode.TokenExpired,
                    "Åtkomsttoken har gått ut.",
                    cancellationToken);

                return new ExternalCalendarSyncOutcome(
                    Succeeded: false,
                    AccountId: accountId,
                    CalendarsProcessed: 0,
                    EventsUpserted: 0,
                    EventsDeleted: 0,
                    ErrorCode: ExternalCalendarErrorCode.TokenExpired,
                    ErrorMessage: "Åtkomsttoken har gått ut.");
            }

            var refresh = await provider.RefreshTokenAsync(account, tokenResult.RefreshToken, cancellationToken);
            if (!refresh.Succeeded || refresh.Tokens == null || string.IsNullOrEmpty(refresh.Tokens.AccessToken))
            {
                var status = refresh.ErrorCode == ExternalCalendarErrorCode.AccessRevoked
                    ? ExternalAccountConnectionStatus.Revoked
                    : ExternalAccountConnectionStatus.NeedsAttention;
                await _accountService.UpdateConnectionStatusAsync(
                    accountId,
                    status,
                    refresh.ErrorCode,
                    refresh.ErrorMessage ?? "Kunde inte förnya åtkomsttoken.",
                    cancellationToken);

                return new ExternalCalendarSyncOutcome(
                    Succeeded: false,
                    AccountId: accountId,
                    CalendarsProcessed: 0,
                    EventsUpserted: 0,
                    EventsDeleted: 0,
                    ErrorCode: refresh.ErrorCode,
                    ErrorMessage: refresh.ErrorMessage ?? "Kunde inte förnya åtkomsttoken.");
            }

            await _accountService.StoreAccountTokensAsync(accountId, refresh.Tokens, cancellationToken);
            accessToken = refresh.Tokens.AccessToken;
        }

        var totalUpserted = 0;
        var totalDeleted = 0;
        var calendarsProcessed = 0;

        foreach (var calendar in account.Calendars.Where(c => c.CalendarSource?.IsEnabled == true))
        {
            var outcome = await SyncSingleCalendarInternalAsync(
                provider, account, calendar, accessToken!, rangeStartUtc, rangeEndUtc, cancellationToken);
            if (!outcome.Succeeded)
            {
                return outcome;
            }

            calendarsProcessed++;
            totalUpserted += outcome.EventsUpserted;
            totalDeleted += outcome.EventsDeleted;
        }

        await using var db = await _dbFactory.CreateDbContextAsync(cancellationToken);
        var trackedAccount = await db.ExternalCalendarAccounts.FirstOrDefaultAsync(a => a.Id == accountId, cancellationToken);
        if (trackedAccount != null)
        {
            var now = _timeProvider.GetUtcNow();
            trackedAccount.LastSuccessfulSyncAt = now;
            trackedAccount.LastErrorCode = null;
            trackedAccount.LastErrorMessage = null;
            trackedAccount.ConnectionStatus = ExternalAccountConnectionStatus.Connected;
            trackedAccount.UpdatedAt = now;
            await db.SaveChangesAsync(cancellationToken);
        }

        return new ExternalCalendarSyncOutcome(
            Succeeded: true,
            AccountId: accountId,
            CalendarsProcessed: calendarsProcessed,
            EventsUpserted: totalUpserted,
            EventsDeleted: totalDeleted);
    }

    public async Task<ExternalCalendarSyncOutcome> SyncCalendarAsync(
        int externalCalendarId,
        DateTimeOffset rangeStartUtc,
        DateTimeOffset rangeEndUtc,
        CancellationToken cancellationToken = default)
    {
        await using var db = await _dbFactory.CreateDbContextAsync(cancellationToken);
        var calendar = await db.ExternalCalendars
            .AsNoTracking()
            .Include(c => c.ExternalCalendarAccount)
            .Include(c => c.CalendarSource)
            .FirstOrDefaultAsync(c => c.Id == externalCalendarId, cancellationToken);

        if (calendar?.ExternalCalendarAccount == null)
        {
            return new ExternalCalendarSyncOutcome(
                Succeeded: false,
                AccountId: 0,
                CalendarsProcessed: 0,
                EventsUpserted: 0,
                EventsDeleted: 0,
                ErrorCode: ExternalCalendarErrorCode.AccountNotFound,
                ErrorMessage: "Extern kalender hittades inte.");
        }

        if (!_providerRegistry.TryGetProvider(calendar.ExternalCalendarAccount.Provider, out var provider) || provider == null)
        {
            return new ExternalCalendarSyncOutcome(
                Succeeded: false,
                AccountId: calendar.ExternalCalendarAccountId,
                CalendarsProcessed: 0,
                EventsUpserted: 0,
                EventsDeleted: 0,
                ErrorCode: ExternalCalendarErrorCode.UnsupportedProvider,
                ErrorMessage: $"Leverantören {calendar.ExternalCalendarAccount.Provider} är inte tillgänglig.");
        }

        var tokenResult = await _accountService.GetDecryptedTokensForBackendAsync(calendar.ExternalCalendarAccountId, cancellationToken);
        if (!tokenResult.Succeeded || string.IsNullOrEmpty(tokenResult.AccessToken))
        {
            return new ExternalCalendarSyncOutcome(
                Succeeded: false,
                AccountId: calendar.ExternalCalendarAccountId,
                CalendarsProcessed: 0,
                EventsUpserted: 0,
                EventsDeleted: 0,
                ErrorCode: tokenResult.ErrorCode,
                ErrorMessage: tokenResult.SafeDiagnostic ?? "Åtkomsttoken är inte tillgänglig.");
        }

        return await SyncSingleCalendarInternalAsync(
            provider, calendar.ExternalCalendarAccount, calendar, tokenResult.AccessToken, rangeStartUtc, rangeEndUtc, cancellationToken);
    }

    private async Task<ExternalCalendarSyncOutcome> SyncSingleCalendarInternalAsync(
        IExternalCalendarProvider provider,
        ExternalCalendarAccount account,
        ExternalCalendar calendar,
        string accessToken,
        DateTimeOffset rangeStartUtc,
        DateTimeOffset rangeEndUtc,
        CancellationToken cancellationToken)
    {
        var upserted = 0;
        var deleted = 0;
        string? pageToken = null;
        var cursor = calendar.SyncCursor;

        do
        {
            var fetchResult = await provider.FetchEventsAsync(
                account,
                calendar,
                accessToken,
                new ExternalSyncFetchRequest(rangeStartUtc, rangeEndUtc, cursor, pageToken),
                cancellationToken);

            if (!fetchResult.Succeeded)
            {
                if (fetchResult.ErrorCode == ExternalCalendarErrorCode.AccessRevoked)
                {
                    await _accountService.UpdateConnectionStatusAsync(
                        account.Id,
                        ExternalAccountConnectionStatus.Revoked,
                        fetchResult.ErrorCode,
                        fetchResult.ErrorMessage,
                        cancellationToken);
                }

                return new ExternalCalendarSyncOutcome(
                    Succeeded: false,
                    AccountId: account.Id,
                    CalendarsProcessed: 0,
                    EventsUpserted: upserted,
                    EventsDeleted: deleted,
                    ErrorCode: fetchResult.ErrorCode,
                    ErrorMessage: fetchResult.ErrorMessage);
            }

            foreach (var ev in fetchResult.UpsertedEvents)
            {
                var input = new ExternalCalendarEventInput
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
                    IsDeletedAtProvider = ev.IsDeletedAtProvider,
                    RecurrenceRule = ev.RecurrenceRule,
                    ProviderRecurrenceReference = ev.ProviderRecurrenceReference,
                    ProviderETag = ev.ProviderETag,
                    IsProviderPrivate = ev.IsProviderPrivate,
                    VisibilityOverride = ev.VisibilityOverride,
                    OwnerFamilyMemberId = ev.OwnerFamilyMemberId,
                    ParticipantMemberIds = ev.ParticipantMemberIds,
                    LastSyncedAtUtc = _timeProvider.GetUtcNow()
                };
                await _externalEventService.UpsertExternalEventAsync(input, cancellationToken);
                upserted++;
            }

            foreach (var deletedId in fetchResult.DeletedExternalEventIds)
            {
                if (await _externalEventService.MarkDeletedAtProviderAsync(calendar.CalendarSourceId, deletedId, cancellationToken))
                {
                    deleted++;
                }
            }

            pageToken = fetchResult.NextPageToken;
            if (!string.IsNullOrWhiteSpace(fetchResult.NextSyncCursor))
            {
                cursor = fetchResult.NextSyncCursor;
            }
        }
        while (!string.IsNullOrWhiteSpace(pageToken));

        await using var db = await _dbFactory.CreateDbContextAsync(cancellationToken);
        var trackedCalendar = await db.ExternalCalendars
            .Include(c => c.CalendarSource)
            .FirstOrDefaultAsync(c => c.Id == calendar.Id, cancellationToken);
        if (trackedCalendar != null)
        {
            var now = _timeProvider.GetUtcNow();
            trackedCalendar.SyncCursor = cursor;
            trackedCalendar.LastSuccessfulSyncAt = now;
            trackedCalendar.LastSyncErrorCode = null;
            trackedCalendar.LastSyncError = null;
            trackedCalendar.UpdatedAt = now;
            if (trackedCalendar.CalendarSource != null)
            {
                trackedCalendar.CalendarSource.LastSyncedAtUtc = now;
                trackedCalendar.CalendarSource.SyncStatus = CalendarSyncStatus.Synced;
                trackedCalendar.CalendarSource.LastSyncError = null;
                trackedCalendar.CalendarSource.UpdatedAt = now;
            }
            await db.SaveChangesAsync(cancellationToken);
        }

        _logger.LogDebug(
            "Synkroniserade extern kalender {ExternalCalendarId} (uppdat={Upserted}, borttagna={Deleted}).",
            calendar.Id, upserted, deleted);

        return new ExternalCalendarSyncOutcome(
            Succeeded: true,
            AccountId: account.Id,
            CalendarsProcessed: 1,
            EventsUpserted: upserted,
            EventsDeleted: deleted);
    }
}
