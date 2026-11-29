using System.Text.Json;
using System.Text.Json.Serialization;
using Phew.Core.Models;

namespace Phew.Core.Services;

/// <summary>
/// Represents the device-local calendar member filter state and preference serialization.
/// </summary>
public sealed record CalendarMemberFilterState
{
    public bool IsAllMode { get; init; } = true;
    public IReadOnlySet<int> SelectedMemberIds { get; init; } = new HashSet<int>();
    public bool ShowShared { get; init; } = true;

    public bool IsDefaultState(IReadOnlyCollection<int> activeMemberIds)
    {
        if (!ShowShared)
            return false;

        if (IsAllMode)
            return true;

        return activeMemberIds.Count == 0 || activeMemberIds.All(id => SelectedMemberIds.Contains(id));
    }

    public static CalendarMemberFilterState CreateDefault(IEnumerable<int> activeMemberIds) =>
        new()
        {
            IsAllMode = true,
            SelectedMemberIds = activeMemberIds.ToHashSet(),
            ShowShared = true
        };
}

/// <summary>
/// Pure helper for calendar occurrence filtering by effective <see cref="CalendarOccurrenceDto.ParticipantMemberIds"/>
/// and reconciling device-local filter preferences against active <see cref="FamilyMember"/> records.
/// </summary>
public static class CalendarMemberFilter
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };

    private sealed class StoredPreferencePayload
    {
        public int Version { get; set; } = 1;
        public string? Mode { get; set; }
        public int[]? SelectedMemberIds { get; set; }
        public bool? ShowShared { get; set; }
    }

    /// <summary>
    /// Filters occurrences using approved CAL-3 semantics:
    /// - Events with no assigned participants (<see cref="CalendarOccurrenceDto.ParticipantMemberIds"/> and
    ///   <see cref="CalendarOccurrenceDto.FamilyMembers"/> both empty) are shared family events and visible
    ///   when <see cref="CalendarMemberFilterState.ShowShared"/> is true.
    /// - Unresolved legacy personal events (empty <see cref="CalendarOccurrenceDto.ParticipantMemberIds"/>
    ///   but non-empty <see cref="CalendarOccurrenceDto.FamilyMembers"/>) are not classified as shared.
    /// - Events with one or more assigned relational participants are visible if at least one participant is selected (OR).
    /// - In default all-selected state, all occurrences are visible.
    /// </summary>
    public static IReadOnlyList<CalendarOccurrenceDto> FilterOccurrences(
        IReadOnlyList<CalendarOccurrenceDto> occurrences,
        CalendarMemberFilterState state,
        IReadOnlyCollection<int> activeMemberIds)
    {
        ArgumentNullException.ThrowIfNull(occurrences);
        ArgumentNullException.ThrowIfNull(state);
        ArgumentNullException.ThrowIfNull(activeMemberIds);

        if (occurrences.Count == 0)
            return occurrences;

        if (state.IsDefaultState(activeMemberIds))
            return occurrences;

        var result = new List<CalendarOccurrenceDto>(occurrences.Count);
        foreach (var occurrence in occurrences)
        {
            if (Matches(occurrence, state))
            {
                result.Add(occurrence);
            }
        }

        return result;
    }

    public static bool Matches(CalendarOccurrenceDto occurrence, CalendarMemberFilterState state)
    {
        ArgumentNullException.ThrowIfNull(occurrence);
        ArgumentNullException.ThrowIfNull(state);

        if (occurrence.ParticipantMemberIds.Count == 0)
        {
            // Only events with neither relational IDs nor legacy participant names are shared family events.
            return occurrence.FamilyMembers.Count == 0 && state.ShowShared;
        }

        foreach (var memberId in occurrence.ParticipantMemberIds)
        {
            if (state.SelectedMemberIds.Contains(memberId))
                return true;
        }

        return false;
    }

    /// <summary>
    /// Reconciles an existing filter state with the latest list of active family member IDs.
    /// In All mode, newly registered members are included automatically.
    /// In Custom mode, removed/inactive members are pruned while preserving explicit selections.
    /// </summary>
    public static CalendarMemberFilterState Reconcile(
        CalendarMemberFilterState current,
        IReadOnlyCollection<int> activeMemberIds)
    {
        ArgumentNullException.ThrowIfNull(current);
        ArgumentNullException.ThrowIfNull(activeMemberIds);

        var activeSet = activeMemberIds.ToHashSet();

        if (current.IsAllMode)
        {
            return new CalendarMemberFilterState
            {
                IsAllMode = true,
                SelectedMemberIds = activeSet,
                ShowShared = current.ShowShared
            };
        }

        var pruned = current.SelectedMemberIds
            .Where(activeSet.Contains)
            .ToHashSet();

        var isAllSelectedNow = current.ShowShared &&
                               activeSet.Count > 0 &&
                               activeSet.All(pruned.Contains);

        return new CalendarMemberFilterState
        {
            IsAllMode = isAllSelectedNow,
            SelectedMemberIds = isAllSelectedNow ? activeSet : pruned,
            ShowShared = current.ShowShared
        };
    }

    public static CalendarMemberFilterState ToggleMember(
        CalendarMemberFilterState current,
        int memberId,
        IReadOnlyCollection<int> activeMemberIds)
    {
        ArgumentNullException.ThrowIfNull(current);
        ArgumentNullException.ThrowIfNull(activeMemberIds);

        var activeSet = activeMemberIds.ToHashSet();
        if (!activeSet.Contains(memberId))
            return Reconcile(current, activeMemberIds);

        var nextSelected = current.SelectedMemberIds
            .Where(activeSet.Contains)
            .ToHashSet();

        if (!nextSelected.Add(memberId))
        {
            nextSelected.Remove(memberId);
        }

        var isAllSelected = current.ShowShared &&
                            activeSet.Count > 0 &&
                            activeSet.All(nextSelected.Contains);

        return new CalendarMemberFilterState
        {
            IsAllMode = isAllSelected,
            SelectedMemberIds = isAllSelected ? activeSet : nextSelected,
            ShowShared = current.ShowShared
        };
    }

    public static CalendarMemberFilterState SetShowShared(
        CalendarMemberFilterState current,
        bool showShared,
        IReadOnlyCollection<int> activeMemberIds)
    {
        ArgumentNullException.ThrowIfNull(current);
        ArgumentNullException.ThrowIfNull(activeMemberIds);

        var activeSet = activeMemberIds.ToHashSet();
        var nextSelected = current.IsAllMode
            ? activeSet
            : current.SelectedMemberIds.Where(activeSet.Contains).ToHashSet();

        var isAllSelected = showShared &&
                            (activeSet.Count == 0 || activeSet.All(nextSelected.Contains));

        return new CalendarMemberFilterState
        {
            IsAllMode = isAllSelected,
            SelectedMemberIds = isAllSelected ? activeSet : nextSelected,
            ShowShared = showShared
        };
    }

    public static string SerializePreference(CalendarMemberFilterState state, IReadOnlyCollection<int> activeMemberIds)
    {
        ArgumentNullException.ThrowIfNull(state);
        ArgumentNullException.ThrowIfNull(activeMemberIds);

        var isAll = state.IsDefaultState(activeMemberIds);
        var payload = new StoredPreferencePayload
        {
            Version = 1,
            Mode = isAll ? "all" : "custom",
            SelectedMemberIds = isAll
                ? null
                : state.SelectedMemberIds.Where(activeMemberIds.Contains).OrderBy(id => id).ToArray(),
            ShowShared = state.ShowShared
        };

        return JsonSerializer.Serialize(payload, JsonOptions);
    }

    public static CalendarMemberFilterState ParsePreference(
        string? json,
        IReadOnlyCollection<int> activeMemberIds)
    {
        ArgumentNullException.ThrowIfNull(activeMemberIds);

        if (string.IsNullOrWhiteSpace(json))
            return CalendarMemberFilterState.CreateDefault(activeMemberIds);

        try
        {
            var payload = JsonSerializer.Deserialize<StoredPreferencePayload>(json, JsonOptions);
            if (payload == null || payload.Version != 1)
                return CalendarMemberFilterState.CreateDefault(activeMemberIds);

            var activeSet = activeMemberIds.ToHashSet();
            var showShared = payload.ShowShared ?? true;
            var mode = payload.Mode?.Trim().ToLowerInvariant();

            if (mode == "all")
            {
                return SetShowShared(
                    CalendarMemberFilterState.CreateDefault(activeMemberIds),
                    showShared,
                    activeMemberIds);
            }

            if (mode == "custom")
            {
                var selected = (payload.SelectedMemberIds ?? [])
                    .Where(activeSet.Contains)
                    .ToHashSet();

                var isAllSelected = showShared &&
                                    activeSet.Count > 0 &&
                                    activeSet.All(selected.Contains);

                return new CalendarMemberFilterState
                {
                    IsAllMode = isAllSelected,
                    SelectedMemberIds = isAllSelected ? activeSet : selected,
                    ShowShared = showShared
                };
            }

            return CalendarMemberFilterState.CreateDefault(activeMemberIds);
        }
        catch (JsonException)
        {
            return CalendarMemberFilterState.CreateDefault(activeMemberIds);
        }
    }
}
