using Microsoft.EntityFrameworkCore;
using Phew.Core.Models;
using Phew.Core.Services;
using Phew.Infrastructure.Data;

namespace Phew.Infrastructure.Services;

/// <summary>
/// Dedicated schedule-oriented query service for <see cref="CalendarSubscriptionType.Schedule"/>
/// subscriptions (such as children's school timetables).
/// Keeps schedule events cleanly separated from the regular family calendar timeline while
/// preserving recurring lessons, exceptions, cancellations, and timetable metadata for SCH-1.
/// </summary>
public sealed class ScheduleQueryService
{
    private readonly IDbContextFactory<AppDbContext> _dbFactory;
    private readonly ExternalCalendarEventService _externalEventService;
    private readonly IcsSubscriptionService _icsSubscriptionService;

    public ScheduleQueryService(
        IDbContextFactory<AppDbContext> dbFactory,
        ExternalCalendarEventService externalEventService,
        IcsSubscriptionService icsSubscriptionService)
    {
        _dbFactory = dbFactory;
        _externalEventService = externalEventService;
        _icsSubscriptionService = icsSubscriptionService;
    }

    public async Task<ScheduleRangeResponseDto> GetScheduleRangeAsync(
        DateOnly rangeStart,
        DateOnly rangeEnd,
        int? familyMemberId = null,
        bool includeCancelled = true,
        bool includeDisabledSources = false,
        CancellationToken cancellationToken = default)
    {
        if (rangeEnd < rangeStart)
            throw new ArgumentException("Slutdatum måste vara samma som eller senare än startdatum.", nameof(rangeEnd));

        var allIcs = await _icsSubscriptionService.GetAllAsync(cancellationToken);
        var scheduleSources = allIcs
            .Where(s => s.SubscriptionType == CalendarSubscriptionType.Schedule)
            .Where(s => !familyMemberId.HasValue || s.OwnerFamilyMemberId == familyMemberId.Value)
            .ToList();

        await using var db = await _dbFactory.CreateDbContextAsync(cancellationToken);
        var members = await db.FamilyMembers
            .AsNoTracking()
            .Where(m => m.IsActive)
            .OrderBy(m => m.SortOrder)
            .ThenBy(m => m.Name)
            .ToListAsync(cancellationToken);

        var rawEvents = await _externalEventService.GetInRangeAsync(
            rangeStart,
            rangeEnd,
            includeDisabledSources: includeDisabledSources,
            includeCancelledOrDeleted: includeCancelled,
            subscriptionType: CalendarSubscriptionType.Schedule,
            cancellationToken: cancellationToken);

        var items = new List<ScheduleItemDto>();
        foreach (var ext in rawEvents)
        {
            if (ext.IsDeletedAtProvider)
                continue;

            var ownerId = ext.OwnerFamilyMemberId ?? ext.CalendarSource?.OwnerFamilyMemberId;
            if (familyMemberId.HasValue && ownerId != familyMemberId.Value)
                continue;

            foreach (var projected in ProjectScheduleEvent(ext, rangeStart, rangeEnd))
            {
                items.Add(projected);
            }
        }

        items = items
            .OrderBy(i => i.Date)
            .ThenByDescending(i => i.IsAllDay)
            .ThenBy(i => i.StartTime)
            .ThenBy(i => i.EndTime)
            .ThenBy(i => i.Title, StringComparer.OrdinalIgnoreCase)
            .ToList();

        return new ScheduleRangeResponseDto
        {
            RangeStart = rangeStart,
            RangeEnd = rangeEnd,
            FamilyMemberId = familyMemberId,
            Items = items,
            Sources = scheduleSources,
            FamilyMembers = members.Select(m => new FamilyMemberSummaryDto
            {
                Id = m.Id,
                Name = m.Name,
                ColorKey = m.ColorKey,
                IsActive = m.IsActive,
                SortOrder = m.SortOrder
            }).ToList()
        };
    }

