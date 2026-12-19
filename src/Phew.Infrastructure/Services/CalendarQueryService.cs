using Microsoft.EntityFrameworkCore;
using Phew.Core.Models;
using Phew.Core.Services;
using Phew.Infrastructure.Data;

namespace Phew.Infrastructure.Services;

/// <summary>
/// Unified, read-only calendar query service that combines native <see cref="CalendarEvent"/> occurrences
/// and <see cref="ExternalCalendarEvent"/> records into <see cref="CalendarTimelineItem"/> projections,
/// applying <see cref="CalendarFilterEngine"/> and <see cref="CalendarVisibilityPolicy"/>.
/// </summary>
/// <remarks>
/// Does not replace or alter <see cref="CalendarService.GetOccurrencesAsync"/>, preserving 100%
/// backward compatibility for existing calendar views and API endpoints.
/// </remarks>
public class CalendarQueryService
{
    private readonly IDbContextFactory<AppDbContext> _dbFactory;
    private readonly CalendarService _calendarService;
    private readonly ExternalCalendarEventService _externalEventService;

    public CalendarQueryService(
        IDbContextFactory<AppDbContext> dbFactory,
        CalendarService calendarService,
        ExternalCalendarEventService externalEventService)
    {
        _dbFactory = dbFactory;
        _calendarService = calendarService;
        _externalEventService = externalEventService;
    }

    public async Task<IReadOnlyList<CalendarTimelineItem>> GetTimelineItemsAsync(
        DateOnly rangeStart,
        DateOnly rangeEnd,
        CalendarFilterCriteria? criteria = null,
        CancellationToken cancellationToken = default)
    {
        if (rangeEnd < rangeStart)
            throw new ArgumentException("Slutdatum måste vara samma som eller senare än startdatum.", nameof(rangeEnd));

        var effectiveCriteria = criteria ?? CalendarFilterCriteria.All();

        await using var db = await _dbFactory.CreateDbContextAsync(cancellationToken);

        var sourcesById = await db.CalendarSources
            .AsNoTracking()
            .Include(s => s.OwnerFamilyMember)
            .ToDictionaryAsync(s => s.Id, cancellationToken);

        var membersById = await db.FamilyMembers
            .AsNoTracking()
            .ToDictionaryAsync(m => m.Id, cancellationToken);

        var items = new List<CalendarTimelineItem>();

        if (effectiveCriteria.IncludeNativeEvents)
        {
            var nativeOccurrences = await _calendarService.GetOccurrencesAsync(rangeStart, rangeEnd, cancellationToken);
            foreach (var occ in nativeOccurrences)
            {
                items.Add(ProjectNativeOccurrence(occ, sourcesById, membersById));
            }
        }

        if (effectiveCriteria.IncludeExternalEvents)
        {
            // Regular family calendar timeline strictly excludes Schedule-type subscriptions
            // (e.g. school timetables), which are served via ScheduleQueryService for SCH-1.
            var externalEvents = await _externalEventService.GetInRangeAsync(
                rangeStart,
                rangeEnd,
                includeDisabledSources: effectiveCriteria.IncludeDisabledSources,
                includeCancelledOrDeleted: effectiveCriteria.IncludeCancelledEvents,
                subscriptionType: CalendarSubscriptionType.Calendar,
                cancellationToken: cancellationToken);

            foreach (var ext in externalEvents)
            {
                foreach (var projected in ProjectExternalEvent(ext, rangeStart, rangeEnd, membersById))
                {
                    items.Add(projected);
                }
            }
        }

        var filtered = CalendarFilterEngine.Filter(items, effectiveCriteria);

        return filtered
            .OrderBy(i => i.Date)
            .ThenByDescending(i => i.IsAllDay)
            .ThenBy(i => i.StartTime)
            .ThenBy(i => i.EndTime)
            .ThenBy(i => i.Title, StringComparer.OrdinalIgnoreCase)
            .ThenBy(i => i.Origin)
            .ThenBy(i => i.NativeCalendarEventId ?? i.ExternalCalendarEventId ?? 0)
            .ToList();
    }

