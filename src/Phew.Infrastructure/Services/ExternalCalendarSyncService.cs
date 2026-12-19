using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Phew.Core.Interfaces;
using Phew.Core.Models;
using Phew.Core.Services;
using Phew.Infrastructure.Backup;
using Phew.Infrastructure.Data;

namespace Phew.Infrastructure.Services;

/// <summary>
/// Provider-independent synchronization orchestration for external calendars and ICS subscriptions.
/// Coordinates per-account concurrency locking, restore-mode write blocking, full-snapshot and
/// incremental synchronization, ETag/NotModified handling, and bounded exponential backoff.
/// </summary>
public sealed class ExternalCalendarSyncService : IExternalCalendarSyncService
{
    private static readonly TimeSpan MaxBackoffDelay = TimeSpan.FromHours(24);

    private readonly IDbContextFactory<AppDbContext> _dbFactory;
    private readonly IExternalCalendarProviderRegistry _providerRegistry;
    private readonly IExternalCalendarAccountService _accountService;
    private readonly ExternalCalendarEventService _externalEventService;
    private readonly ILogger<ExternalCalendarSyncService> _logger;
    private readonly TimeProvider _timeProvider;
    private readonly ExternalCalendarSyncLock _syncLock;
    private readonly IcsSyncOptions _syncOptions;
    private readonly RestoreCoordinator? _restoreCoordinator;
    private readonly CalendarNotifier? _notifier;

    public ExternalCalendarSyncService(
        IDbContextFactory<AppDbContext> dbFactory,
        IExternalCalendarProviderRegistry providerRegistry,
        IExternalCalendarAccountService accountService,
        ExternalCalendarEventService externalEventService,
        ILogger<ExternalCalendarSyncService> logger,
        TimeProvider? timeProvider = null,
        ExternalCalendarSyncLock? syncLock = null,
        IOptions<IcsSyncOptions>? syncOptions = null,
        RestoreCoordinator? restoreCoordinator = null,
        CalendarNotifier? notifier = null)
    {
        _dbFactory = dbFactory;
        _providerRegistry = providerRegistry;
        _accountService = accountService;
        _externalEventService = externalEventService;
        _logger = logger;
        _timeProvider = timeProvider ?? TimeProvider.System;
        _syncLock = syncLock ?? new ExternalCalendarSyncLock();
        _syncOptions = syncOptions?.Value ?? new IcsSyncOptions();
        _restoreCoordinator = restoreCoordinator;
        _notifier = notifier;
    }

    public async Task<ExternalCalendarSyncOutcome> SyncAccountAsync(
        int accountId,
        DateTimeOffset rangeStartUtc,
        DateTimeOffset rangeEndUtc,
        CancellationToken cancellationToken = default)
    {
        if (_restoreCoordinator?.IsWriteBlocked == true)
        {
            return new ExternalCalendarSyncOutcome(
                Succeeded: false,
                AccountId: accountId,
                CalendarsProcessed: 0,
                EventsUpserted: 0,
                EventsDeleted: 0,
                ErrorCode: ExternalCalendarErrorCode.RestoreInProgress,
                ErrorMessage: "Synkronisering är tillfälligt pausad medan en återställning pågår.");
        }

        using var lockHandle = _syncLock.TryAcquire(accountId);
        if (lockHandle == null)
        {
            return new ExternalCalendarSyncOutcome(
                Succeeded: false,
                AccountId: accountId,
                CalendarsProcessed: 0,
                EventsUpserted: 0,
                EventsDeleted: 0,
                ErrorCode: ExternalCalendarErrorCode.SyncInProgress,
                ErrorMessage: "Synkronisering pågår redan för denna prenumeration.");
        }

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
        var allNotModified = true;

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
            if (!outcome.NotModified)
            {
                allNotModified = false;
            }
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

        _notifier?.NotifyChanged();

        return new ExternalCalendarSyncOutcome(
            Succeeded: true,
            AccountId: accountId,
            CalendarsProcessed: calendarsProcessed,
            EventsUpserted: totalUpserted,
            EventsDeleted: totalDeleted,
            NotModified: calendarsProcessed > 0 && allNotModified);
    }

