using Phew.Core.Models;

namespace Phew.Core.Services;

/// <summary>
/// Combinable filter criteria for querying and filtering unified calendar timeline items
/// across native PHEW! events, external calendar sources, personal ownership, participation, and shared household events.
/// </summary>
public sealed record CalendarFilterCriteria
{
    /// <summary>
    /// Currently selected family member viewing context (null = household/all view).
    /// This is a viewing/filtering context, NOT an authenticated identity.
    /// </summary>
    public int? ActiveFamilyMemberId { get; init; }

    /// <summary>
    /// Include events owned by <see cref="ActiveFamilyMemberId"/>.
    /// </summary>
    public bool IncludeMyEvents { get; init; } = true;

    /// <summary>
    /// Include personal events owned by (or assigned to) family members other than <see cref="ActiveFamilyMemberId"/>.
    /// </summary>
    public bool IncludeOtherMembersEvents { get; init; } = true;

    /// <summary>
    /// Include shared household/family events.
    /// </summary>
    public bool IncludeSharedFamilyEvents { get; init; } = true;

    /// <summary>
    /// Include events where <see cref="ActiveFamilyMemberId"/> is a participant,
    /// even if owned by another family member or external source.
    /// </summary>
    public bool IncludeParticipatingEvents { get; init; } = true;

    /// <summary>
    /// Optional explicit allow-list of family member IDs (applies to owner or participants).
    /// Null means no member allow-list restriction.
    /// </summary>
    public IReadOnlySet<int>? IncludedFamilyMemberIds { get; init; }

    /// <summary>
    /// Include native PHEW! calendar events.
    /// </summary>
    public bool IncludeNativeEvents { get; init; } = true;

    /// <summary>
    /// Include externally sourced calendar events.
    /// </summary>
    public bool IncludeExternalEvents { get; init; } = true;

    /// <summary>
    /// Optional explicit allow-list of <see cref="CalendarSource.Id"/> values.
    /// Null means all sources are eligible (unless listed in <see cref="ExcludedCalendarSourceIds"/>).
    /// </summary>
    public IReadOnlySet<int>? IncludedCalendarSourceIds { get; init; }

    /// <summary>
    /// Optional explicit deny-list of <see cref="CalendarSource.Id"/> values to hide specific calendar sources.
    /// </summary>
    public IReadOnlySet<int>? ExcludedCalendarSourceIds { get; init; }

    /// <summary>
    /// Whether events from disabled calendar sources should be included. Defaults to false.
    /// </summary>
    public bool IncludeDisabledSources { get; init; }

    /// <summary>
    /// Whether cancelled events should be included. Defaults to false.
    /// </summary>
    public bool IncludeCancelledEvents { get; init; }

    /// <summary>
    /// Whether <see cref="CalendarVisibilityPolicy"/> should be applied when filtering. Defaults to true.
    /// </summary>
    public bool ApplyVisibilityRules { get; init; } = true;

    public static CalendarFilterCriteria All(int? activeFamilyMemberId = null) =>
        new()
        {
            ActiveFamilyMemberId = activeFamilyMemberId
        };

    public static CalendarFilterCriteria MyEventsOnly(int activeFamilyMemberId, bool includeParticipating = true) =>
        new()
        {
            ActiveFamilyMemberId = activeFamilyMemberId,
            IncludeMyEvents = true,
            IncludeParticipatingEvents = includeParticipating,
            IncludeOtherMembersEvents = false,
            IncludeSharedFamilyEvents = false
        };

    public static CalendarFilterCriteria MyAndSharedEvents(int activeFamilyMemberId, bool includeParticipating = true) =>
        new()
        {
            ActiveFamilyMemberId = activeFamilyMemberId,
            IncludeMyEvents = true,
            IncludeParticipatingEvents = includeParticipating,
            IncludeSharedFamilyEvents = true,
            IncludeOtherMembersEvents = false
        };
}

/// <summary>
/// Pure, deterministic filtering engine for <see cref="CalendarTimelineItem"/> collections.
/// Supports combinable ownership, participation, shared-family, native/external origin,
/// per-calendar-source, and visibility filtering without modifying existing <see cref="CalendarMemberFilter"/> behavior.
/// </summary>
public static class CalendarFilterEngine
{
    public static IReadOnlyList<CalendarTimelineItem> Filter(
        IEnumerable<CalendarTimelineItem> items,
        CalendarFilterCriteria criteria)
    {
        ArgumentNullException.ThrowIfNull(items);
        ArgumentNullException.ThrowIfNull(criteria);

        var result = new List<CalendarTimelineItem>();

        foreach (var item in items)
        {
            if (item == null)
                continue;

            var projected = EvaluateItem(item, criteria);
            if (projected != null)
            {
                result.Add(projected);
            }
        }

        return result;
    }

