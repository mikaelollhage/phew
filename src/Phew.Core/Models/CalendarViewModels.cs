using System.Globalization;

namespace Phew.Core.Models;

/// <summary>
/// Supported calendar presentation modes sharing a unified date, profile, and filter context.
/// </summary>
public enum CalendarViewMode
{
    Day = 0,
    Week = 1,
    Month = 2,
    Agenda = 3
}

/// <summary>
/// Represents a single day cell in a <see cref="CalendarMonthGrid"/>.
/// </summary>
public sealed record CalendarMonthDayCell(
    DateOnly Date,
    bool IsCurrentMonth,
    bool IsToday,
    bool IsSelected);

/// <summary>
/// Represents one ISO 8601 week row (Monday–Sunday) in a <see cref="CalendarMonthGrid"/>.
/// </summary>
public sealed record CalendarMonthWeekRow(
    int IsoYear,
    int IsoWeek,
    IReadOnlyList<CalendarMonthDayCell> Days);

/// <summary>
/// Builds ISO 8601 (Monday-first) month grids handling month/year boundaries and leap years.
/// </summary>
public static class CalendarMonthGrid
{
    private static readonly CultureInfo SwedishCulture = CultureInfo.GetCultureInfo("sv-SE");

    public static IReadOnlyList<CalendarMonthWeekRow> Build(
        int year,
        int month,
        DateOnly today,
        DateOnly selectedDate)
    {
        var firstOfMonth = new DateOnly(year, month, 1);
        var lastOfMonth = firstOfMonth.AddMonths(1).AddDays(-1);

        var gridStart = CalendarWeek.FromDate(firstOfMonth).WeekStartDate;
        var gridEnd = CalendarWeek.FromDate(lastOfMonth).WeekEndDate;

        var rows = new List<CalendarMonthWeekRow>();
        for (var weekStart = gridStart; weekStart <= gridEnd; weekStart = weekStart.AddDays(7))
        {
            var week = CalendarWeek.FromDate(weekStart);
            var days = new List<CalendarMonthDayCell>(7);
            for (var i = 0; i < 7; i++)
            {
                var date = weekStart.AddDays(i);
                days.Add(new CalendarMonthDayCell(
                    Date: date,
                    IsCurrentMonth: date.Year == year && date.Month == month,
                    IsToday: date == today,
                    IsSelected: date == selectedDate));
            }

            rows.Add(new CalendarMonthWeekRow(week.IsoYear, week.IsoWeek, days));
        }

        return rows;
    }

    public static string FormatMonthYearSwedish(int year, int month)
    {
        var date = new DateOnly(year, month, 1);
        var monthName = date.ToString("MMMM", SwedishCulture);
        return string.IsNullOrEmpty(monthName)
            ? $"{year}"
            : $"{char.ToUpper(monthName[0], SwedishCulture)}{monthName[1..]} {year}";
    }

    /// <summary>
    /// Moves a date by <paramref name="monthDelta"/> months, clamping day-of-month safely
    /// (e.g. 31 Jan -> 28/29 Feb).
    /// </summary>
    public static DateOnly AddMonthsClamped(DateOnly date, int monthDelta) =>
        date.AddMonths(monthDelta);
}

/// <summary>
/// Positioned timed event block for the Day timeline view with overlap column assignment.
/// </summary>
public sealed record CalendarDayTimelineBlock(
    CalendarOccurrenceDto Occurrence,
    int StartMinutes,
    int EndMinutes,
    int ColumnIndex,
    int TotalColumns);

/// <summary>
/// Computes deterministic non-overlapping column layouts for timed events on a single day.
/// </summary>
public static class CalendarDayTimelineLayout
{
    public const int DefaultDurationMinutes = 60;
    public const int MinimumVisualDurationMinutes = 30;
    public const int MinutesPerDay = 24 * 60;

    public static IReadOnlyList<CalendarDayTimelineBlock> LayoutTimedEvents(
        IEnumerable<CalendarOccurrenceDto> occurrences)
    {
        ArgumentNullException.ThrowIfNull(occurrences);

        var timed = occurrences
            .Where(o => !o.IsAllDay && o.StartTime.HasValue)
            .Select(o =>
            {
                var startMin = o.StartTime!.Value.Hour * 60 + o.StartTime.Value.Minute;
                var rawEndMin = o.EndTime.HasValue
                    ? o.EndTime.Value.Hour * 60 + o.EndTime.Value.Minute
                    : startMin + DefaultDurationMinutes;
                var endMin = Math.Min(
                    MinutesPerDay,
                    Math.Max(startMin + MinimumVisualDurationMinutes, rawEndMin));
                return (Occurrence: o, Start: startMin, End: endMin);
            })
            .OrderBy(x => x.Start)
            .ThenBy(x => x.End)
            .ThenBy(x => x.Occurrence.Title, StringComparer.OrdinalIgnoreCase)
            .ThenBy(x => x.Occurrence.CalendarEventId)
            .ToList();

        if (timed.Count == 0)
            return [];

        // Partition into connected overlap clusters so column counts are minimal per cluster.
        var results = new List<CalendarDayTimelineBlock>(timed.Count);
        var cluster = new List<(CalendarOccurrenceDto Occurrence, int Start, int End)>();
        var clusterMaxEnd = -1;

        foreach (var item in timed)
        {
            if (cluster.Count > 0 && item.Start >= clusterMaxEnd)
            {
                EmitCluster(cluster, results);
                cluster.Clear();
                clusterMaxEnd = -1;
            }

            cluster.Add(item);
            if (item.End > clusterMaxEnd)
            {
                clusterMaxEnd = item.End;
            }
        }

        if (cluster.Count > 0)
        {
            EmitCluster(cluster, results);
        }

        return results;
    }

    private static void EmitCluster(
        List<(CalendarOccurrenceDto Occurrence, int Start, int End)> cluster,
        List<CalendarDayTimelineBlock> output)
    {
        var columnEndTimes = new List<int>();
        var assignedColumns = new int[cluster.Count];

        for (var i = 0; i < cluster.Count; i++)
        {
            var item = cluster[i];
            var placedCol = -1;
            for (var col = 0; col < columnEndTimes.Count; col++)
            {
                if (columnEndTimes[col] <= item.Start)
                {
                    placedCol = col;
                    columnEndTimes[col] = item.End;
                    break;
                }
            }

            if (placedCol < 0)
            {
                placedCol = columnEndTimes.Count;
                columnEndTimes.Add(item.End);
            }

            assignedColumns[i] = placedCol;
        }

        var totalCols = Math.Max(1, columnEndTimes.Count);
        for (var i = 0; i < cluster.Count; i++)
        {
            output.Add(new CalendarDayTimelineBlock(
                cluster[i].Occurrence,
                cluster[i].Start,
                cluster[i].End,
                assignedColumns[i],
                totalCols));
        }
    }
}
