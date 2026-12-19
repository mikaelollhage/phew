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
/// Manages the full lifecycle of ICS/iCalendar subscriptions (creation, editing, pausing/resuming,
/// safe deletion, manual synchronization, and scheduled due-subscription processing) on top of
/// <see cref="IExternalCalendarAccountService"/> and <see cref="IExternalCalendarSyncService"/>.
/// </summary>
public sealed class IcsSubscriptionService
{
    private readonly IDbContextFactory<AppDbContext> _dbFactory;
    private readonly IExternalCalendarAccountService _accountService;
    private readonly IExternalCalendarSyncService _syncService;
    private readonly CalendarNotifier _notifier;
    private readonly IcsSyncOptions _options;
    private readonly ILogger<IcsSubscriptionService> _logger;
    private readonly TimeProvider _timeProvider;
    private readonly RestoreCoordinator? _restoreCoordinator;

    public IcsSubscriptionService(
        IDbContextFactory<AppDbContext> dbFactory,
        IExternalCalendarAccountService accountService,
        IExternalCalendarSyncService syncService,
        CalendarNotifier notifier,
        IOptions<IcsSyncOptions> options,
        ILogger<IcsSubscriptionService> logger,
        TimeProvider? timeProvider = null,
        RestoreCoordinator? restoreCoordinator = null)
    {
        _dbFactory = dbFactory;
        _accountService = accountService;
        _syncService = syncService;
        _notifier = notifier;
        _options = options?.Value ?? new IcsSyncOptions();
        _logger = logger;
        _timeProvider = timeProvider ?? TimeProvider.System;
        _restoreCoordinator = restoreCoordinator;
    }

    public async Task<List<IcsSubscriptionDto>> GetAllAsync(CancellationToken cancellationToken = default)
    {
        await using var db = await _dbFactory.CreateDbContextAsync(cancellationToken);

        var accounts = await db.ExternalCalendarAccounts
            .AsNoTracking()
            .AsSplitQuery()
            .Include(a => a.OwnerFamilyMember)
            .Include(a => a.Calendars)
                .ThenInclude(c => c.CalendarSource)
                    .ThenInclude(s => s!.OwnerFamilyMember)
            .Where(a => a.Provider == CalendarSourceProvider.IcsSubscription &&
                        a.ConnectionStatus != ExternalAccountConnectionStatus.Disconnected)
            .ToListAsync(cancellationToken);

        var sourceIds = accounts
            .SelectMany(a => a.Calendars)
            .Select(c => c.CalendarSourceId)
            .Distinct()
            .ToList();

        var eventCounts = sourceIds.Count > 0
            ? await db.ExternalCalendarEvents
                .AsNoTracking()
                .Where(e => sourceIds.Contains(e.CalendarSourceId) && !e.IsDeletedAtProvider)
                .GroupBy(e => e.CalendarSourceId)
                .Select(g => new { SourceId = g.Key, Count = g.Count() })
                .ToDictionaryAsync(x => x.SourceId, x => x.Count, cancellationToken)
            : new Dictionary<int, int>();

        return accounts
            .OrderBy(a => a.Calendars.FirstOrDefault()?.CalendarSource?.SubscriptionType ?? CalendarSubscriptionType.Calendar)
            .ThenByDescending(a => a.IsHouseholdAccount)
            .ThenBy(a => a.OwnerFamilyMember?.SortOrder ?? int.MaxValue)
            .ThenBy(a => a.DisplayName, StringComparer.OrdinalIgnoreCase)
            .ThenBy(a => a.Id)
            .Select(a => MapToDto(a, eventCounts))
            .Where(d => d != null)
            .Cast<IcsSubscriptionDto>()
            .ToList();
    }

