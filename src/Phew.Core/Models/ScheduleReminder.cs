using System.Text.RegularExpressions;

namespace Phew.Core.Models;

public enum ScheduleReminderTiming
{
    Start, FifteenMinutes, OneHour, PreviousEvening, OneDay, TwoDays, Custom,
    FiveMinutes, ThirtyMinutes, PreviousDayAt, TwoDaysAt
}

public sealed record ScheduleReminderRequest(
    int SourceId, string ExternalEventId, int OwnerId, string Endpoint, string Auth,
    ScheduleReminderTiming? Timing = null, DateOnly? Date = null, TimeOnly? Time = null, string? Message = null);

public sealed record ScheduleReminderDto(long Id, ScheduleReminderTiming Timing, DateOnly Date, TimeOnly Time,
    string? Message, CalendarReminderDeliveryStatus Status);

public sealed record ScheduleReminderList(bool Active, string Zone, List<ScheduleReminderDto> Items)
{
    public List<ScheduleRuleDto> Rules { get; init; } = [];
    public List<int> ActiveEvents { get; init; } = [];
}

public sealed record UpcomingScheduleRequest(int OwnerId, string Endpoint, string Auth);
public sealed record UpcomingScheduleReminder(DateTimeOffset TriggerUtc, string Title, string? Message);

public static class ScheduleAssignment
{
    public static bool Matches(string title) => Regex.IsMatch(title.Split('\n')[0],
        @"(läxa|läxor|inlämningsuppgift)\b", RegexOptions.IgnoreCase, TimeSpan.FromMilliseconds(100));

    // A clock in a description is source information, never a deadline or reminder anchor.
    public static TimeOnly? SourceTime(string? description)
    {
        if (string.IsNullOrWhiteSpace(description)) return null;
        var matches = Regex.Matches(description, @"\bkl[.:]?\s*([01]?\d|2[0-3]):([0-5]\d)\b",
            RegexOptions.IgnoreCase, TimeSpan.FromMilliseconds(100));
        return matches.Count == 1 && TimeOnly.TryParseExact(
            $"{matches[0].Groups[1].Value}:{matches[0].Groups[2].Value}", "H:mm",
            System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out var time)
            ? time : null;
    }
}
