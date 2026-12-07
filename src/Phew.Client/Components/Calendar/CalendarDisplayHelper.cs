using System.Globalization;
using Phew.Core.Models;
using Phew.Core.Services;

namespace Phew.Client.Components.Calendar;

public enum CalendarEditScope
{
    NewEvent,
    SingleOccurrence,
    EntireSeries
}

public enum CalendarRecurringAction
{
    Edit,
    Delete
}

public static class CalendarDisplayHelper
{
    public readonly record struct ResolvedParticipant(string Name, string? ColorKey, string ColorHex);

    public static readonly CultureInfo SwedishCulture = CultureInfo.GetCultureInfo("sv-SE");

    private static readonly string[] ShortSwedishDayNames =
    [
        "Mån", "Tis", "Ons", "Tor", "Fre", "Lör", "Sön"
    ];

    private static readonly string[] ShortSwedishMonthNames =
    [
        "jan", "feb", "mar", "apr", "maj", "jun",
        "jul", "aug", "sep", "okt", "nov", "dec"
    ];

    public static string GetShortSwedishDayName(int dayIndex) => ShortSwedishDayNames[dayIndex];

    public static string GetShortSwedishDayName(DateOnly date) =>
        ShortSwedishDayNames[CalendarWeek.GetDayIndex(date)];

    public static string FormatShortDateSwedish(DateOnly date) =>
        $"{date.Day} {ShortSwedishMonthNames[date.Month - 1]}";

    public static string GetOccurrenceKey(CalendarOccurrenceDto occurrence) =>
        !string.IsNullOrWhiteSpace(occurrence.PendingOpId)
            ? $"pending:{occurrence.PendingOpId}"
            : $"{occurrence.CalendarEventId}:{occurrence.OriginalDate:yyyy-MM-dd}";

    public static string FormatDayHeadingSentenceCase(DateOnly date)
    {
        var dayName = CalendarWeek.GetSwedishDayName(date);
        var monthName = date.ToString("MMMM", SwedishCulture).ToLower(SwedishCulture);
        return $"{dayName} {date.Day} {monthName}";
    }

    public static string FormatCompactDateRangeSwedish(CalendarWeek week)
    {
        var start = week.WeekStartDate;
        var end = week.WeekEndDate;

        var startMonth = start.ToString("MMMM", SwedishCulture).ToLower(SwedishCulture);
        var endMonth = end.ToString("MMMM", SwedishCulture).ToLower(SwedishCulture);

        if (start.Year != end.Year)
        {
            return $"{start.Day} {startMonth} {start.Year} – {end.Day} {endMonth} {end.Year}";
        }

        if (start.Month != end.Month)
        {
            return $"{start.Day} {startMonth} – {end.Day} {endMonth}";
        }

        return $"{start.Day}–{end.Day} {endMonth}";
    }

    public static string FormatTimeRange(bool isAllDay, TimeOnly? startTime, TimeOnly? endTime)
    {
        if (isAllDay)
            return "Heldag";

        if (!startTime.HasValue)
            return string.Empty;

        var startText = startTime.Value.ToString("HH:mm", CultureInfo.InvariantCulture);
        if (!endTime.HasValue)
            return startText;

        var endText = endTime.Value.ToString("HH:mm", CultureInfo.InvariantCulture);
        return $"{startText}–{endText}";
    }

    public static string FormatReminderLabel(bool isAllDay, int? reminderMinutesBefore)
    {
        if (!reminderMinutesBefore.HasValue)
            return "Ingen påminnelse";

        if (isAllDay)
        {
            return reminderMinutesBefore.Value switch
            {
                CalendarReminderOptions.AllDaySameDay0900 => "Samma dag kl. 09:00",
                CalendarReminderOptions.AllDayPreviousEvening1800 => "Kvällen innan kl. 18:00",
                _ => $"{reminderMinutesBefore.Value} min innan"
            };
        }

        return reminderMinutesBefore.Value switch
        {
            CalendarReminderOptions.AtStart => "Vid start",
            CalendarReminderOptions.Minutes15 => "15 minuter innan",
            CalendarReminderOptions.Minutes30 => "30 minuter innan",
            CalendarReminderOptions.Hour1 => "1 timme innan",
            CalendarReminderOptions.Hours2 => "2 timmar innan",
            CalendarReminderOptions.Day1 => "1 dag innan",
            _ => $"{reminderMinutesBefore.Value} min innan"
        };
    }