    public async Task<IcsSubscriptionDto?> GetByAccountIdAsync(
        int accountId,
        CancellationToken cancellationToken = default)
    {
        await using var db = await _dbFactory.CreateDbContextAsync(cancellationToken);

        var account = await db.ExternalCalendarAccounts
            .AsNoTracking()
            .AsSplitQuery()
            .Include(a => a.OwnerFamilyMember)
            .Include(a => a.Calendars)
                .ThenInclude(c => c.CalendarSource)
                    .ThenInclude(s => s!.OwnerFamilyMember)
            .FirstOrDefaultAsync(
                a => a.Id == accountId && a.Provider == CalendarSourceProvider.IcsSubscription,
                cancellationToken);

        if (account == null)
            return null;

        var cal = account.Calendars.FirstOrDefault();
        var count = cal != null
            ? await db.ExternalCalendarEvents
                .AsNoTracking()
                .CountAsync(e => e.CalendarSourceId == cal.CalendarSourceId && !e.IsDeletedAtProvider, cancellationToken)
            : 0;

        var counts = cal != null
            ? new Dictionary<int, int> { [cal.CalendarSourceId] = count }
            : new Dictionary<int, int>();

        return MapToDto(account, counts);
    }

    public async Task<CreateIcsSubscriptionResponseDto> CreateAsync(
        CreateIcsSubscriptionRequest request,
        bool syncImmediately = true,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        var displayName = ValidateDisplayName(request.DisplayName);
        ValidateSubscriptionType(request.SubscriptionType);
        ValidateOwnership(request.OwnershipScope, request.OwnerFamilyMemberId);
        ValidateVisibility(request.DefaultVisibility);
        var intervalMinutes = ValidateSyncInterval(request.SyncIntervalMinutes);

        var urlValidation = IcsUrlValidator.ValidateAndNormalize(request.SubscriptionUrl);
        if (!urlValidation.IsValid || urlValidation.NormalizedUri == null)
        {
            throw new ArgumentException(
                urlValidation.SafeErrorMessage ?? "Ogiltig ICS-prenumerationsadress.",
                nameof(request));
        }

        string? normalizedColorKey = null;
        if (!string.IsNullOrWhiteSpace(request.ColorKey))
        {
            if (!FamilyMemberColorPalette.TryNormalizeKey(request.ColorKey, out var parsedColor))
                throw new ArgumentException("Ogiltig färgnyckel.", nameof(request));
            normalizedColorKey = parsedColor;
        }

        var isHousehold = request.OwnershipScope == CalendarOwnershipScope.Household;
        var ownerId = isHousehold ? null : request.OwnerFamilyMemberId;

        // Create account and encrypt subscription URL at rest via Data Protection (fails closed if unavailable).
        var account = await _accountService.CreateOrUpdateAccountAsync(
            new ExternalCalendarAccountInput
            {
                Provider = CalendarSourceProvider.IcsSubscription,
                DisplayName = displayName,
                ExternalAccountIdentifier = $"ics-{Guid.NewGuid():N}",
                AccountHint = urlValidation.SafeHostHint,
                OwnerFamilyMemberId = ownerId,
                IsHouseholdAccount = isHousehold,
                ConnectionStatus = ExternalAccountConnectionStatus.Connected
            },
            new ExternalCalendarTokenInput
            {
                AccessToken = urlValidation.NormalizedUri.AbsoluteUri
            },
            cancellationToken);

        var calendars = await _accountService.RegisterDiscoveredCalendarsAsync(
            account.Id,
            [
                new DiscoveredExternalCalendarInput
                {
                    ProviderCalendarIdentifier = IcsCalendarProvider.DefaultProviderCalendarId,
                    DisplayName = displayName,
                    ColorKey = normalizedColorKey,
                    IsEnabled = request.IsEnabled,
                    IsReadOnly = true,
                    SubscriptionType = request.SubscriptionType,
                    DefaultVisibility = request.DefaultVisibility,
                    DefaultReminderEnabled = false,
                    AllowDuplicateReminders = false,
                    SyncIntervalMinutes = intervalMinutes
                }
            ],
            cancellationToken);

        // Set initial next scheduled sync
        var createdCalendar = calendars.FirstOrDefault();
        if (createdCalendar != null)
        {
            await using var db = await _dbFactory.CreateDbContextAsync(cancellationToken);
            var tracked = await db.ExternalCalendars.FirstOrDefaultAsync(c => c.Id == createdCalendar.Id, cancellationToken);
            if (tracked != null)
            {
                tracked.NextScheduledSyncAtUtc = request.IsEnabled
                    ? _timeProvider.GetUtcNow()
                    : null;
                await db.SaveChangesAsync(cancellationToken);
            }
        }

        _logger.LogInformation(
            "Skapade ICS-prenumeration {AccountId} (Typ={SubscriptionType}, Hushåll={IsHousehold}, Host={HostHint}).",
            account.Id, request.SubscriptionType, isHousehold, urlValidation.SafeHostHint);

        IcsSyncResultDto? initialSync = null;
        if (syncImmediately && request.IsEnabled && _restoreCoordinator?.IsWriteBlocked != true)
        {
            initialSync = await SyncNowAsync(account.Id, cancellationToken);
        }

        var dto = await GetByAccountIdAsync(account.Id, cancellationToken)
            ?? throw new InvalidOperationException("Kunde inte läsa in den skapade ICS-prenumerationen.");

        return new CreateIcsSubscriptionResponseDto
        {
            Subscription = dto,
            InitialSync = initialSync
        };
    }