    public async Task<ExternalCalendarSyncOutcome> SyncCalendarAsync(
        int externalCalendarId,
        DateTimeOffset rangeStartUtc,
        DateTimeOffset rangeEndUtc,
        CancellationToken cancellationToken = default)
    {
        if (_restoreCoordinator?.IsWriteBlocked == true)
        {
            return new ExternalCalendarSyncOutcome(
                Succeeded: false,
                AccountId: 0,
                CalendarsProcessed: 0,
                EventsUpserted: 0,
                EventsDeleted: 0,
                ErrorCode: ExternalCalendarErrorCode.RestoreInProgress,
                ErrorMessage: "Synkronisering är tillfälligt pausad medan en återställning pågår.");
        }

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

        using var lockHandle = _syncLock.TryAcquire(calendar.ExternalCalendarAccountId);
        if (lockHandle == null)
        {
            return new ExternalCalendarSyncOutcome(
                Succeeded: false,
                AccountId: calendar.ExternalCalendarAccountId,
                CalendarsProcessed: 0,
                EventsUpserted: 0,
                EventsDeleted: 0,
                ErrorCode: ExternalCalendarErrorCode.SyncInProgress,
                ErrorMessage: "Synkronisering pågår redan för denna prenumeration.");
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
        var attemptStart = _timeProvider.GetUtcNow();
        await MarkSyncStartedAsync(calendar.Id, attemptStart, cancellationToken);

        var upserted = 0;
        var deleted = 0;
        var notModified = false;
        string? pageToken = null;
        var cursor = calendar.SyncCursor;

        try
        {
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
                    await RecordSyncFailureAsync(
                        account.Id,
                        calendar.Id,
                        fetchResult.ErrorCode,
                        fetchResult.ErrorMessage ?? "Synkronisering misslyckades.",
                        cancellationToken);

                    return new ExternalCalendarSyncOutcome(
                        Succeeded: false,
                        AccountId: account.Id,
                        CalendarsProcessed: 0,
                        EventsUpserted: upserted,
                        EventsDeleted: deleted,
                        ErrorCode: fetchResult.ErrorCode,
                        ErrorMessage: fetchResult.ErrorMessage);
                }

                if (fetchResult.NotModified)
                {
                    notModified = true;
                    if (!string.IsNullOrWhiteSpace(fetchResult.NextSyncCursor))
                    {
                        cursor = fetchResult.NextSyncCursor;
                    }
                    break;
                }

                if (fetchResult.IsFullSnapshot)
                {
                    var snapshotInputs = fetchResult.UpsertedEvents
                        .Select(ev => CloneWithSourceId(ev, calendar.CalendarSourceId, _timeProvider.GetUtcNow()))
                        .ToList();

                    var (snapUpserted, snapDeleted) = await _externalEventService.ReconcileFullSnapshotAsync(
                        calendar.CalendarSourceId,
                        snapshotInputs,
                        cancellationToken);

                    upserted += snapUpserted;
                    deleted += snapDeleted;
                }
                else
                {
                    foreach (var ev in fetchResult.UpsertedEvents)
                    {
                        var input = CloneWithSourceId(ev, calendar.CalendarSourceId, _timeProvider.GetUtcNow());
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
                }

                pageToken = fetchResult.NextPageToken;
                if (!string.IsNullOrWhiteSpace(fetchResult.NextSyncCursor))
                {
                    cursor = fetchResult.NextSyncCursor;
                }
            }
            while (!string.IsNullOrWhiteSpace(pageToken));
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            await RecordSyncInterruptedAsync(calendar.Id, CancellationToken.None);
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogError("Oväntat fel vid synkronisering av extern kalender {ExternalCalendarId} ({ExceptionType}).",
                calendar.Id, ex.GetType().Name);
            await RecordSyncFailureAsync(
                account.Id,
                calendar.Id,
                ExternalCalendarErrorCode.ProviderError,
                "Ett oväntat fel inträffade vid synkronisering. Försök igen senare.",
                cancellationToken);

            return new ExternalCalendarSyncOutcome(
                Succeeded: false,
                AccountId: account.Id,
                CalendarsProcessed: 0,
                EventsUpserted: upserted,
                EventsDeleted: deleted,
                ErrorCode: ExternalCalendarErrorCode.ProviderError,
                ErrorMessage: "Ett oväntat fel inträffade vid synkronisering. Försök igen senare.");
        }

        await using var db = await _dbFactory.CreateDbContextAsync(cancellationToken);
        var trackedCalendar = await db.ExternalCalendars
            .Include(c => c.CalendarSource)
            .FirstOrDefaultAsync(c => c.Id == calendar.Id, cancellationToken);
        if (trackedCalendar != null)
        {
            var now = _timeProvider.GetUtcNow();
            var intervalMinutes = _syncOptions.ResolveEffectiveIntervalMinutes(trackedCalendar.SyncIntervalMinutes);

            trackedCalendar.SyncCursor = cursor;
            trackedCalendar.LastSuccessfulSyncAt = now;
            trackedCalendar.NextScheduledSyncAtUtc = now.AddMinutes(intervalMinutes);
            trackedCalendar.ConsecutiveFailureCount = 0;
            trackedCalendar.LastSyncErrorCode = null;
            trackedCalendar.LastSyncError = null;
            trackedCalendar.LastSyncOutcomeMessage = notModified
                ? "Oförändrad sedan senaste synkronisering."
                : $"Synkroniserad ({upserted} uppdaterade, {deleted} borttagna).";
            trackedCalendar.UpdatedAt = now;

            if (trackedCalendar.CalendarSource != null)
            {
                trackedCalendar.CalendarSource.LastSyncedAtUtc = now;
                trackedCalendar.CalendarSource.SyncStatus = trackedCalendar.CalendarSource.IsEnabled
                    ? CalendarSyncStatus.Synced
                    : CalendarSyncStatus.Disabled;
                trackedCalendar.CalendarSource.LastSyncError = null;
                trackedCalendar.CalendarSource.UpdatedAt = now;
            }
            await db.SaveChangesAsync(cancellationToken);
        }

        _logger.LogDebug(
            "Synkroniserade extern kalender {ExternalCalendarId} (oförändrad={NotModified}, uppdat={Upserted}, borttagna={Deleted}).",
            calendar.Id, notModified, upserted, deleted);

        return new ExternalCalendarSyncOutcome(
            Succeeded: true,
            AccountId: account.Id,
            CalendarsProcessed: 1,
            EventsUpserted: upserted,
            EventsDeleted: deleted,
            NotModified: notModified);
    }

