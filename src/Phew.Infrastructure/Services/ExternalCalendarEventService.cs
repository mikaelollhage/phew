using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Phew.Core.Models;
using Phew.Core.Services;
using Phew.Infrastructure.Data;

namespace Phew.Infrastructure.Services;

/// <summary>
/// Manages persistence and idempotent upserts of <see cref="ExternalCalendarEvent"/> records,
/// keeping external events strictly separate from native <see cref="CalendarEvent"/> records.
/// </summary>
public class ExternalCalendarEventService
{
    private readonly IDbContextFactory<AppDbContext> _dbFactory;
    private readonly CalendarNotifier _notifier;
    private readonly ILogger<ExternalCalendarEventService> _logger;
    private readonly TimeProvider _timeProvider;

    public ExternalCalendarEventService(
        IDbContextFactory<AppDbContext> dbFactory,
        CalendarNotifier notifier,
        ILogger<ExternalCalendarEventService> logger,
        TimeProvider? timeProvider = null)
    {
        _dbFactory = dbFactory;
        _notifier = notifier;
        _logger = logger;
        _timeProvider = timeProvider ?? TimeProvider.System;
    }

    /// <summary>
    /// Idempotently creates or updates an <see cref="ExternalCalendarEvent"/> keyed by
    /// (<see cref="ExternalCalendarEventInput.CalendarSourceId"/>, <see cref="ExternalCalendarEventInput.ExternalEventId"/>).
    /// Never modifies native <see cref="CalendarEvent"/> rows.
    /// </summary>
    public async Task<ExternalCalendarEvent> UpsertExternalEventAsync(
        ExternalCalendarEventInput input,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(input);
        ValidateInput(input);

        var participantMemberIds = NormalizeParticipantIds(input.ParticipantMemberIds);
        var now = _timeProvider.GetUtcNow();
        var syncedAt = input.LastSyncedAtUtc ?? now;

        await using var db = await _dbFactory.CreateDbContextAsync(cancellationToken);
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);

        var source = await db.CalendarSources
            .AsNoTracking()
            .FirstOrDefaultAsync(s => s.Id == input.CalendarSourceId, cancellationToken)
            ?? throw new KeyNotFoundException($"Kalenderkälla med ID {input.CalendarSourceId} hittades inte.");

        if (!source.IsExternalProvider)
        {
            throw new ArgumentException(
                "Externa kalenderhändelser kan endast kopplas till en extern kalenderkälla.",
                nameof(input));
        }

        if (input.OwnerFamilyMemberId.HasValue)
        {
            var ownerExists = await db.FamilyMembers
                .AsNoTracking()
                .AnyAsync(m => m.Id == input.OwnerFamilyMemberId.Value, cancellationToken);
            if (!ownerExists)
                throw new ArgumentException($"Familjemedlem med ID {input.OwnerFamilyMemberId.Value} hittades inte.", nameof(input));
        }

        await ValidateParticipantMemberIdsAsync(db, participantMemberIds, cancellationToken);

        var normalizedExternalId = input.ExternalEventId.Trim();
        var entity = await db.ExternalCalendarEvents
            .Include(e => e.Participants)
            .FirstOrDefaultAsync(
                e => e.CalendarSourceId == input.CalendarSourceId &&
                     e.ExternalEventId == normalizedExternalId,
                cancellationToken);

        if (entity == null)
        {
            entity = new ExternalCalendarEvent
            {
                CalendarSourceId = input.CalendarSourceId,
                ExternalEventId = normalizedExternalId,
                CreatedAt = now
            };
            db.ExternalCalendarEvents.Add(entity);
        }