    private static CalendarTimelineItem ProjectNativeOccurrence(
        CalendarOccurrenceDto occ,
        IReadOnlyDictionary<int, CalendarSource> sourcesById,
        IReadOnlyDictionary<int, FamilyMember> membersById)
    {
        CalendarSource? source = null;
        if (occ.CalendarSourceId.HasValue)
        {
            sourcesById.TryGetValue(occ.CalendarSourceId.Value, out source);
        }

        var ownerId = occ.OwnerFamilyMemberId ?? source?.OwnerFamilyMemberId;
        var ownershipScope = ownerId.HasValue
            ? CalendarOwnershipScope.Personal
            : (source?.OwnershipScope ?? CalendarOwnershipScope.Household);

        FamilyMember? owner = null;
        if (ownerId.HasValue)
        {
            membersById.TryGetValue(ownerId.Value, out owner);
        }

        var effectiveVisibility = CalendarVisibilityPolicy.ResolveEffectiveVisibility(
            eventVisibilityOverride: occ.Visibility != CalendarVisibility.Family ? occ.Visibility : null,
            sourceDefaultVisibility: source?.DefaultVisibility,
            ownerDefaultVisibility: owner?.DefaultCalendarVisibility,
            isProviderPrivate: false);

        var colorKey = source?.ColorKey ?? owner?.ColorKey;

        return new CalendarTimelineItem
        {
            Origin = CalendarEventOrigin.Native,
            NativeCalendarEventId = occ.CalendarEventId,
            CalendarSourceId = occ.CalendarSourceId,
            SourceProvider = source?.Provider ?? CalendarSourceProvider.NativePhew,
            SourceDisplayName = source?.DisplayName,
            IsSourceEnabled = source?.IsEnabled ?? true,
            OwnershipScope = ownershipScope,
            OwnerFamilyMemberId = ownerId,
            ParticipantMemberIds = occ.ParticipantMemberIds,
            LegacyFamilyMemberNames = occ.FamilyMembers,
            EffectiveVisibility = effectiveVisibility,
            IsProviderPrivate = false,
            Date = occ.Date,
            OriginalDate = occ.OriginalDate,
            ReminderMinutesBefore = occ.ReminderMinutesBefore,
            IsAllDay = occ.IsAllDay,
            StartTime = occ.StartTime,
            EndTime = occ.EndTime,
            Title = occ.Title,
            Location = occ.Location,
            Notes = occ.Notes,
            ColorKey = colorKey,
            IsCancelled = false
        };
    }