    private static IEnumerable<ScheduleItemDto> ProjectScheduleEvent(
        ExternalCalendarEvent ext,
        DateOnly rangeStart,
        DateOnly rangeEnd)
    {
        var source = ext.CalendarSource;
        var owner = ext.OwnerFamilyMember ?? source?.OwnerFamilyMember;
        var ownerId = ext.OwnerFamilyMemberId ?? source?.OwnerFamilyMemberId;
        var colorKey = source?.ColorKey ?? owner?.ColorKey ?? FamilyMemberColorPalette.DefaultKey;
        var isException = !string.IsNullOrEmpty(ext.ProviderRecurrenceReference) &&
                          ext.ProviderRecurrenceReference.StartsWith(
                              IcsCalendarParser.OverrideReferencePrefix,
                              StringComparison.Ordinal);
        var isRecurring = !string.IsNullOrWhiteSpace(ext.RecurrenceRule) ||
                          !string.IsNullOrWhiteSpace(ext.ExternalSeriesMasterId);

        if (ext.IsAllDay)
        {
            var tz = IcsCalendarParser.ResolveTimeZone(ext.TimeZoneId);
            var startDate = ext.AllDayStartDate ?? DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(ext.StartUtc, tz).DateTime);
            var endDateInclusive = ext.AllDayEndDateExclusive.HasValue && ext.AllDayEndDateExclusive.Value > startDate
                ? ext.AllDayEndDateExclusive.Value.AddDays(-1)
                : startDate;

            var clampedStart = startDate < rangeStart ? rangeStart : startDate;
            var clampedEnd = endDateInclusive > rangeEnd ? rangeEnd : endDateInclusive;

            for (var d = clampedStart; d <= clampedEnd; d = d.AddDays(1))
            {
                yield return new ScheduleItemDto
                {
                    ExternalCalendarEventId = ext.Id,
                    CalendarSourceId = ext.CalendarSourceId,
                    SourceDisplayName = source?.DisplayName ?? string.Empty,
                    OwnershipScope = source?.OwnershipScope ?? CalendarOwnershipScope.Personal,
                    OwnerFamilyMemberId = ownerId,
                    OwnerName = owner?.Name,
                    EffectiveColorKey = colorKey,
                    ExternalEventId = ext.ExternalEventId,
                    ExternalSeriesMasterId = ext.ExternalSeriesMasterId,
                    Date = d,
                    StartUtc = ext.StartUtc,
                    EndUtc = ext.EndUtc,
                    IsAllDay = true,
                    StartTime = null,
                    EndTime = null,
                    TimeZoneId = ext.TimeZoneId,
                    Title = ext.Title,
                    Location = ext.Location,
                    Description = ext.Description,
                    IsCancelled = ext.IsCancelled,
                    IsException = isException,
                    IsRecurring = isRecurring,
                    RecurrenceRule = ext.RecurrenceRule,
                    LastSyncedAtUtc = ext.LastSyncedAtUtc
                };
            }

            yield break;
        }

        var localTz = IcsCalendarParser.ResolveTimeZone(ext.TimeZoneId);
        var localStart = TimeZoneInfo.ConvertTime(ext.StartUtc, localTz).DateTime;
        var localEnd = TimeZoneInfo.ConvertTime(ext.EndUtc, localTz).DateTime;
        var eventDate = DateOnly.FromDateTime(localStart);

        if (eventDate < rangeStart || eventDate > rangeEnd)
            yield break;

        yield return new ScheduleItemDto
        {
            ExternalCalendarEventId = ext.Id,
            CalendarSourceId = ext.CalendarSourceId,
            SourceDisplayName = source?.DisplayName ?? string.Empty,
            OwnershipScope = source?.OwnershipScope ?? CalendarOwnershipScope.Personal,
            OwnerFamilyMemberId = ownerId,
            OwnerName = owner?.Name,
            EffectiveColorKey = colorKey,
            ExternalEventId = ext.ExternalEventId,
            ExternalSeriesMasterId = ext.ExternalSeriesMasterId,
            Date = eventDate,
            StartUtc = ext.StartUtc,
            EndUtc = ext.EndUtc,
            IsAllDay = false,
            StartTime = TimeOnly.FromDateTime(localStart),
            EndTime = TimeOnly.FromDateTime(localEnd),
            TimeZoneId = ext.TimeZoneId,
            Title = ext.Title,
            Location = ext.Location,
            Description = ext.Description,
            IsCancelled = ext.IsCancelled,
            IsException = isException,
            IsRecurring = isRecurring,
            RecurrenceRule = ext.RecurrenceRule,
            LastSyncedAtUtc = ext.LastSyncedAtUtc
        };
    }
}
