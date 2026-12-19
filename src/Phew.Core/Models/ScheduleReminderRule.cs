using System.Text.RegularExpressions;

namespace Phew.Core.Models;

// Vklass repeats the code on the next line. Never infer one from free text.
public sealed record ScheduleSubject(string Name, string Code, string Group, string? Staff)
{
    private static readonly Regex Header = new(@"^(.+?)\s+\(([^()/]+)/([\p{L}\d-]+)\)$",
        RegexOptions.NonBacktracking, TimeSpan.FromMilliseconds(100));

    public static ScheduleSubject? Parse(string title, bool allDay)
    {
        if (allDay) return null;
        var lines = title.Split('\n', StringSplitOptions.TrimEntries);
        if (lines.Length is not (2 or 3)) return null;
        var match = Header.Match(lines[0]);
        if (!match.Success || match.Groups[3].Value != lines[1]) return null;
        var staff = lines.Length == 3 && Regex.IsMatch(lines[2], @"^\p{Lu}{2,10}(,\s*\p{Lu}{2,10})*$")
            ? string.Join(", ", lines[2].Split(',', StringSplitOptions.TrimEntries)) : null;
        return new(match.Groups[1].Value, lines[1], match.Groups[2].Value, staff);
    }

    public static ScheduleSubject? ForRule(string title, bool allDay) =>
        ScheduleAssignment.Matches(title) ? null : Parse(title, allDay);
}

public class ScheduleReminderRule
{
    public long Id { get; set; }
    public int OwnerId { get; set; }
    public int SourceId { get; set; }
    public int PushSubscriptionId { get; set; }
    public string Code { get; set; } = "";
    public string Subject { get; set; } = "";
    // Null applies to every weekday.
    public DayOfWeek? Weekday { get; set; }
    public ScheduleReminderTiming Timing { get; set; }
    public TimeOnly? LocalTime { get; set; }
    public string? Message { get; set; }
    public bool Active { get; set; } = true;
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
}

public sealed record ScheduleRuleRequest(string Endpoint, string Auth, long? RuleId = null,
    int SourceId = 0, int OwnerId = 0, string? ExternalEventId = null, long? ConvertId = null,
    DayOfWeek? Weekday = null, ScheduleReminderTiming Timing = ScheduleReminderTiming.Start,
    TimeOnly? LocalTime = null, string? Message = null, DateTimeOffset? ExpectedUpdate = null);

public sealed record ScheduleRuleDto(long Id, int OwnerId, string Owner, int SourceId, string Source,
    string Code, string Subject, DayOfWeek? Weekday, ScheduleReminderTiming Timing, TimeOnly? LocalTime,
    string? Message, bool Active, DateTimeOffset UpdatedAt, DateTimeOffset? NextUtc);

public sealed record ScheduleRuleResult(List<ScheduleRuleDto> Rules, DateTimeOffset? PreviewUtc = null);
