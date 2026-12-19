using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Phew.Core.Models;
using Phew.Core.Services;
using Phew.Infrastructure.Data;

namespace Phew.Infrastructure.Services;

public class CalendarService
{
    private const int MaxQueryRangeDays = 366;

    private readonly IDbContextFactory<AppDbContext> _dbFactory;
    private readonly CalendarNotifier _notifier;
    private readonly ILogger<CalendarService> _logger;
    private readonly TimeProvider _timeProvider;

    public CalendarService(
        IDbContextFactory<AppDbContext> dbFactory,
        CalendarNotifier notifier,
        ILogger<CalendarService> logger,
        TimeProvider? timeProvider = null)
    {
        _dbFactory = dbFactory;
        _notifier = notifier;
        _logger = logger;
        _timeProvider = timeProvider ?? TimeProvider.System;
    }

    public CalendarNotifier Notifier => _notifier;

    public Task<IReadOnlyList<CalendarOccurrenceDto>> GetWeekOccurrencesAsync(
        DateOnly dateInWeek,
        CancellationToken cancellationToken = default)
    {
        var week = CalendarWeek.FromDate(dateInWeek);
        return GetOccurrencesAsync(week.WeekStartDate, week.WeekEndDate, cancellationToken);
    }

    public async Task<IReadOnlyList<CalendarOccurrenceDto>> GetOccurrencesAsync(
        DateOnly rangeStart,
        DateOnly rangeEnd,
        CancellationToken cancellationToken = default)
    {
        if (rangeEnd < rangeStart)
            throw new ArgumentException("Slutdatum måste vara samma som eller senare än startdatum.", nameof(rangeEnd));

        if (rangeEnd.DayNumber - rangeStart.DayNumber > MaxQueryRangeDays)
            throw new ArgumentOutOfRangeException(nameof(rangeEnd), $"Datumintervallet får inte överstiga {MaxQueryRangeDays} dagar.");

        await using var db = await _dbFactory.CreateDbContextAsync(cancellationToken);

        var events = await db.CalendarEvents
            .AsNoTracking()
            .AsSplitQuery()
            .Include(e => e.Participants)
                .ThenInclude(p => p.FamilyMember)
            .Include(e => e.Exceptions)
                .ThenInclude(ex => ex.Participants)
                    .ThenInclude(p => p.FamilyMember)
            .Where(e =>
                (e.StartDate <= rangeEnd && (e.RecurrenceEndDate == null || e.RecurrenceEndDate >= rangeStart)) ||
                e.Exceptions.Any(ex =>
                    !ex.IsCancelled &&
                    ex.OverrideDate != null &&
                    ex.OverrideDate >= rangeStart &&
                    ex.OverrideDate <= rangeEnd))
            .ToListAsync(cancellationToken);

        return CalendarRecurrenceExpander.Expand(events, rangeStart, rangeEnd);
    }

    public async Task<CalendarEvent?> GetEventByIdAsync(
        int eventId,
        CancellationToken cancellationToken = default)
    {
        await using var db = await _dbFactory.CreateDbContextAsync(cancellationToken);
        return await db.CalendarEvents
            .AsNoTracking()
            .AsSplitQuery()
            .Include(e => e.Participants)
                .ThenInclude(p => p.FamilyMember)
            .Include(e => e.Exceptions.OrderBy(ex => ex.OriginalDate))
                .ThenInclude(ex => ex.Participants)
                    .ThenInclude(p => p.FamilyMember)
            .FirstOrDefaultAsync(e => e.Id == eventId, cancellationToken);
    }