    public async Task<IcsSubscriptionDto> UpdateAsync(
        int accountId,
        UpdateIcsSubscriptionRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        var displayName = ValidateDisplayName(request.DisplayName);
        ValidateSubscriptionType(request.SubscriptionType);
        ValidateOwnership(request.OwnershipScope, request.OwnerFamilyMemberId);
        ValidateVisibility(request.DefaultVisibility);
        var intervalMinutes = ValidateSyncInterval(request.SyncIntervalMinutes);

        IcsUrlValidationResult? newUrlValidation = null;
        if (!string.IsNullOrWhiteSpace(request.SubscriptionUrl))
        {
            newUrlValidation = IcsUrlValidator.ValidateAndNormalize(request.SubscriptionUrl);
            if (!newUrlValidation.IsValid || newUrlValidation.NormalizedUri == null)
            {
                throw new ArgumentException(
                    newUrlValidation.SafeErrorMessage ?? "Ogiltig ICS-prenumerationsadress.",
                    nameof(request));
            }
        }

        string? normalizedColorKey = null;
        if (!string.IsNullOrWhiteSpace(request.ColorKey))
        {
            if (!FamilyMemberColorPalette.TryNormalizeKey(request.ColorKey, out var parsedColor))
                throw new ArgumentException("Ogiltig färgnyckel.", nameof(request));
            normalizedColorKey = parsedColor;
        }

        var isHousehold = request.OwnershipScope == CalendarOwnershipScope.Household;
        var ownerId = isHousehold ? null : request.OwnerFamilyMemberId;

        // If a new URL was supplied, encrypt and store it first (fail closed before mutating metadata).
        var feedChanged = false;
        if (newUrlValidation?.NormalizedUri != null)
        {
            var previous = await _accountService.GetDecryptedTokensForBackendAsync(accountId, cancellationToken);
            feedChanged = previous.AccessToken != newUrlValidation.NormalizedUri.AbsoluteUri;
            await _accountService.StoreAccountTokensAsync(
                accountId,
                new ExternalCalendarTokenInput { AccessToken = newUrlValidation.NormalizedUri.AbsoluteUri },
                cancellationToken);
        }

        await using var db = await _dbFactory.CreateDbContextAsync(cancellationToken);

        if (!isHousehold && ownerId.HasValue)
        {
            var ownerExists = await db.FamilyMembers
                .AsNoTracking()
                .AnyAsync(m => m.Id == ownerId.Value, cancellationToken);
            if (!ownerExists)
                throw new ArgumentException($"Familjemedlem med ID {ownerId.Value} hittades inte.", nameof(request));
        }

        var account = await db.ExternalCalendarAccounts
            .Include(a => a.Calendars)
                .ThenInclude(c => c.CalendarSource)
            .FirstOrDefaultAsync(
                a => a.Id == accountId && a.Provider == CalendarSourceProvider.IcsSubscription,
                cancellationToken)
            ?? throw new KeyNotFoundException($"ICS-prenumeration med ID {accountId} hittades inte.");

        var now = _timeProvider.GetUtcNow();
        account.DisplayName = displayName;
        account.IsHouseholdAccount = isHousehold;
        account.OwnerFamilyMemberId = ownerId;
        if (newUrlValidation != null)
        {
            account.AccountHint = newUrlValidation.SafeHostHint;
            account.LastErrorCode = null;
            account.LastErrorMessage = null;
            account.ConnectionStatus = ExternalAccountConnectionStatus.Connected;
        }
        account.UpdatedAt = now;

        var cal = account.Calendars.FirstOrDefault();
        if (cal != null)
        {
            cal.DisplayName = displayName;
            cal.SyncIntervalMinutes = intervalMinutes;
            if (newUrlValidation != null)
            {
                // Reset conditional GET cursor when URL changes so next sync fetches fresh data
                cal.SyncCursor = null;
                cal.ConsecutiveFailureCount = 0;
                cal.LastSyncErrorCode = null;
                cal.LastSyncError = null;
                cal.NextScheduledSyncAtUtc = request.IsEnabled ? now : null;
            }
            else if (request.IsEnabled && !cal.NextScheduledSyncAtUtc.HasValue)
            {
                cal.NextScheduledSyncAtUtc = now.AddMinutes(_options.ResolveEffectiveIntervalMinutes(intervalMinutes));
            }
            else if (!request.IsEnabled)
            {
                cal.NextScheduledSyncAtUtc = null;
            }
            cal.UpdatedAt = now;

            if (cal.CalendarSource != null)
            {
                if (cal.CalendarSource.SubscriptionType == CalendarSubscriptionType.Schedule &&
                    (feedChanged || cal.CalendarSource.OwnerFamilyMemberId != ownerId ||
                     request.SubscriptionType != CalendarSubscriptionType.Schedule))
                {
                    // A replacement feed or a different child must never inherit saved messages.
                    var sourceId = cal.CalendarSource.Id;
                    db.ScheduleReminderRules.RemoveRange(await db.ScheduleReminderRules
                        .Where(r => r.SourceId == sourceId).ToListAsync(cancellationToken));
                    var reminders = await db.CalendarReminderDeliveries
                        .Where(d => d.ScheduleEvent!.CalendarSourceId == sourceId)
                        .ToListAsync(cancellationToken);
                    db.CalendarReminderDeliveries.RemoveRange(reminders);
                }
                cal.CalendarSource.DisplayName = displayName;
                cal.CalendarSource.SubscriptionType = request.SubscriptionType;
                cal.CalendarSource.OwnershipScope = request.OwnershipScope;
                cal.CalendarSource.OwnerFamilyMemberId = ownerId;
                cal.CalendarSource.ColorKey = normalizedColorKey;
                cal.CalendarSource.DefaultVisibility = request.DefaultVisibility;
                cal.CalendarSource.IsEnabled = request.IsEnabled;
                cal.CalendarSource.ProviderAccountHint = account.AccountHint;
                cal.CalendarSource.SyncStatus = request.IsEnabled
                    ? (cal.LastSuccessfulSyncAt.HasValue ? CalendarSyncStatus.Synced : CalendarSyncStatus.Pending)
                    : CalendarSyncStatus.Disabled;
                cal.CalendarSource.UpdatedAt = now;
            }
        }

        await db.SaveChangesAsync(cancellationToken);
        _notifier.NotifyChanged();

        return await GetByAccountIdAsync(accountId, cancellationToken)
            ?? throw new KeyNotFoundException($"ICS-prenumeration med ID {accountId} hittades inte.");
    }

