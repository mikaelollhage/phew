using Phew.Core.Models;

namespace Phew.Client.Components.Schedule;

public sealed record ScheduleLesson(ScheduleItemDto Item, string Subject, string? Code = null,
    string? Group = null, string? Staff = null)
{
    public string? Description => Item.Description?.Trim() == Item.Title.Trim() ? null : Item.Description;
    public string Status => Item.IsCancelled ? "Inställd" : Item.IsException ? "Ändrad" : "";
    public string Time => Item.IsAllDay ? "Heldag" : Item.StartTime is null ? "Tid saknas"
        : $"{Item.StartTime:HH:mm}" + (Item.EndTime is null ? "" : $"–{Item.EndTime:HH:mm}");
    public bool Homework => Item.IsAllDay && IsAssignment;
    public bool IsAssignment => ScheduleAssignment.Matches(Subject);

    public static ScheduleLesson From(ScheduleItemDto item)
    {
        if (ScheduleSubject.Parse(item.Title, item.IsAllDay) is { } subject)
            return new(item, subject.Name, subject.Code, subject.Group, subject.Staff);
        var lines = item.Title.Split('\n', StringSplitOptions.TrimEntries);
        return new(item, string.IsNullOrWhiteSpace(item.Title) ? "Utan titel" : lines.First(l => l.Length > 0));
    }

    // Stable across sessions, independent of profile colours and feed ordering.
    public string Color
    {
        get
        {
            if (Code is null) return "var(--rb-text-muted)";
            uint hash = 2166136261;
            foreach (var c in Subject.ToUpperInvariant())
                hash = unchecked((hash ^ c) * 16777619);
            // Space adjacent buckets around the colour wheel instead of using near-identical hues.
            var hue = (hash % 18 * 140 + 15) % 360;
            return $"hsl({hue} 52% 53%)";
        }
    }

    public int Start => (int)(Item.StartTime?.ToTimeSpan().TotalMinutes ?? 0);
    public int End => Item.EndTime is not { } end ? Start :
        end < Item.StartTime && Item.EndUtc > Item.StartUtc ? 1440 : (int)end.ToTimeSpan().TotalMinutes;
}

public sealed record ScheduleSlot(ScheduleLesson Lesson, int Column, int Columns)
{
    // Allocate lanes within each connected overlap group. Touching intervals can share a lane.
    public static IEnumerable<ScheduleSlot> Arrange(IEnumerable<ScheduleLesson> lessons)
    {
        var ends = new List<int>();
        var cluster = new List<(ScheduleLesson Lesson, int Column)>();
        var limit = 0;
        foreach (var lesson in lessons.OrderBy(l => l.Start).ThenBy(l => l.End))
        {
            if (lesson.Start >= limit)
            {
                foreach (var entry in cluster)
                    yield return new(entry.Lesson, entry.Column, ends.Count);
                ends.Clear();
                cluster.Clear();
            }
            var column = ends.FindIndex(end => end <= lesson.Start);
            if (column < 0)
            {
                column = ends.Count;
                ends.Add(lesson.End);
            }
            else ends[column] = lesson.End;
            cluster.Add((lesson, column));
            limit = Math.Max(limit, lesson.End);
        }
        foreach (var entry in cluster)
            yield return new(entry.Lesson, entry.Column, ends.Count);
    }
}
