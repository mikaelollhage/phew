using FluentAssertions;
using Phew.Core.Models;
using Phew.Core.Services;

namespace Phew.Tests.Core;

public class CalendarMemberFilterTests
{
    private static CalendarOccurrenceDto MakeOccurrence(
        int id,
        string title,
        params int[] participantIds) =>
        new()
        {
            CalendarEventId = id,
            Date = new DateOnly(2026, 11, 9),
            OriginalDate = new DateOnly(2026, 11, 9),
            Title = title,
            IsAllDay = true,
            ParticipantMemberIds = participantIds
        };

    [Fact]
    public void FilterOccurrences_DefaultState_ShouldShowAllIncludingShared()
    {
        var occurrences = new[]
        {
            MakeOccurrence(1, "Annas träning", 1),
            MakeOccurrence(2, "Eriks möte", 2),
            MakeOccurrence(3, "Gemensam middag"),
            MakeOccurrence(4, "Bådas bio", 1, 2)
        };

        var state = CalendarMemberFilterState.CreateDefault([1, 2]);
        var filtered = CalendarMemberFilter.FilterOccurrences(occurrences, state, [1, 2]);

        filtered.Should().HaveCount(4);
    }

    [Fact]
    public void FilterOccurrences_SingleMemberSelected_ShouldIncludeMemberAndSharedEventsWithoutDuplicates()
    {
        var occurrences = new[]
        {
            MakeOccurrence(1, "Annas träning", 1),
            MakeOccurrence(2, "Eriks möte", 2),
            MakeOccurrence(3, "Gemensam middag"),
            MakeOccurrence(4, "Bådas bio", 1, 2)
        };

        var state = new CalendarMemberFilterState
        {
            IsAllMode = false,
            SelectedMemberIds = new HashSet<int> { 1 },
            ShowShared = true
        };

        var filtered = CalendarMemberFilter.FilterOccurrences(occurrences, state, [1, 2]);
        filtered.Select(o => o.CalendarEventId).Should().Equal(1, 3, 4);
    }

    [Fact]
    public void FilterOccurrences_MultipleMembersSelected_ShouldUseOrSemanticsAndNeverDuplicate()
    {
        var occurrences = new[]
        {
            MakeOccurrence(1, "Annas träning", 1),
            MakeOccurrence(2, "Eriks möte", 2),
            MakeOccurrence(3, "Lisas läxor", 3),
            MakeOccurrence(4, "Annas & Eriks bio", 1, 2),
            MakeOccurrence(5, "Gemensam städning")
        };

        var state = new CalendarMemberFilterState
        {
            IsAllMode = false,
            SelectedMemberIds = new HashSet<int> { 1, 2 },
            ShowShared = false
        };

        var filtered = CalendarMemberFilter.FilterOccurrences(occurrences, state, [1, 2, 3]);
        filtered.Select(o => o.CalendarEventId).Should().Equal(1, 2, 4);
    }

    [Fact]
    public void FilterOccurrences_SharedOnly_ShouldShowOnlySharedEvents()
    {
        var occurrences = new[]
        {
            MakeOccurrence(1, "Annas träning", 1),
            MakeOccurrence(2, "Gemensam middag")
        };

        var state = new CalendarMemberFilterState
        {
            IsAllMode = false,
            SelectedMemberIds = new HashSet<int>(),
            ShowShared = true
        };

        var filtered = CalendarMemberFilter.FilterOccurrences(occurrences, state, [1]);
        filtered.Select(o => o.CalendarEventId).Should().Equal(2);
    }

    [Fact]
    public void FilterOccurrences_NoMembersAndSharedDisabled_ShouldReturnEmpty()
    {
        var occurrences = new[]
        {
            MakeOccurrence(1, "Annas träning", 1),
            MakeOccurrence(2, "Gemensam middag")
        };

        var state = new CalendarMemberFilterState
        {
            IsAllMode = false,
            SelectedMemberIds = new HashSet<int>(),
            ShowShared = false
        };

        var filtered = CalendarMemberFilter.FilterOccurrences(occurrences, state, [1]);
        filtered.Should().BeEmpty();
    }

    [Fact]
    public void ParsePreference_MissingOrInvalidJson_ShouldFallbackToDefault()
    {
        int[] activeIds = [10, 20];

        foreach (var raw in new[] { null, "", "   ", "{not-json", "{\"version\":99}", "{\"version\":1,\"mode\":\"bogus\"}" })
        {
            var parsed = CalendarMemberFilter.ParsePreference(raw, activeIds);
            parsed.IsAllMode.Should().BeTrue();
            parsed.ShowShared.Should().BeTrue();
            parsed.SelectedMemberIds.Should().BeEquivalentTo(activeIds);
        }
    }

    [Fact]
    public void ParseAndSerializePreference_CustomSelection_ShouldPruneRemovedMembersAndPreserveValidOnes()
    {
        var initialState = new CalendarMemberFilterState
        {
            IsAllMode = false,
            SelectedMemberIds = new HashSet<int> { 10, 20 },
            ShowShared = false
        };

        var json = CalendarMemberFilter.SerializePreference(initialState, [10, 20, 30]);

        // Member 20 was later removed, member 40 was added
        var restored = CalendarMemberFilter.ParsePreference(json, [10, 30, 40]);

        restored.IsAllMode.Should().BeFalse();
        restored.ShowShared.Should().BeFalse();
        restored.SelectedMemberIds.Should().BeEquivalentTo([10]);
    }

    [Fact]
    public void Reconcile_AllModeIncludesNewMember_CustomModePreservesExplicitSelection()
    {
        var allState = CalendarMemberFilterState.CreateDefault([1, 2]);
        var reconciledAll = CalendarMemberFilter.Reconcile(allState, [1, 2, 3]);
        reconciledAll.IsAllMode.Should().BeTrue();
        reconciledAll.SelectedMemberIds.Should().BeEquivalentTo([1, 2, 3]);

        var customState = new CalendarMemberFilterState
        {
            IsAllMode = false,
            SelectedMemberIds = new HashSet<int> { 1 },
            ShowShared = true
        };
        var reconciledCustom = CalendarMemberFilter.Reconcile(customState, [1, 2, 3]);
        reconciledCustom.IsAllMode.Should().BeFalse();
        reconciledCustom.SelectedMemberIds.Should().BeEquivalentTo([1]);
    }
}