        entity.ExternalSeriesMasterId = TrimOrNull(input.ExternalSeriesMasterId, ExternalCalendarEvent.MaxExternalSeriesMasterIdLength);
        entity.Title = input.Title.Trim();
        entity.Description = TrimOrNull(input.Description, ExternalCalendarEvent.MaxDescriptionLength);
        entity.StartUtc = input.StartUtc;
        entity.EndUtc = input.EndUtc;
        entity.AllDayStartDate = input.IsAllDay
            ? (input.AllDayStartDate ?? DateOnly.FromDateTime(input.StartUtc.UtcDateTime))
            : null;
        entity.AllDayEndDateExclusive = input.IsAllDay
            ? input.AllDayEndDateExclusive
            : null;
        entity.TimeZoneId = string.IsNullOrWhiteSpace(input.TimeZoneId)
            ? ExternalCalendarEvent.DefaultTimeZoneId
            : input.TimeZoneId.Trim();
        entity.IsAllDay = input.IsAllDay;
        entity.Location = TrimOrNull(input.Location, ExternalCalendarEvent.MaxLocationLength);
        entity.IsCancelled = input.IsCancelled;
        entity.IsDeletedAtProvider = input.IsDeletedAtProvider;
        entity.RecurrenceRule = TrimOrNull(input.RecurrenceRule, ExternalCalendarEvent.MaxRecurrenceRuleLength);
        entity.ProviderRecurrenceReference = TrimOrNull(input.ProviderRecurrenceReference, ExternalCalendarEvent.MaxProviderRecurrenceReferenceLength);
        entity.ProviderETag = TrimOrNull(input.ProviderETag, ExternalCalendarEvent.MaxProviderETagLength);
        entity.IsProviderPrivate = input.IsProviderPrivate;
        entity.VisibilityOverride = input.VisibilityOverride;
        entity.OwnerFamilyMemberId = input.OwnerFamilyMemberId;
        entity.LastSyncedAtUtc = syncedAt;
        entity.UpdatedAt = now;

        SyncParticipants(db, entity, participantMemberIds);

        await db.SaveChangesAsync(cancellationToken);
        if (source.SubscriptionType == CalendarSubscriptionType.Schedule)
            await ScheduleReminderService.ReconcileAsync(db, source.Id, now, cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        _notifier.NotifyChanged();
        return entity;
    }

    public async Task<List<ExternalCalendarEvent>> GetBySourceAsync(
        int calendarSourceId,
        bool includeCancelledOrDeleted = false,
        CancellationToken cancellationToken = default)
    {
        await using var db = await _dbFactory.CreateDbContextAsync(cancellationToken);

        IQueryable<ExternalCalendarEvent> query = db.ExternalCalendarEvents
            .AsNoTracking()
            .AsSplitQuery()
            .Include(e => e.CalendarSource)
                .ThenInclude(s => s!.OwnerFamilyMember)
            .Include(e => e.OwnerFamilyMember)
            .Include(e => e.Participants)
                .ThenInclude(p => p.FamilyMember)
            .Where(e => e.CalendarSourceId == calendarSourceId);

        if (!includeCancelledOrDeleted)
        {
            query = query.Where(e => !e.IsCancelled && !e.IsDeletedAtProvider);
        }

        return await query
            .OrderBy(e => e.StartUtc)
            .ThenBy(e => e.Id)
            .ToListAsync(cancellationToken);
    }

    public async Task<List<ExternalCalendarEvent>> GetInRangeAsync(
        DateOnly rangeStart,
        DateOnly rangeEnd,
        bool includeDisabledSources = false,
        bool includeCancelledOrDeleted = false,
        CalendarSubscriptionType? subscriptionType = null,
        CancellationToken cancellationToken = default)
    {
        if (rangeEnd < rangeStart)
            throw new ArgumentException("Slutdatum måste vara samma som eller senare än startdatum.", nameof(rangeEnd));

        // Expand UTC query bounds by +/- 1 day to safely include events across all time zones before local-date projection.
        var utcStartBound = new DateTimeOffset(rangeStart.AddDays(-1).ToDateTime(TimeOnly.MinValue), TimeSpan.Zero);
        var utcEndBound = new DateTimeOffset(rangeEnd.AddDays(2).ToDateTime(TimeOnly.MinValue), TimeSpan.Zero);

        await using var db = await _dbFactory.CreateDbContextAsync(cancellationToken);

        IQueryable<ExternalCalendarEvent> query = db.ExternalCalendarEvents
            .AsNoTracking()
            .AsSplitQuery()
            .Include(e => e.CalendarSource)
                .ThenInclude(s => s!.OwnerFamilyMember)
            .Include(e => e.OwnerFamilyMember)
            .Include(e => e.Participants)
                .ThenInclude(p => p.FamilyMember)
            .Where(e =>
                (e.IsAllDay && e.AllDayStartDate != null &&
                 e.AllDayStartDate <= rangeEnd &&
                 (e.AllDayEndDateExclusive == null ? e.AllDayStartDate >= rangeStart : e.AllDayEndDateExclusive > rangeStart)) ||
                (!e.IsAllDay && e.StartUtc < utcEndBound && e.EndUtc >= utcStartBound));

        if (!includeDisabledSources)
        {
            query = query.Where(e => e.CalendarSource != null && e.CalendarSource.IsEnabled);
        }

        if (subscriptionType.HasValue)
        {
            var targetType = subscriptionType.Value;
            query = query.Where(e => e.CalendarSource != null && e.CalendarSource.SubscriptionType == targetType);
        }

        if (!includeCancelledOrDeleted)
        {
            query = query.Where(e => !e.IsCancelled && !e.IsDeletedAtProvider);
        }

        return await query
            .OrderBy(e => e.StartUtc)
            .ThenBy(e => e.Id)
            .ToListAsync(cancellationToken);
    }