    public async Task<IcsSubscriptionDto> SetEnabledAsync(
        int accountId,
        bool isEnabled,
        CancellationToken cancellationToken = default)
    {
        await using var db = await _dbFactory.CreateDbContextAsync(cancellationToken);

        var account = await db.ExternalCalendarAccounts
            .Include(a => a.Calendars)
                .ThenInclude(c => c.CalendarSource)
            .FirstOrDefaultAsync(
                a => a.Id == accountId && a.Provider == CalendarSourceProvider.IcsSubscription,
                cancellationToken)
            ?? throw new KeyNotFoundException($"ICS-prenumeration med ID {accountId} hittades inte.");

        var now = _timeProvider.GetUtcNow();
        var cal = account.Calendars.FirstOrDefault();
        if (cal?.CalendarSource != null)
        {
            cal.CalendarSource.IsEnabled = isEnabled;
            cal.CalendarSource.SyncStatus = isEnabled
                ? (cal.LastSuccessfulSyncAt.HasValue ? CalendarSyncStatus.Synced : CalendarSyncStatus.Pending)
                : CalendarSyncStatus.Disabled;
            cal.CalendarSource.UpdatedAt = now;

            cal.NextScheduledSyncAtUtc = isEnabled ? now : null;
            if (isEnabled)
            {
                cal.ConsecutiveFailureCount = 0;
            }
            cal.UpdatedAt = now;
        }

        account.UpdatedAt = now;
        await db.SaveChangesAsync(cancellationToken);
        _notifier.NotifyChanged();

        return await GetByAccountIdAsync(accountId, cancellationToken)
            ?? throw new KeyNotFoundException($"ICS-prenumeration med ID {accountId} hittades inte.");
    }