    public static IReadOnlyList<(int Value, string Label)> GetReminderOptions(bool isAllDay)
    {
        var presets = isAllDay ? CalendarReminderOptions.AllDayPresets : CalendarReminderOptions.TimedPresets;
        return presets
            .Select(p => (p, FormatReminderLabel(isAllDay, p)))
            .ToList();
    }

    public static string FormatRecurrenceSummary(int intervalWeeks, IsoWeekdayMask mask)
    {
        if (intervalWeeks <= 0)
            return string.Empty;

        var intervalText = intervalWeeks == 1 ? "Varje vecka" : $"Var {intervalWeeks}:e vecka";
        var days = new List<string>();
        for (int i = 0; i < 7; i++)
        {
            var flag = (IsoWeekdayMask)(1 << i);
            if ((mask & flag) == flag)
            {
                days.Add(ShortSwedishDayNames[i]);
            }
        }

        return days.Count > 0 ? $"{intervalText} ({string.Join(", ", days)})" : intervalText;
    }

    public static string FormatFilterSummary(
        IReadOnlyList<FamilyMemberSummaryDto> members,
        CalendarMemberFilterState state)
    {
        ArgumentNullException.ThrowIfNull(members);
        ArgumentNullException.ThrowIfNull(state);

        if (members.Count == 0)
        {
            return state.ShowShared ? "Alla aktiviteter" : "Inga valda";
        }

        if (state.IsDefaultState(members.Select(m => m.Id).ToList()))
        {
            return "Alla aktiviteter";
        }

        var selectedMembers = members
            .Where(m => state.IsAllMode || state.SelectedMemberIds.Contains(m.Id))
            .ToList();

        if (selectedMembers.Count == 0)
        {
            return state.ShowShared ? "Gemensamma" : "Inga valda";
        }

        if (selectedMembers.Count == members.Count)
        {
            return selectedMembers.Count == 1
                ? selectedMembers[0].Name
                : "Alla medlemmar";
        }

        var memberLabel = selectedMembers.Count == 1
            ? selectedMembers[0].Name
            : $"{selectedMembers.Count} av {members.Count} medlemmar";

        return state.ShowShared ? $"{memberLabel} + gemensamma" : memberLabel;
    }

    public static IReadOnlyList<CalendarOccurrenceDto> OrderOccurrences(IEnumerable<CalendarOccurrenceDto> occurrences) =>
        occurrences
            .OrderBy(o => o.IsAllDay ? 0 : 1)
            .ThenBy(o => o.StartTime)
            .ThenBy(o => o.EndTime)
            .ThenBy(o => o.Title, StringComparer.OrdinalIgnoreCase)
            .ToList();

    public static Dictionary<int, FamilyMemberSummaryDto> BuildMemberLookup(
        IEnumerable<FamilyMemberSummaryDto>? familyMembers)
    {
        var map = new Dictionary<int, FamilyMemberSummaryDto>();
        if (familyMembers == null)
        {
            return map;
        }

        foreach (var member in familyMembers)
        {
            map.TryAdd(member.Id, member);
        }

        return map;
    }

    public static List<ResolvedParticipant> ResolveParticipants(
        CalendarOccurrenceDto occurrence,
        IReadOnlyDictionary<int, FamilyMemberSummaryDto>? memberById)
    {
        if (occurrence.ParticipantMemberIds.Count == 0)
        {
            return [];
        }

        var result = new List<ResolvedParticipant>(occurrence.ParticipantMemberIds.Count);
        for (var i = 0; i < occurrence.ParticipantMemberIds.Count; i++)
        {
            var memberId = occurrence.ParticipantMemberIds[i];
            FamilyMemberSummaryDto? member = null;
            memberById?.TryGetValue(memberId, out member);
            var name = i < occurrence.FamilyMembers.Count && !string.IsNullOrWhiteSpace(occurrence.FamilyMembers[i])
                ? occurrence.FamilyMembers[i]
                : member?.Name ?? "Deltagare";
            var colorKey = member?.ColorKey;
            var colorHex = FamilyMemberColorPalette.ResolveOrDefault(colorKey).Hex;
            result.Add(new ResolvedParticipant(name, colorKey, colorHex));
        }

        return result;
    }
}