    /// <summary>
    /// Atomically reconciles a full feed snapshot (such as an ICS/iCalendar feed) for a single external
    /// <see cref="CalendarSource"/> inside one transaction: upserts all events in the snapshot without
    /// creating duplicates and marks any previously imported active events absent from the snapshot
    /// as deleted at the provider.
    /// </summary>
    public async Task<(int Upserted, int Deleted)> ReconcileFullSnapshotAsync(
        int calendarSourceId,
        IReadOnlyList<ExternalCalendarEventInput> snapshotEvents,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(snapshotEvents);
        if (calendarSourceId <= 0)
            throw new ArgumentException("Ogiltigt kalenderkälle-ID.", nameof(calendarSourceId));

        foreach (var ev in snapshotEvents)
        {
            ev.CalendarSourceId = calendarSourceId;
            ValidateInput(ev);
        }

        var now = _timeProvider.GetUtcNow();

        await using var db = await _dbFactory.CreateDbContextAsync(cancellationToken);
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);

        var source = await db.CalendarSources
            .AsNoTracking()
            .FirstOrDefaultAsync(s => s.Id == calendarSourceId, cancellationToken)
            ?? throw new KeyNotFoundException($"Kalenderkälla med ID {calendarSourceId} hittades inte.");

        if (!source.IsExternalProvider)
        {
            throw new ArgumentException(
                "Externa kalenderhändelser kan endast kopplas till en extern kalenderkälla.",
                nameof(calendarSourceId));
        }

        var existingEvents = await db.ExternalCalendarEvents
            .Include(e => e.Participants)
            .Where(e => e.CalendarSourceId == calendarSourceId)
            .ToListAsync(cancellationToken);

        var existingByExternalId = existingEvents.ToDictionary(e => e.ExternalEventId, StringComparer.Ordinal);
        var seenExternalIds = new HashSet<string>(StringComparer.Ordinal);
        var upserted = 0;

        // Pre-validate all referenced family member IDs in a single query
        var allReferencedMemberIds = snapshotEvents
            .SelectMany(e => (e.ParticipantMemberIds ?? []).Concat(e.OwnerFamilyMemberId.HasValue ? [e.OwnerFamilyMemberId.Value] : []))
            .Where(id => id > 0)
            .Distinct()
            .ToList();

        var validMemberIds = allReferencedMemberIds.Count > 0
            ? (await db.FamilyMembers.AsNoTracking()
                .Where(m => allReferencedMemberIds.Contains(m.Id))
                .Select(m => m.Id)
                .ToListAsync(cancellationToken)).ToHashSet()
            : new HashSet<int>();