    public Task<bool> DeleteAsync(int accountId, CancellationToken cancellationToken = default) =>
        _accountService.DisconnectAccountAsync(accountId, cancellationToken);

    public async Task<IcsSyncResultDto> SyncNowAsync(
        int accountId,
        CancellationToken cancellationToken = default)
    {
        var now = _timeProvider.GetUtcNow();
        var rangeStart = now.AddDays(-Math.Max(1, _options.SyncWindowPastDays));
        var rangeEnd = now.AddDays(Math.Max(7, _options.SyncWindowFutureDays));

        var outcome = await _syncService.SyncAccountAsync(accountId, rangeStart, rangeEnd, cancellationToken);

        var refreshed = await GetByAccountIdAsync(accountId, cancellationToken);
        return new IcsSyncResultDto
        {
            Succeeded = outcome.Succeeded,
            AccountId = accountId,
            CalendarSourceId = refreshed?.CalendarSourceId ?? 0,
            NotModified = outcome.NotModified,
            EventsUpserted = outcome.EventsUpserted,
            EventsDeleted = outcome.EventsDeleted,
            SyncedAtUtc = refreshed?.LastSyncedAtUtc,
            NextScheduledSyncAtUtc = refreshed?.NextScheduledSyncAtUtc,
            ErrorCode = outcome.ErrorCode,
            ErrorMessage = outcome.ErrorMessage
        };
    }

    /// <summary>
    /// Synchronizes all enabled ICS subscriptions whose <c>NextScheduledSyncAtUtc</c> is due (or unset),
    /// safely recovering subscriptions left in <c>Syncing</c> state after an application restart.
    /// Respects <see cref="RestoreCoordinator.IsWriteBlocked"/>.
    /// </summary>
    public async Task<int> SyncDueSubscriptionsAsync(CancellationToken cancellationToken = default)
    {
        if (_restoreCoordinator?.IsWriteBlocked == true)
            return 0;

        var now = _timeProvider.GetUtcNow();

        await using var db = await _dbFactory.CreateDbContextAsync(cancellationToken);
        var dueAccountIds = await db.ExternalCalendars
            .AsNoTracking()
            .Include(c => c.ExternalCalendarAccount)
            .Include(c => c.CalendarSource)
            .Where(c =>
                c.ExternalCalendarAccount != null &&
                c.ExternalCalendarAccount.Provider == CalendarSourceProvider.IcsSubscription &&
                c.ExternalCalendarAccount.ConnectionStatus != ExternalAccountConnectionStatus.Disconnected &&
                c.CalendarSource != null &&
                c.CalendarSource.IsEnabled &&
                (c.NextScheduledSyncAtUtc == null || c.NextScheduledSyncAtUtc <= now))
            .Select(c => c.ExternalCalendarAccountId)
            .Distinct()
            .ToListAsync(cancellationToken);

        var syncedCount = 0;
        foreach (var accountId in dueAccountIds)
        {
            if (cancellationToken.IsCancellationRequested || _restoreCoordinator?.IsWriteBlocked == true)
                break;

            try
            {
                var result = await SyncNowAsync(accountId, cancellationToken);
                if (result.Succeeded)
                {
                    syncedCount++;
                }
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                _logger.LogError(
                    "Bakgrundssynkronisering misslyckades för ICS-konto {AccountId} ({ExceptionType}).",
                    accountId, ex.GetType().Name);
            }
        }

        return syncedCount;
    }

