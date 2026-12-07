using System.Globalization;
using Phew.Core.Models;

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
    public static readonly CultureInfo SwedishCulture = CultureInfo.GetCultureInfo("sv-SE");

    private static readonly string[] ShortSwedishDayNames =
    [
        "Mån", "Tis", "Ons", "Tor", "Fre", "Lör", "Sön"
    ];

    public static string GetShortSwedishDayName(int dayIndex) => ShortSwedishDayNames[dayIndex];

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
}
