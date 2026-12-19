using Phew.Core.Models;

namespace Phew.Core.Services;

/// <summary>
/// Pure, timezone-independent date calculation for recurring expense rules using <see cref="DateOnly"/>.
/// For monthly, quarterly, and yearly rules, if <c>PreferredDayOfMonth</c> exceeds the number of days
/// in a target month (e.g., day 31 in February or April, or Feb 29 in a non-leap year),
/// the date is clamped to the last valid day of that month.
/// </summary>
public static class RecurringScheduleCalculator
{
    /// <summary>
    /// Maximum catch-up lookback window in days when recovering missed occurrences after downtime.
    /// Prevents generating an unexpected flood of old historical expenses after prolonged downtime.
    /// </summary>
    public const int MaxCatchUpDays = 31;

    public static DateOnly GetOccurrenceDate(
        DateOnly startDate,
        RecurrenceFrequency frequency,
        int interval,
        int? preferredDayOfMonth,
        int occurrenceIndex)
    {
        if (interval < 1)
            throw new ArgumentOutOfRangeException(nameof(interval), "Intervallet måste vara minst 1.");
        if (occurrenceIndex < 0)
            throw new ArgumentOutOfRangeException(nameof(occurrenceIndex), "Index får inte vara negativt.");

        if (frequency == RecurrenceFrequency.Weekly)
        {
            return startDate.AddDays(checked(occurrenceIndex * 7 * interval));
        }

        var stepMonths = frequency switch
        {
            RecurrenceFrequency.Monthly => 1 * interval,
            RecurrenceFrequency.Quarterly => 3 * interval,
            RecurrenceFrequency.Yearly => 12 * interval,
            _ => throw new ArgumentOutOfRangeException(nameof(frequency))
        };

        var preferredDay = Math.Clamp(preferredDayOfMonth ?? startDate.Day, 1, 31);
        var firstCandidate = ClampDayInMonth(startDate.Year, startDate.Month, preferredDay);
        var baseOffset = firstCandidate >= startDate ? 0 : 1;
        var totalMonthsToAdd = checked((baseOffset + occurrenceIndex) * stepMonths);

        return AddMonthsWithClampedDay(startDate.Year, startDate.Month, totalMonthsToAdd, preferredDay);
    }

    public static List<DateOnly> GetScheduledDatesInRange(
        DateOnly startDate,
        DateOnly? endDate,
        RecurrenceFrequency frequency,
        int interval,
        int? preferredDayOfMonth,
        DateOnly rangeStart,
        DateOnly rangeEnd)
    {
        var results = new List<DateOnly>();
        if (rangeEnd < startDate || rangeEnd < rangeStart)
        {
            return results;
        }

        var effectiveEnd = endDate.HasValue && endDate.Value < rangeEnd ? endDate.Value : rangeEnd;
        if (effectiveEnd < startDate || effectiveEnd < rangeStart)
        {
            return results;
        }

        for (var index = 0; ; index++)
        {
            var date = GetOccurrenceDate(startDate, frequency, interval, preferredDayOfMonth, index);
            if (date > effectiveEnd)
            {
                break;
            }

            if (date >= rangeStart)
            {
                results.Add(date);
            }
        }

        return results;
    }

    public static DateOnly? GetNextScheduledDate(
        DateOnly startDate,
        DateOnly? endDate,
        RecurrenceFrequency frequency,
        int interval,
        int? preferredDayOfMonth,
        DateOnly afterDateExclusive)
    {
        for (var index = 0; ; index++)
        {
            var date = GetOccurrenceDate(startDate, frequency, interval, preferredDayOfMonth, index);
            if (endDate.HasValue && date > endDate.Value)
            {
                return null;
            }

            if (date > afterDateExclusive)
            {
                return date;
            }
        }
    }

    public static decimal CalculateMonthlyEquivalent(
        decimal expectedAmount,
        RecurrenceFrequency frequency,
        int interval)
    {
        if (expectedAmount <= 0m || interval < 1)
        {
            return 0m;
        }

        var monthly = frequency switch
        {
            RecurrenceFrequency.Weekly => expectedAmount * 52m / 12m / interval,
            RecurrenceFrequency.Monthly => expectedAmount / interval,
            RecurrenceFrequency.Quarterly => expectedAmount / (3m * interval),
            RecurrenceFrequency.Yearly => expectedAmount / (12m * interval),
            _ => 0m
        };

        return decimal.Round(monthly, 2, MidpointRounding.AwayFromZero);
    }

    public static (DateOnly WindowStart, DateOnly WindowEnd) GetCatchUpWindow(
        DateOnly startDate,
        DateOnly? endDate,
        DateOnly? lastProcessedScheduledDate,
        DateOnly today)
    {
        var catchUpFloor = today.AddDays(-MaxCatchUpDays);
        var windowStart = startDate > catchUpFloor ? startDate : catchUpFloor;
        if (lastProcessedScheduledDate.HasValue)
        {
            var nextAfterLast = lastProcessedScheduledDate.Value.AddDays(1);
            if (nextAfterLast > windowStart)
            {
                windowStart = nextAfterLast;
            }
        }

        var windowEnd = endDate.HasValue && endDate.Value < today ? endDate.Value : today;
        return (windowStart, windowEnd);
    }

    private static DateOnly AddMonthsWithClampedDay(int startYear, int startMonth, int monthsToAdd, int preferredDay)
    {
        var zeroBasedMonth = (startYear * 12) + (startMonth - 1) + monthsToAdd;
        var targetYear = zeroBasedMonth / 12;
        var targetMonth = (zeroBasedMonth % 12) + 1;
        return ClampDayInMonth(targetYear, targetMonth, preferredDay);
    }

    private static DateOnly ClampDayInMonth(int year, int month, int preferredDay)
    {
        var daysInMonth = DateTime.DaysInMonth(year, month);
        return new DateOnly(year, month, Math.Min(preferredDay, daysInMonth));
    }
}