    private static IcsSubscriptionDto? MapToDto(
        ExternalCalendarAccount account,
        IReadOnlyDictionary<int, int> eventCounts)
    {
        var cal = account.Calendars.FirstOrDefault();
        var src = cal?.CalendarSource;
        if (cal == null || src == null)
            return null;

        var owner = src.OwnerFamilyMember ?? account.OwnerFamilyMember;
        return new IcsSubscriptionDto
        {
            AccountId = account.Id,
            ExternalCalendarId = cal.Id,
            CalendarSourceId = src.Id,
            DisplayName = src.DisplayName,
            HostHint = account.AccountHint,
            SubscriptionType = src.SubscriptionType,
            OwnershipScope = src.OwnershipScope,
            OwnerFamilyMemberId = src.OwnerFamilyMemberId,
            OwnerName = owner?.Name,
            ColorKey = src.ColorKey,
            EffectiveColorKey = src.ColorKey ?? owner?.ColorKey ?? FamilyMemberColorPalette.DefaultKey,
            DefaultVisibility = src.DefaultVisibility,
            IsEnabled = src.IsEnabled,
            SyncStatus = src.SyncStatus,
            ConnectionStatus = account.ConnectionStatus,
            LastSyncedAtUtc = cal.LastSuccessfulSyncAt ?? src.LastSyncedAtUtc,
            LastSyncAttemptAtUtc = cal.LastSyncAttemptAtUtc,
            NextScheduledSyncAtUtc = cal.NextScheduledSyncAtUtc,
            SyncIntervalMinutes = cal.SyncIntervalMinutes,
            ConsecutiveFailureCount = cal.ConsecutiveFailureCount,
            LastErrorCode = cal.LastSyncErrorCode ?? account.LastErrorCode,
            LastErrorMessage = cal.LastSyncError ?? src.LastSyncError ?? account.LastErrorMessage,
            EventCount = eventCounts.GetValueOrDefault(src.Id)
        };
    }

    private static string ValidateDisplayName(string? displayName)
    {
        var trimmed = (displayName ?? string.Empty).Trim();
        if (string.IsNullOrWhiteSpace(trimmed))
            throw new ArgumentException("Visningsnamn krävs för ICS-prenumerationen.");
        if (trimmed.Length > ExternalCalendarAccount.MaxDisplayNameLength)
            throw new ArgumentException($"Visningsnamnet får vara högst {ExternalCalendarAccount.MaxDisplayNameLength} tecken.");
        return trimmed;
    }

    private static void ValidateSubscriptionType(CalendarSubscriptionType type)
    {
        if (!Enum.IsDefined(type))
            throw new ArgumentOutOfRangeException(nameof(type), "Ogiltig prenumerationstyp.");
    }

    private static void ValidateOwnership(CalendarOwnershipScope scope, int? ownerFamilyMemberId)
    {
        if (!Enum.IsDefined(scope))
            throw new ArgumentOutOfRangeException(nameof(scope), "Ogiltigt ägarskap.");

        if (scope == CalendarOwnershipScope.Household && ownerFamilyMemberId.HasValue)
            throw new ArgumentException("En hushållsprenumeration kan inte ha en enskild familjemedlem som ägare.");

        if (scope == CalendarOwnershipScope.Personal && ownerFamilyMemberId is not > 0)
            throw new ArgumentException("Välj vilken familjemedlem prenumerationen tillhör.");
    }

    private static void ValidateVisibility(CalendarVisibility visibility)
    {
        if (!Enum.IsDefined(visibility))
            throw new ArgumentOutOfRangeException(nameof(visibility), "Ogiltig synlighetsnivå.");
    }

    private static int? ValidateSyncInterval(int? minutes)
    {
        if (!minutes.HasValue)
            return null;

        if (minutes.Value < IcsSyncOptions.AbsoluteMinSyncIntervalMinutes ||
            minutes.Value > IcsSyncOptions.AbsoluteMaxSyncIntervalMinutes)
        {
            throw new ArgumentException(
                $"Synkroniseringsintervall måste vara mellan {IcsSyncOptions.AbsoluteMinSyncIntervalMinutes} och {IcsSyncOptions.AbsoluteMaxSyncIntervalMinutes} minuter.");
        }

        return minutes.Value;
    }
}