        foreach (var input in snapshotEvents)
        {
            var normalizedExternalId = input.ExternalEventId.Trim();
            if (!seenExternalIds.Add(normalizedExternalId))
                continue;

            var participantMemberIds = NormalizeParticipantIds(input.ParticipantMemberIds)
                .Where(validMemberIds.Contains)
                .ToList();

            var ownerMemberId = input.OwnerFamilyMemberId.HasValue && validMemberIds.Contains(input.OwnerFamilyMemberId.Value)
                ? input.OwnerFamilyMemberId
                : null;

            if (!existingByExternalId.TryGetValue(normalizedExternalId, out var entity))
            {
                entity = new ExternalCalendarEvent
                {
                    CalendarSourceId = calendarSourceId,
                    ExternalEventId = normalizedExternalId,
                    CreatedAt = now
                };
                db.ExternalCalendarEvents.Add(entity);
                existingByExternalId[normalizedExternalId] = entity;
            }

            var syncedAt = input.LastSyncedAtUtc ?? now;
            entity.ExternalSeriesMasterId = TrimOrNull(input.ExternalSeriesMasterId, ExternalCalendarEvent.MaxExternalSeriesMasterIdLength);
            entity.Title = input.Title.Trim();
            entity.Description = TrimOrNull(input.Description, ExternalCalendarEvent.MaxDescriptionLength);
            entity.StartUtc = input.StartUtc;
            entity.EndUtc = input.EndUtc;
            entity.AllDayStartDate = input.IsAllDay
                ? (input.AllDayStartDate ?? DateOnly.FromDateTime(input.StartUtc.UtcDateTime))
                : null;
            entity.AllDayEndDateExclusive = input.IsAllDay
                ? input.AllDayEndDateExclusive
                : null;
            entity.TimeZoneId = string.IsNullOrWhiteSpace(input.TimeZoneId)
                ? ExternalCalendarEvent.DefaultTimeZoneId
                : input.TimeZoneId.Trim();
            entity.IsAllDay = input.IsAllDay;
            entity.Location = TrimOrNull(input.Location, ExternalCalendarEvent.MaxLocationLength);
            entity.IsCancelled = input.IsCancelled;
            entity.IsDeletedAtProvider = input.IsDeletedAtProvider;
            entity.RecurrenceRule = TrimOrNull(input.RecurrenceRule, ExternalCalendarEvent.MaxRecurrenceRuleLength);
            entity.ProviderRecurrenceReference = TrimOrNull(input.ProviderRecurrenceReference, ExternalCalendarEvent.MaxProviderRecurrenceReferenceLength);
            entity.ProviderETag = TrimOrNull(input.ProviderETag, ExternalCalendarEvent.MaxProviderETagLength);
            entity.IsProviderPrivate = input.IsProviderPrivate;
            entity.VisibilityOverride = input.VisibilityOverride;
            entity.OwnerFamilyMemberId = ownerMemberId;
            entity.LastSyncedAtUtc = syncedAt;
            entity.UpdatedAt = now;

            SyncParticipants(db, entity, participantMemberIds);
            upserted++;
        }

        var deleted = 0;
        foreach (var existing in existingEvents)
        {
            if (!seenExternalIds.Contains(existing.ExternalEventId) && !existing.IsDeletedAtProvider)
            {
                existing.IsDeletedAtProvider = true;
                existing.IsCancelled = true;
                existing.LastSyncedAtUtc = now;
                existing.UpdatedAt = now;
                deleted++;
            }
        }

        await db.SaveChangesAsync(cancellationToken);
        if (source.SubscriptionType == CalendarSubscriptionType.Schedule)
            await ScheduleReminderService.ReconcileAsync(db, source.Id, now, cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        _notifier.NotifyChanged();
        return (upserted, deleted);
    }

    public async Task<bool> MarkDeletedAtProviderAsync(
        int calendarSourceId,
        string externalEventId,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(externalEventId))
            return false;

        var normalizedId = externalEventId.Trim();
        await using var db = await _dbFactory.CreateDbContextAsync(cancellationToken);

        var entity = await db.ExternalCalendarEvents
            .FirstOrDefaultAsync(
                e => e.CalendarSourceId == calendarSourceId && e.ExternalEventId == normalizedId,
                cancellationToken);

        if (entity == null)
            return false;

        var now = _timeProvider.GetUtcNow();
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        entity.IsDeletedAtProvider = true;
        entity.IsCancelled = true;
        entity.LastSyncedAtUtc = now;
        entity.UpdatedAt = now;

        await db.SaveChangesAsync(cancellationToken);
        await ScheduleReminderService.ReconcileAsync(db, calendarSourceId, now, cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        _notifier.NotifyChanged();
        return true;
    }