    private async Task MarkSyncStartedAsync(int externalCalendarId, DateTimeOffset now, CancellationToken ct)
    {
        await using var db = await _dbFactory.CreateDbContextAsync(ct);
        var tracked = await db.ExternalCalendars
            .Include(c => c.CalendarSource)
            .FirstOrDefaultAsync(c => c.Id == externalCalendarId, ct);
        if (tracked == null) return;

        tracked.LastSyncAttemptAtUtc = now;
        tracked.UpdatedAt = now;
        if (tracked.CalendarSource != null && tracked.CalendarSource.IsEnabled)
        {
            tracked.CalendarSource.SyncStatus = CalendarSyncStatus.Syncing;
            tracked.CalendarSource.UpdatedAt = now;
        }
        await db.SaveChangesAsync(ct);
    }

    private async Task RecordSyncInterruptedAsync(int externalCalendarId, CancellationToken ct)
    {
        await using var db = await _dbFactory.CreateDbContextAsync(ct);
        var tracked = await db.ExternalCalendars
            .Include(c => c.CalendarSource)
            .FirstOrDefaultAsync(c => c.Id == externalCalendarId, ct);
        if (tracked == null) return;

        var now = _timeProvider.GetUtcNow();
        tracked.NextScheduledSyncAtUtc = now.AddMinutes(5);
        tracked.UpdatedAt = now;
        if (tracked.CalendarSource != null)
        {
            tracked.CalendarSource.SyncStatus = tracked.CalendarSource.IsEnabled
                ? (tracked.LastSuccessfulSyncAt.HasValue ? CalendarSyncStatus.Synced : CalendarSyncStatus.Pending)
                : CalendarSyncStatus.Disabled;
            tracked.CalendarSource.UpdatedAt = now;
        }
        await db.SaveChangesAsync(ct);
    }