    public async Task<List<string>> GetKnownFamilyMembersAsync(CancellationToken cancellationToken = default)
    {
        await using var db = await _dbFactory.CreateDbContextAsync(cancellationToken);

        var eventCsvs = await db.CalendarEvents
            .AsNoTracking()
            .Where(e => e.FamilyMembersCsv != null && e.FamilyMembersCsv != "")
            .Select(e => e.FamilyMembersCsv!)
            .ToListAsync(cancellationToken);

        var exceptionCsvs = await db.CalendarEventExceptions
            .AsNoTracking()
            .Where(ex => !ex.IsCancelled && ex.OverrideFamilyMembersCsv != null && ex.OverrideFamilyMembersCsv != "")
            .Select(ex => ex.OverrideFamilyMembersCsv!)
            .ToListAsync(cancellationToken);

        return CalendarFamilyMemberHelper
            .Normalize(eventCsvs.Concat(exceptionCsvs))
            .OrderBy(name => name, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    public async Task<CalendarEvent> CreateEventAsync(
        CalendarEventInput input,
        CancellationToken cancellationToken = default,
        string? clientOperationId = null)
    {
        ArgumentNullException.ThrowIfNull(input);
        var normalized = ValidateAndNormalizeEventInput(input);
        var participantMemberIds = NormalizeParticipantIds(input.ParticipantMemberIds);
        var normalizedOpId = string.IsNullOrWhiteSpace(clientOperationId)
            ? null
            : (clientOperationId.Trim().Length > OfflineMutationReceipt.MaxOperationIdLength
                ? clientOperationId.Trim()[..OfflineMutationReceipt.MaxOperationIdLength]
                : clientOperationId.Trim());

        var now = _timeProvider.GetUtcNow();
        var entity = new CalendarEvent
        {
            Title = normalized.Title,
            StartDate = input.StartDate,
            IsAllDay = input.IsAllDay,
            StartTime = input.IsAllDay ? null : input.StartTime,
            EndTime = input.IsAllDay ? null : input.EndTime,
            Location = normalized.Location,
            Notes = normalized.Notes,
            FamilyMembersCsv = participantMemberIds.Count == 0 ? normalized.FamilyMembersCsv : null,
            ReminderMinutesBefore = input.ReminderMinutesBefore,
            RecurrenceIntervalWeeks = input.RecurrenceIntervalWeeks,
            RecurrenceDaysOfWeekMask = (int)input.RecurrenceDaysOfWeekMask,
            RecurrenceEndDate = input.RecurrenceIntervalWeeks > 0 ? input.RecurrenceEndDate : null,
            CalendarSourceId = input.CalendarSourceId,
            OwnerFamilyMemberId = input.OwnerFamilyMemberId,
            Visibility = input.Visibility,
            CreatedAt = now,
            UpdatedAt = now
        };

        await using var db = await _dbFactory.CreateDbContextAsync(cancellationToken);
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);

        if (normalizedOpId != null)
        {
            var existingReceipt = await db.OfflineMutationReceipts
                .AsNoTracking()
                .FirstOrDefaultAsync(r => r.Module == "calendar" && r.OperationId == normalizedOpId, cancellationToken);

            if (existingReceipt != null)
            {
                var existingEvent = await db.CalendarEvents
                    .AsNoTracking()
                    .Include(e => e.Participants)
                    .FirstOrDefaultAsync(e => e.Id == existingReceipt.EntityId, cancellationToken);
                await transaction.CommitAsync(cancellationToken);
                return existingEvent ?? new CalendarEvent
                {
                    Id = existingReceipt.EntityId,
                    Title = normalized.Title,
                    StartDate = input.StartDate,
                    IsAllDay = input.IsAllDay,
                    CreatedAt = existingReceipt.CreatedAt,
                    UpdatedAt = existingReceipt.CreatedAt
                };
            }
        }

        await ValidateParticipantMemberIdsAsync(db, participantMemberIds, cancellationToken);
        await ValidateOwnershipAndSourceAsync(db, input.OwnerFamilyMemberId, input.CalendarSourceId, cancellationToken);
        foreach (var memberId in participantMemberIds)
        {
            entity.Participants.Add(new CalendarEventParticipant
            {
                FamilyMemberId = memberId
            });
        }

        db.CalendarEvents.Add(entity);

        await db.SaveChangesAsync(cancellationToken);

        if (normalizedOpId != null)
        {
            db.OfflineMutationReceipts.Add(new OfflineMutationReceipt
            {
                Module = "calendar",
                OperationId = normalizedOpId,
                EntityId = entity.Id,
                RestoreGeneration = 0,
                CreatedAt = now
            });
            await db.SaveChangesAsync(cancellationToken);
        }

        await transaction.CommitAsync(cancellationToken);

        _notifier.NotifyChanged();
        _logger.LogInformation("Skapade kalenderhändelse {EventId} ('{Title}')", entity.Id, entity.Title);
        return entity;
    }

    public async Task<CalendarEvent> UpdateEventAsync(
        int eventId,
        CalendarEventInput input,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(input);
        var normalized = ValidateAndNormalizeEventInput(input);
        var participantMemberIds = NormalizeParticipantIds(input.ParticipantMemberIds);

        await using var db = await _dbFactory.CreateDbContextAsync(cancellationToken);
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);

        await ValidateParticipantMemberIdsAsync(db, participantMemberIds, cancellationToken);
        await ValidateOwnershipAndSourceAsync(db, input.OwnerFamilyMemberId, input.CalendarSourceId, cancellationToken);

        var entity = await db.CalendarEvents
            .AsSplitQuery()
            .Include(e => e.Participants)
            .Include(e => e.Exceptions)
                .ThenInclude(ex => ex.Participants)
            .FirstOrDefaultAsync(e => e.Id == eventId, cancellationToken)
            ?? throw new KeyNotFoundException($"Kalenderhändelse med ID {eventId} hittades inte.");

        var now = _timeProvider.GetUtcNow();
        entity.Title = normalized.Title;
        entity.StartDate = input.StartDate;
        entity.IsAllDay = input.IsAllDay;
        entity.StartTime = input.IsAllDay ? null : input.StartTime;
        entity.EndTime = input.IsAllDay ? null : input.EndTime;
        entity.Location = normalized.Location;
        entity.Notes = normalized.Notes;
        entity.FamilyMembersCsv = participantMemberIds.Count == 0 ? normalized.FamilyMembersCsv : null;
        entity.ReminderMinutesBefore = input.ReminderMinutesBefore;
        entity.RecurrenceIntervalWeeks = input.RecurrenceIntervalWeeks;
        entity.RecurrenceDaysOfWeekMask = (int)input.RecurrenceDaysOfWeekMask;
        entity.RecurrenceEndDate = input.RecurrenceIntervalWeeks > 0 ? input.RecurrenceEndDate : null;
        entity.CalendarSourceId = input.CalendarSourceId;
        entity.OwnerFamilyMemberId = input.OwnerFamilyMemberId;
        entity.Visibility = input.Visibility;
        entity.UpdatedAt = now;

        SyncEventParticipants(db, entity, participantMemberIds);

        // Remove exceptions whose OriginalDate is no longer a valid occurrence of the updated series.
        if (entity.Exceptions.Count > 0)
        {
            var orphanedExceptions = entity.RecurrenceIntervalWeeks == 0
                ? entity.Exceptions.ToList()
                : entity.Exceptions.Where(ex => !CalendarRecurrenceExpander.IsValidRecurrenceDate(entity, ex.OriginalDate)).ToList();

            if (orphanedExceptions.Count > 0)
            {
                db.CalendarEventExceptions.RemoveRange(orphanedExceptions);
                foreach (var orphaned in orphanedExceptions)
                {
                    entity.Exceptions.Remove(orphaned);
                }
            }
        }

        await CancelStaleDeliveriesForEventAsync(db, entity, now, cancellationToken);

        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        _notifier.NotifyChanged();
        _logger.LogInformation("Uppdaterade kalenderhändelse {EventId} ('{Title}')", entity.Id, entity.Title);
        return entity;
    }