    public async Task<bool> DeleteExternalEventAsync(
        int externalEventId,
        CancellationToken cancellationToken = default)
    {
        await using var db = await _dbFactory.CreateDbContextAsync(cancellationToken);

        var entity = await db.ExternalCalendarEvents
            .FirstOrDefaultAsync(e => e.Id == externalEventId, cancellationToken);

        if (entity == null)
            return false;

        db.ExternalCalendarEvents.Remove(entity);
        await db.SaveChangesAsync(cancellationToken);

        _notifier.NotifyChanged();
        _logger.LogInformation("Raderade extern kalenderhändelse {ExternalEventId}", externalEventId);
        return true;
    }

    private static void ValidateInput(ExternalCalendarEventInput input)
    {
        if (input.CalendarSourceId <= 0)
            throw new ArgumentException("Ogiltigt kalenderkälle-ID.", nameof(input));

        if (string.IsNullOrWhiteSpace(input.ExternalEventId))
            throw new ArgumentException("Externt händelse-ID krävs.", nameof(input));

        if (input.ExternalEventId.Trim().Length > ExternalCalendarEvent.MaxExternalEventIdLength)
            throw new ArgumentException($"Externt händelse-ID får vara högst {ExternalCalendarEvent.MaxExternalEventIdLength} tecken.", nameof(input));

        if (string.IsNullOrWhiteSpace(input.Title))
            throw new ArgumentException("Titel krävs för extern kalenderhändelse.", nameof(input));

        if (input.Title.Trim().Length > ExternalCalendarEvent.MaxTitleLength)
            throw new ArgumentException($"Titeln får vara högst {ExternalCalendarEvent.MaxTitleLength} tecken.", nameof(input));

        if (input.EndUtc < input.StartUtc)
            throw new ArgumentException("Sluttid kan inte vara före starttid.", nameof(input));

        if (input.VisibilityOverride.HasValue && !Enum.IsDefined(input.VisibilityOverride.Value))
            throw new ArgumentOutOfRangeException(nameof(input), "Ogiltig synlighetsnivå.");
    }

    private static IReadOnlyList<int> NormalizeParticipantIds(IReadOnlyList<int>? participantIds)
    {
        if (participantIds == null || participantIds.Count == 0)
            return [];

        return participantIds.Distinct().ToList();
    }

    private static async Task ValidateParticipantMemberIdsAsync(
        AppDbContext db,
        IReadOnlyList<int> memberIds,
        CancellationToken cancellationToken)
    {
        if (memberIds.Count == 0)
            return;

        if (memberIds.Any(id => id <= 0))
            throw new ArgumentException("Ogiltigt familjemedlems-ID angavs.", nameof(memberIds));

        var existingIds = await db.FamilyMembers
            .AsNoTracking()
            .Where(m => memberIds.Contains(m.Id))
            .Select(m => m.Id)
            .ToListAsync(cancellationToken);

        if (existingIds.Count != memberIds.Count)
            throw new ArgumentException("En eller flera valda familjemedlemmar hittades inte.", nameof(memberIds));
    }

    private static void SyncParticipants(
        AppDbContext db,
        ExternalCalendarEvent entity,
        IReadOnlyList<int> targetMemberIds)
    {
        var targetSet = targetMemberIds.ToHashSet();
        var toRemove = entity.Participants
            .Where(p => !targetSet.Contains(p.FamilyMemberId))
            .ToList();

        if (toRemove.Count > 0)
        {
            db.ExternalCalendarEventParticipants.RemoveRange(toRemove);
            foreach (var r in toRemove)
            {
                entity.Participants.Remove(r);
            }
        }

        var existingSet = entity.Participants.Select(p => p.FamilyMemberId).ToHashSet();
        foreach (var memberId in targetMemberIds)
        {
            if (!existingSet.Contains(memberId))
            {
                entity.Participants.Add(new ExternalCalendarEventParticipant
                {
                    ExternalCalendarEvent = entity,
                    FamilyMemberId = memberId
                });
            }
        }
    }

    private static string? TrimOrNull(string? value, int maxLength)
    {
        if (string.IsNullOrWhiteSpace(value))
            return null;

        var trimmed = value.Trim();
        return trimmed.Length > maxLength ? trimmed[..maxLength] : trimmed;
    }
}