    private async Task RecordSyncFailureAsync(
        int accountId,
        int externalCalendarId,
        ExternalCalendarErrorCode errorCode,
        string safeErrorMessage,
        CancellationToken ct)
    {
        var now = _timeProvider.GetUtcNow();
        var trimmedError = safeErrorMessage.Length > ExternalCalendar.MaxLastSyncErrorLength
            ? safeErrorMessage[..ExternalCalendar.MaxLastSyncErrorLength]
            : safeErrorMessage;

        await using var db = await _dbFactory.CreateDbContextAsync(ct);
        var tracked = await db.ExternalCalendars
            .Include(c => c.CalendarSource)
            .FirstOrDefaultAsync(c => c.Id == externalCalendarId, ct);

        if (tracked != null)
        {
            tracked.ConsecutiveFailureCount = Math.Min(tracked.ConsecutiveFailureCount + 1, 10);
            tracked.LastSyncErrorCode = errorCode;
            tracked.LastSyncError = trimmedError;
            tracked.LastSyncOutcomeMessage = trimmedError.Length > ExternalCalendar.MaxLastSyncOutcomeMessageLength
                ? trimmedError[..ExternalCalendar.MaxLastSyncOutcomeMessageLength]
                : trimmedError;

            var baseInterval = TimeSpan.FromMinutes(_syncOptions.ResolveEffectiveIntervalMinutes(tracked.SyncIntervalMinutes));
            var backoffMultiplier = Math.Pow(2, Math.Min(tracked.ConsecutiveFailureCount - 1, 5));
            var backoffDelay = TimeSpan.FromTicks(Math.Min(
                (long)(baseInterval.Ticks * backoffMultiplier),
                MaxBackoffDelay.Ticks));
            tracked.NextScheduledSyncAtUtc = now + backoffDelay;
            tracked.UpdatedAt = now;

            if (tracked.CalendarSource != null)
            {
                tracked.CalendarSource.SyncStatus = tracked.CalendarSource.IsEnabled
                    ? CalendarSyncStatus.Error
                    : CalendarSyncStatus.Disabled;
                tracked.CalendarSource.LastSyncError = trimmedError;
                tracked.CalendarSource.UpdatedAt = now;
            }
            await db.SaveChangesAsync(ct);
        }

        var accountStatus = errorCode switch
        {
            ExternalCalendarErrorCode.AccessRevoked => ExternalAccountConnectionStatus.Revoked,
            ExternalCalendarErrorCode.SsrfBlocked or ExternalCalendarErrorCode.InvalidUrl => ExternalAccountConnectionStatus.NeedsAttention,
            _ => ExternalAccountConnectionStatus.Error
        };

        await _accountService.UpdateConnectionStatusAsync(
            accountId,
            accountStatus,
            errorCode,
            trimmedError,
            ct);
    }

    private static ExternalCalendarEventInput CloneWithSourceId(
        ExternalCalendarEventInput ev,
        int calendarSourceId,
        DateTimeOffset syncedAtUtc) =>
        new()
        {
            CalendarSourceId = calendarSourceId,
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
            LastSyncedAtUtc = syncedAtUtc
        };
}