    private static IEnumerable<CalendarTimelineItem> ProjectExternalEvent(
        ExternalCalendarEvent ext,
        DateOnly rangeStart,
        DateOnly rangeEnd,
        IReadOnlyDictionary<int, FamilyMember> membersById)
    {
        var source = ext.CalendarSource;
        var ownerId = ext.OwnerFamilyMemberId ?? source?.OwnerFamilyMemberId;
        var ownershipScope = ownerId.HasValue
            ? CalendarOwnershipScope.Personal
            : (source?.OwnershipScope ?? CalendarOwnershipScope.Household);

        FamilyMember? owner = ext.OwnerFamilyMember ?? source?.OwnerFamilyMember;
        if (owner == null && ownerId.HasValue)
        {
            membersById.TryGetValue(ownerId.Value, out owner);
        }

        var effectiveVisibility = CalendarVisibilityPolicy.ResolveEffectiveVisibility(
            eventVisibilityOverride: ext.VisibilityOverride,
            sourceDefaultVisibility: source?.DefaultVisibility,
            ownerDefaultVisibility: owner?.DefaultCalendarVisibility,
            isProviderPrivate: ext.IsProviderPrivate);

        var participantIds = ext.Participants
            .Select(p => p.FamilyMemberId)
            .Distinct()
            .ToList();

        var colorKey = source?.ColorKey ?? owner?.ColorKey;
        var isCancelled = ext.IsCancelled || ext.IsDeletedAtProvider;

        if (ext.IsAllDay)
        {
            var startDate = ext.AllDayStartDate ?? ConvertToLocalDate(ext.StartUtc, ext.TimeZoneId);
            var endDateInclusive = ext.AllDayEndDateExclusive.HasValue && ext.AllDayEndDateExclusive.Value > startDate
                ? ext.AllDayEndDateExclusive.Value.AddDays(-1)
                : startDate;

            var clampedStart = startDate < rangeStart ? rangeStart : startDate;
            var clampedEnd = endDateInclusive > rangeEnd ? rangeEnd : endDateInclusive;

            for (var d = clampedStart; d <= clampedEnd; d = d.AddDays(1))
            {
                yield return new CalendarTimelineItem
                {
                    Origin = CalendarEventOrigin.External,
                    ExternalCalendarEventId = ext.Id,
                    CalendarSourceId = ext.CalendarSourceId,
                    SourceProvider = source?.Provider ?? CalendarSourceProvider.GoogleCalendar,
                    SourceDisplayName = source?.DisplayName,
                    IsSourceEnabled = source?.IsEnabled ?? true,
                    OwnershipScope = ownershipScope,
                    OwnerFamilyMemberId = ownerId,
                    ParticipantMemberIds = participantIds,
                    EffectiveVisibility = effectiveVisibility,
                    IsProviderPrivate = ext.IsProviderPrivate,
                    Date = d,
                    StartUtc = ext.StartUtc,
                    EndUtc = ext.EndUtc,
                    IsAllDay = true,
                    StartTime = null,
                    EndTime = null,
                    Title = ext.Title,
                    Location = ext.Location,
                    Notes = ext.Description,
                    ColorKey = colorKey,
                    IsCancelled = isCancelled
                };
            }

            yield break;
        }

        var localStart = ConvertToLocalDateTime(ext.StartUtc, ext.TimeZoneId);
        var localEnd = ConvertToLocalDateTime(ext.EndUtc, ext.TimeZoneId);
        var eventDate = DateOnly.FromDateTime(localStart);

        if (eventDate < rangeStart || eventDate > rangeEnd)
            yield break;

        yield return new CalendarTimelineItem
        {
            Origin = CalendarEventOrigin.External,
            ExternalCalendarEventId = ext.Id,
            CalendarSourceId = ext.CalendarSourceId,
            SourceProvider = source?.Provider ?? CalendarSourceProvider.GoogleCalendar,
            SourceDisplayName = source?.DisplayName,
            IsSourceEnabled = source?.IsEnabled ?? true,
            OwnershipScope = ownershipScope,
            OwnerFamilyMemberId = ownerId,
            ParticipantMemberIds = participantIds,
            EffectiveVisibility = effectiveVisibility,
            IsProviderPrivate = ext.IsProviderPrivate,
            Date = eventDate,
            StartUtc = ext.StartUtc,
            EndUtc = ext.EndUtc,
            IsAllDay = false,
            StartTime = TimeOnly.FromDateTime(localStart),
            EndTime = TimeOnly.FromDateTime(localEnd),
            Title = ext.Title,
            Location = ext.Location,
            Notes = ext.Description,
            ColorKey = colorKey,
            IsCancelled = isCancelled
        };
    }

    private static DateOnly ConvertToLocalDate(DateTimeOffset utc, string timeZoneId) =>
        DateOnly.FromDateTime(ConvertToLocalDateTime(utc, timeZoneId));

    private static DateTime ConvertToLocalDateTime(DateTimeOffset utc, string timeZoneId)
    {
        var tz = ResolveTimeZone(timeZoneId);
        return TimeZoneInfo.ConvertTime(utc, tz).DateTime;
    }

    private static TimeZoneInfo ResolveTimeZone(string? timeZoneId)
    {
        if (!string.IsNullOrWhiteSpace(timeZoneId))
        {
            try
            {
                return TimeZoneInfo.FindSystemTimeZoneById(timeZoneId.Trim());
            }
            catch (TimeZoneNotFoundException)
            {
            }
            catch (InvalidTimeZoneException)
            {
            }
        }

        try
        {
            return TimeZoneInfo.FindSystemTimeZoneById("Europe/Stockholm");
        }
        catch (TimeZoneNotFoundException)
        {
            try
            {
                return TimeZoneInfo.FindSystemTimeZoneById("W. Europe Standard Time");
            }
            catch
            {
                return TimeZoneInfo.Utc;
            }
        }
    }
}