    public static CalendarTimelineItem? EvaluateItem(
        CalendarTimelineItem item,
        CalendarFilterCriteria criteria)
    {
        ArgumentNullException.ThrowIfNull(item);
        ArgumentNullException.ThrowIfNull(criteria);

        if (!criteria.IncludeCancelledEvents && item.IsCancelled)
            return null;

        if (!criteria.IncludeDisabledSources && !item.IsSourceEnabled)
            return null;

        if (item.Origin == CalendarEventOrigin.Native && !criteria.IncludeNativeEvents)
            return null;

        if (item.Origin == CalendarEventOrigin.External && !criteria.IncludeExternalEvents)
            return null;

        if (!MatchesCalendarSourceFilter(item, criteria))
            return null;

        if (!MatchesOwnershipAndParticipationFilter(item, criteria))
            return null;

        if (!MatchesExplicitMemberFilter(item, criteria))
            return null;

        if (!criteria.ApplyVisibilityRules)
            return item;

        return CalendarVisibilityPolicy.Apply(item, criteria.ActiveFamilyMemberId);
    }

    private static bool MatchesCalendarSourceFilter(
        CalendarTimelineItem item,
        CalendarFilterCriteria criteria)
    {
        if (criteria.ExcludedCalendarSourceIds != null &&
            item.CalendarSourceId.HasValue &&
            criteria.ExcludedCalendarSourceIds.Contains(item.CalendarSourceId.Value))
        {
            return false;
        }

        if (criteria.IncludedCalendarSourceIds != null)
        {
            if (!item.CalendarSourceId.HasValue)
                return false;

            if (!criteria.IncludedCalendarSourceIds.Contains(item.CalendarSourceId.Value))
                return false;
        }

        return true;
    }

    private static bool MatchesOwnershipAndParticipationFilter(
        CalendarTimelineItem item,
        CalendarFilterCriteria criteria)
    {
        var isShared = IsSharedFamilyItem(item);
        var activeId = criteria.ActiveFamilyMemberId;

        if (!activeId.HasValue)
        {
            if (isShared)
                return criteria.IncludeSharedFamilyEvents;

            return criteria.IncludeOtherMembersEvents || criteria.IncludeMyEvents;
        }

        var isOwnedByMe = item.OwnerFamilyMemberId.HasValue && item.OwnerFamilyMemberId.Value == activeId.Value;
        var isParticipating = item.ParticipantMemberIds.Contains(activeId.Value);

        if (isOwnedByMe && criteria.IncludeMyEvents)
            return true;

        if (isParticipating && criteria.IncludeParticipatingEvents)
            return true;

        if (isShared && criteria.IncludeSharedFamilyEvents)
            return true;

        // If owned by another member, or legacy unowned event with other participants.
        var isOtherMemberEvent = !isOwnedByMe && !isShared;
        if (isOtherMemberEvent && criteria.IncludeOtherMembersEvents)
            return true;

        return false;
    }

    private static bool MatchesExplicitMemberFilter(
        CalendarTimelineItem item,
        CalendarFilterCriteria criteria)
    {
        if (criteria.IncludedFamilyMemberIds == null)
            return true;

        if (IsSharedFamilyItem(item))
            return criteria.IncludeSharedFamilyEvents;

        if (item.OwnerFamilyMemberId.HasValue &&
            criteria.IncludedFamilyMemberIds.Contains(item.OwnerFamilyMemberId.Value))
        {
            return true;
        }

        foreach (var participantId in item.ParticipantMemberIds)
        {
            if (criteria.IncludedFamilyMemberIds.Contains(participantId))
                return true;
        }

        return false;
    }

    /// <summary>
    /// Classifies whether a timeline item represents a shared household/family event.
    /// Preserves CAL-3 legacy semantics for native events without a source or owner:
    /// native events with no participants and no legacy CSV names are shared household events,
    /// whereas native events assigned to specific participants are member events.
    /// </summary>
    public static bool IsSharedFamilyItem(CalendarTimelineItem item)
    {
        ArgumentNullException.ThrowIfNull(item);

        if (item.OwnerFamilyMemberId.HasValue)
            return false;

        if (item.OwnershipScope != CalendarOwnershipScope.Household)
            return false;

        if (item.Origin == CalendarEventOrigin.External || item.CalendarSourceId.HasValue)
            return true;

        return item.ParticipantMemberIds.Count == 0 && item.LegacyFamilyMemberNames.Count == 0;
    }
}