    public async Task<bool> DeleteEventAsync(
        int eventId,
        CancellationToken cancellationToken = default)
    {
        await using var db = await _dbFactory.CreateDbContextAsync(cancellationToken);
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);

        var entity = await db.CalendarEvents
            .FirstOrDefaultAsync(e => e.Id == eventId, cancellationToken);

        if (entity == null)
            return false;

        var relatedDeliveries = await db.CalendarReminderDeliveries
            .Where(d => d.CalendarEventId == eventId)
            .ToListAsync(cancellationToken);
        if (relatedDeliveries.Count > 0)
        {
            db.CalendarReminderDeliveries.RemoveRange(relatedDeliveries);
        }

        db.CalendarEvents.Remove(entity);

        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        _notifier.NotifyChanged();
        _logger.LogInformation("Raderade kalenderhändelse {EventId} ('{Title}')", entity.Id, entity.Title);
        return true;
    }

    public async Task<CalendarEventException> UpdateSingleOccurrenceAsync(
        int eventId,
        DateOnly originalDate,
        CalendarOccurrenceOverrideInput input,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(input);
        var normalized = ValidateAndNormalizeCommonFields(
            input.Title,
            input.IsAllDay,
            input.StartTime,
            input.EndTime,
            input.Location,
            input.Notes,
            input.FamilyMembers,
            input.ReminderMinutesBefore);
        var participantMemberIds = NormalizeParticipantIds(input.ParticipantMemberIds);

        await using var db = await _dbFactory.CreateDbContextAsync(cancellationToken);
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);

        await ValidateParticipantMemberIdsAsync(db, participantMemberIds, cancellationToken);

        var ev = await db.CalendarEvents
            .AsSplitQuery()
            .Include(e => e.Exceptions)
                .ThenInclude(ex => ex.Participants)
            .FirstOrDefaultAsync(e => e.Id == eventId, cancellationToken)
            ?? throw new KeyNotFoundException($"Kalenderhändelse med ID {eventId} hittades inte.");

        if (ev.RecurrenceIntervalWeeks <= 0)
            throw new InvalidOperationException("Undantag för enskilda tillfällen kan endast skapas för återkommande händelser.");

        if (!CalendarRecurrenceExpander.IsValidRecurrenceDate(ev, originalDate))
            throw new ArgumentException($"Datumet {originalDate:yyyy-MM-dd} ingår inte i den återkommande serien.", nameof(originalDate));

        var now = _timeProvider.GetUtcNow();
        var exception = ev.Exceptions.FirstOrDefault(ex => ex.OriginalDate == originalDate);
        if (exception == null)
        {
            exception = new CalendarEventException
            {
                CalendarEventId = ev.Id,
                OriginalDate = originalDate,
                CreatedAt = now
            };
            ev.Exceptions.Add(exception);
            db.CalendarEventExceptions.Add(exception);
        }

        var preserveLegacyCsv = participantMemberIds.Count == 0 && !string.IsNullOrEmpty(normalized.FamilyMembersCsv);

        exception.IsCancelled = false;
        exception.OverrideDate = input.Date != originalDate ? input.Date : null;
        exception.OverrideTitle = normalized.Title;
        exception.OverrideIsAllDay = input.IsAllDay;
        exception.OverrideStartTime = input.IsAllDay ? null : input.StartTime;
        exception.OverrideEndTime = input.IsAllDay ? null : input.EndTime;
        exception.OverrideLocation = normalized.Location ?? string.Empty;
        exception.OverrideNotes = normalized.Notes ?? string.Empty;
        exception.OverrideFamilyMembersCsv = preserveLegacyCsv ? normalized.FamilyMembersCsv : null;
        exception.OverrideParticipants = !preserveLegacyCsv;
        exception.OverrideReminderMinutesBefore = input.ReminderMinutesBefore;
        exception.OverrideReminderCleared = !input.ReminderMinutesBefore.HasValue;
        exception.UpdatedAt = now;

        SyncExceptionParticipants(db, exception, participantMemberIds);

        await CancelStaleDeliveriesForOccurrenceAsync(
            db,
            eventId,
            originalDate,
            input.Date,
            input.IsAllDay,
            input.StartTime,
            input.ReminderMinutesBefore,
            now,
            cancellationToken);

        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        _notifier.NotifyChanged();
        _logger.LogInformation("Uppdaterade enskilt tillfälle {OriginalDate} för kalenderhändelse {EventId}", originalDate, eventId);
        return exception;
    }

    public async Task<CalendarEventException> DeleteSingleOccurrenceAsync(
        int eventId,
        DateOnly originalDate,
        CancellationToken cancellationToken = default)
    {
        await using var db = await _dbFactory.CreateDbContextAsync(cancellationToken);
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);

        var ev = await db.CalendarEvents
            .AsSplitQuery()
            .Include(e => e.Exceptions)
                .ThenInclude(ex => ex.Participants)
            .FirstOrDefaultAsync(e => e.Id == eventId, cancellationToken)
            ?? throw new KeyNotFoundException($"Kalenderhändelse med ID {eventId} hittades inte.");

        if (ev.RecurrenceIntervalWeeks <= 0)
            throw new InvalidOperationException("Enskilt tillfälle kan endast raderas på återkommande händelser. Använd DeleteEventAsync för engångshändelser.");

        if (!CalendarRecurrenceExpander.IsValidRecurrenceDate(ev, originalDate))
            throw new ArgumentException($"Datumet {originalDate:yyyy-MM-dd} ingår inte i den återkommande serien.", nameof(originalDate));

        var now = _timeProvider.GetUtcNow();
        var exception = ev.Exceptions.FirstOrDefault(ex => ex.OriginalDate == originalDate);
        if (exception == null)
        {
            exception = new CalendarEventException
            {
                CalendarEventId = ev.Id,
                OriginalDate = originalDate,
                CreatedAt = now
            };
            ev.Exceptions.Add(exception);
            db.CalendarEventExceptions.Add(exception);
        }

        exception.IsCancelled = true;
        exception.OverrideDate = null;
        exception.OverrideTitle = null;
        exception.OverrideIsAllDay = null;
        exception.OverrideStartTime = null;
        exception.OverrideEndTime = null;
        exception.OverrideLocation = null;
        exception.OverrideNotes = null;
        exception.OverrideFamilyMembersCsv = null;
        exception.OverrideParticipants = false;
        exception.OverrideReminderMinutesBefore = null;
        exception.OverrideReminderCleared = false;
        exception.UpdatedAt = now;

        if (exception.Participants.Count > 0)
        {
            db.CalendarEventExceptionParticipants.RemoveRange(exception.Participants);
            exception.Participants.Clear();
        }

        await CancelPendingDeliveriesForOccurrenceAsync(db, eventId, originalDate, now, cancellationToken);

        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        _notifier.NotifyChanged();
        _logger.LogInformation("Raderade enskilt tillfälle {OriginalDate} för kalenderhändelse {EventId}", originalDate, eventId);
        return exception;
    }

    private static async Task CancelStaleDeliveriesForEventAsync(
        AppDbContext db,
        CalendarEvent updatedEvent,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        var activeDeliveries = await db.CalendarReminderDeliveries
            .Where(d => d.CalendarEventId == updatedEvent.Id &&
                        (d.Status == CalendarReminderDeliveryStatus.Pending ||
                         d.Status == CalendarReminderDeliveryStatus.InProgress))
            .ToListAsync(cancellationToken);

        if (activeDeliveries.Count == 0)
            return;

        var swedishTz = SwedishLocalDateProvider.GetSwedishTimeZone();
        foreach (var delivery in activeDeliveries)
        {
            var expanded = CalendarRecurrenceExpander.ExpandEvent(
                updatedEvent,
                delivery.OccurrenceDisplayDate,
                delivery.OccurrenceDisplayDate);

            var matching = expanded.FirstOrDefault(o =>
                o.OriginalDate == delivery.OccurrenceOriginalDate &&
                o.Date == delivery.OccurrenceDisplayDate);

            var stillValid = false;
            if (matching != null && matching.ReminderMinutesBefore.HasValue)
            {
                var localReminder = CalendarReminderOptions.GetReminderLocalDateTime(
                    matching.Date,
                    matching.IsAllDay,
                    matching.StartTime,
                    matching.ReminderMinutesBefore);

                if (localReminder.HasValue)
                {
                    var expectedUtc = SwedishLocalDateProvider.ConvertSwedishLocalToUtc(localReminder.Value, swedishTz);
                    stillValid = expectedUtc == delivery.ScheduledTriggerUtc;
                }
            }

            if (!stillValid)
            {
                delivery.Status = CalendarReminderDeliveryStatus.Cancelled;
                delivery.LeaseToken = null;
                delivery.LockedUntilUtc = null;
                delivery.UpdatedAt = now;
            }
        }
    }

    private static async Task CancelStaleDeliveriesForOccurrenceAsync(
        AppDbContext db,
        int eventId,
        DateOnly originalDate,
        DateOnly newDisplayDate,
        bool isAllDay,
        TimeOnly? startTime,
        int? reminderMinutesBefore,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        var activeDeliveries = await db.CalendarReminderDeliveries
            .Where(d => d.CalendarEventId == eventId &&
                        d.OccurrenceOriginalDate == originalDate &&
                        (d.Status == CalendarReminderDeliveryStatus.Pending ||
                         d.Status == CalendarReminderDeliveryStatus.InProgress))
            .ToListAsync(cancellationToken);

        if (activeDeliveries.Count == 0)
            return;

        DateTimeOffset? newTriggerUtc = null;
        if (reminderMinutesBefore.HasValue)
        {
            var localReminder = CalendarReminderOptions.GetReminderLocalDateTime(
                newDisplayDate,
                isAllDay,
                isAllDay ? null : startTime,
                reminderMinutesBefore);

            if (localReminder.HasValue)
            {
                newTriggerUtc = SwedishLocalDateProvider.ConvertSwedishLocalToUtc(
                    localReminder.Value,
                    SwedishLocalDateProvider.GetSwedishTimeZone());
            }
        }

        foreach (var delivery in activeDeliveries)
        {
            var stillValid = newTriggerUtc.HasValue &&
                             delivery.OccurrenceDisplayDate == newDisplayDate &&
                             delivery.ScheduledTriggerUtc == newTriggerUtc.Value;

            if (!stillValid)
            {
                delivery.Status = CalendarReminderDeliveryStatus.Cancelled;
                delivery.LeaseToken = null;
                delivery.LockedUntilUtc = null;
                delivery.UpdatedAt = now;
            }
        }
    }

    private static async Task CancelPendingDeliveriesForOccurrenceAsync(
        AppDbContext db,
        int eventId,
        DateOnly originalDate,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        var activeDeliveries = await db.CalendarReminderDeliveries
            .Where(d => d.CalendarEventId == eventId &&
                        d.OccurrenceOriginalDate == originalDate &&
                        (d.Status == CalendarReminderDeliveryStatus.Pending ||
                         d.Status == CalendarReminderDeliveryStatus.InProgress))
            .ToListAsync(cancellationToken);

        foreach (var delivery in activeDeliveries)
        {
            delivery.Status = CalendarReminderDeliveryStatus.Cancelled;
            delivery.LeaseToken = null;
            delivery.LockedUntilUtc = null;
            delivery.UpdatedAt = now;
        }
    }

    private static NormalizedCommonFields ValidateAndNormalizeEventInput(CalendarEventInput input)
    {
        var common = ValidateAndNormalizeCommonFields(
            input.Title,
            input.IsAllDay,
            input.StartTime,
            input.EndTime,
            input.Location,
            input.Notes,
            input.FamilyMembers,
            input.ReminderMinutesBefore);

        if (input.RecurrenceIntervalWeeks < 0 || input.RecurrenceIntervalWeeks > CalendarEvent.MaxRecurrenceIntervalWeeks)
        {
            throw new ArgumentOutOfRangeException(
                nameof(input),
                $"Upprepningsintervallet måste vara 0 (engångshändelse) eller mellan 1 och {CalendarEvent.MaxRecurrenceIntervalWeeks} veckor.");
        }

        if (input.RecurrenceIntervalWeeks == 0)
        {
            if (input.RecurrenceDaysOfWeekMask != IsoWeekdayMask.None)
                throw new ArgumentException("Veckodagar får inte anges för en engångshändelse.", nameof(input));

            if (input.RecurrenceEndDate.HasValue)
                throw new ArgumentException("Slutdatum för upprepning får inte anges för en engångshändelse.", nameof(input));
        }
        else
        {
            if (input.RecurrenceDaysOfWeekMask == IsoWeekdayMask.None || !input.RecurrenceDaysOfWeekMask.HasValidWeekdaysOnly())
                throw new ArgumentException("Minst en giltig veckodag måste väljas för återkommande händelser.", nameof(input));

            if (input.RecurrenceEndDate.HasValue && input.RecurrenceEndDate.Value < input.StartDate)
                throw new ArgumentException("Slutdatum för upprepning kan inte vara tidigare än startdatum.", nameof(input));
        }

        return common;
    }

    private static NormalizedCommonFields ValidateAndNormalizeCommonFields(
        string title,
        bool isAllDay,
        TimeOnly? startTime,
        TimeOnly? endTime,
        string? location,
        string? notes,
        IReadOnlyList<string>? familyMembers,
        int? reminderMinutesBefore)
    {
        var trimmedTitle = title?.Trim() ?? string.Empty;
        if (trimmedTitle.Length == 0)
            throw new ArgumentException("Rubrik måste anges.", nameof(title));

        if (trimmedTitle.Length > CalendarEvent.MaxTitleLength)
            throw new ArgumentException($"Rubriken får vara högst {CalendarEvent.MaxTitleLength} tecken.", nameof(title));

        var trimmedLocation = string.IsNullOrWhiteSpace(location) ? null : location.Trim();
        if (trimmedLocation?.Length > CalendarEvent.MaxLocationLength)
            throw new ArgumentException($"Plats får vara högst {CalendarEvent.MaxLocationLength} tecken.", nameof(location));

        var trimmedNotes = string.IsNullOrWhiteSpace(notes) ? null : notes.Trim();
        if (trimmedNotes?.Length > CalendarEvent.MaxNotesLength)
            throw new ArgumentException($"Anteckning får vara högst {CalendarEvent.MaxNotesLength} tecken.", nameof(notes));

        var familyMembersCsv = CalendarFamilyMemberHelper.FormatCsv(familyMembers);
        if (familyMembersCsv?.Length > CalendarEvent.MaxFamilyMembersCsvLength)
            throw new ArgumentException($"Familjemedlemmar får vara högst {CalendarEvent.MaxFamilyMembersCsvLength} tecken.", nameof(familyMembers));

        if (isAllDay)
        {
            if (startTime.HasValue || endTime.HasValue)
                throw new ArgumentException("Starttid och sluttid får inte anges för heldagshändelser.", nameof(startTime));
        }
        else
        {
            if (!startTime.HasValue)
                throw new ArgumentException("Starttid måste anges för tidsatta händelser.", nameof(startTime));

            if (endTime.HasValue && endTime.Value <= startTime.Value)
                throw new ArgumentException("Sluttid måste vara senare än starttid.", nameof(endTime));
        }

        if (!CalendarReminderOptions.IsValidReminder(isAllDay, reminderMinutesBefore))
        {
            throw new ArgumentOutOfRangeException(
                nameof(reminderMinutesBefore),
                $"Ogiltigt påminnelseval '{reminderMinutesBefore}' för {(isAllDay ? "heldagshändelse" : "tidsatt händelse")}.");
        }

        return new NormalizedCommonFields(trimmedTitle, trimmedLocation, trimmedNotes, familyMembersCsv);
    }

    private static List<int> NormalizeParticipantIds(IReadOnlyList<int>? participantMemberIds)
    {
        if (participantMemberIds == null || participantMemberIds.Count == 0)
            return [];

        return participantMemberIds.Distinct().ToList();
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

    private static async Task ValidateOwnershipAndSourceAsync(
        AppDbContext db,
        int? ownerFamilyMemberId,
        int? calendarSourceId,
        CancellationToken cancellationToken)
    {
        if (ownerFamilyMemberId.HasValue)
        {
            if (ownerFamilyMemberId.Value <= 0)
                throw new ArgumentException("Ogiltigt ägar-ID för familjemedlem.", nameof(ownerFamilyMemberId));

            var ownerExists = await db.FamilyMembers
                .AsNoTracking()
                .AnyAsync(m => m.Id == ownerFamilyMemberId.Value, cancellationToken);

            if (!ownerExists)
                throw new ArgumentException($"Familjemedlem med ID {ownerFamilyMemberId.Value} hittades inte.", nameof(ownerFamilyMemberId));
        }

        if (calendarSourceId.HasValue)
        {
            if (calendarSourceId.Value <= 0)
                throw new ArgumentException("Ogiltigt kalenderkälle-ID.", nameof(calendarSourceId));

            var source = await db.CalendarSources
                .AsNoTracking()
                .FirstOrDefaultAsync(s => s.Id == calendarSourceId.Value, cancellationToken)
                ?? throw new ArgumentException($"Kalenderkälla med ID {calendarSourceId.Value} hittades inte.", nameof(calendarSourceId));

            if (source.IsExternalProvider)
                throw new ArgumentException("Inbyggda PHEW!-händelser kan inte kopplas till en extern kalenderkälla.", nameof(calendarSourceId));
        }
    }

    private static void SyncEventParticipants(
        AppDbContext db,
        CalendarEvent entity,
        IReadOnlyList<int> targetMemberIds)
    {
        var targetSet = targetMemberIds.ToHashSet();
        var toRemove = entity.Participants
            .Where(p => !targetSet.Contains(p.FamilyMemberId))
            .ToList();

        if (toRemove.Count > 0)
        {
            db.CalendarEventParticipants.RemoveRange(toRemove);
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
                entity.Participants.Add(new CalendarEventParticipant
                {
                    CalendarEventId = entity.Id,
                    FamilyMemberId = memberId
                });
            }
        }
    }

    private static void SyncExceptionParticipants(
        AppDbContext db,
        CalendarEventException exception,
        IReadOnlyList<int> targetMemberIds)
    {
        var targetSet = targetMemberIds.ToHashSet();
        var toRemove = exception.Participants
            .Where(p => !targetSet.Contains(p.FamilyMemberId))
            .ToList();

        if (toRemove.Count > 0)
        {
            db.CalendarEventExceptionParticipants.RemoveRange(toRemove);
            foreach (var r in toRemove)
            {
                exception.Participants.Remove(r);
            }
        }

        var existingSet = exception.Participants.Select(p => p.FamilyMemberId).ToHashSet();
        foreach (var memberId in targetMemberIds)
        {
            if (!existingSet.Contains(memberId))
            {
                exception.Participants.Add(new CalendarEventExceptionParticipant
                {
                    CalendarEventExceptionId = exception.Id,
                    FamilyMemberId = memberId
                });
            }
        }
    }

    private sealed record NormalizedCommonFields(
        string Title,
        string? Location,
        string? Notes,
        string? FamilyMembersCsv);
}
