using Phew.Core.Models;

namespace Phew.Core.Services;

/// <summary>
/// Pure Grandfather-Father-Son (GFS) backup classification, retention evaluation,
/// and schedule calculation in a configurable time zone.
/// </summary>
public static class BackupRetentionPolicy
{
    public const int DefaultDailyRetention = 7;
    public const int DefaultWeeklyRetention = 4;
    public const int DefaultMonthlyRetention = 6;

    /// <summary>
    /// Classifies a backup timestamp in the given time zone into all applicable GFS generations.
    /// Every backup is Daily; Sunday backups are also Weekly; 1st-of-month backups are also Monthly.
    /// </summary>
    public static (BackupGeneration Primary, List<BackupGeneration> All) Classify(
        DateTimeOffset createdAtUtc,
        TimeZoneInfo timeZone)
    {
        var local = TimeZoneInfo.ConvertTime(createdAtUtc, timeZone);
        var generations = new List<BackupGeneration> { BackupGeneration.Daily };

        if (local.DayOfWeek == DayOfWeek.Sunday)
        {
            generations.Add(BackupGeneration.Weekly);
        }

        if (local.Day == 1)
        {
            generations.Add(BackupGeneration.Monthly);
        }

        var primary = generations.Contains(BackupGeneration.Monthly)
            ? BackupGeneration.Monthly
            : generations.Contains(BackupGeneration.Weekly)
                ? BackupGeneration.Weekly
                : BackupGeneration.Daily;

        return (primary, generations);
    }

    public sealed record RetentionCandidate(
        string BackupId,
        DateTimeOffset CreatedAtUtc,
        IReadOnlyCollection<BackupGeneration> Generations);

    /// <summary>
    /// Evaluates GFS retention for a single destination independently.
    /// Returns the set of BackupIds to keep and the list of BackupIds to prune.
    /// </summary>
    public static (HashSet<string> KeepIds, List<string> PruneIds) EvaluateRetention(
        IEnumerable<RetentionCandidate> candidates,
        int dailyRetention = DefaultDailyRetention,
        int weeklyRetention = DefaultWeeklyRetention,
        int monthlyRetention = DefaultMonthlyRetention)
    {
        var ordered = candidates
            .OrderByDescending(c => c.CreatedAtUtc)
            .ThenByDescending(c => c.BackupId, StringComparer.Ordinal)
            .ToList();

        var keep = new HashSet<string>(StringComparer.Ordinal);

        if (dailyRetention <= 0 || weeklyRetention <= 0 || monthlyRetention <= 0 ||
            ordered.Any(c => string.IsNullOrWhiteSpace(c.BackupId) || c.CreatedAtUtc == default ||
                c.Generations is not { Count: > 0 } || c.Generations.Any(g => !Enum.IsDefined(g))) ||
            ordered.Select(c => c.BackupId).Distinct(StringComparer.Ordinal).Count() != ordered.Count)
        {
            keep.UnionWith(ordered.Select(c => c.BackupId));
            return (keep, []);
        }

        // Never prune the newest verified point, even with unexpected generation coverage.
        if (ordered.Count > 0) keep.Add(ordered[0].BackupId);

        void RetainForGeneration(BackupGeneration generation, int limit)
        {
            var count = 0;
            foreach (var candidate in ordered)
            {
                if (candidate.Generations.Contains(generation))
                {
                    keep.Add(candidate.BackupId);
                    count++;
                    if (count >= limit)
                    {
                        break;
                    }
                }
            }
        }

        RetainForGeneration(BackupGeneration.Daily, dailyRetention);
        RetainForGeneration(BackupGeneration.Weekly, weeklyRetention);
        RetainForGeneration(BackupGeneration.Monthly, monthlyRetention);

        var prune = ordered
            .Where(c => !keep.Contains(c.BackupId))
            .Select(c => c.BackupId)
            .ToList();

        return (keep, prune);
    }

    /// <summary>
    /// Computes the next UTC occurrence of the scheduled daily backup time in the given time zone.
    /// Handles DST transitions safely.
    /// </summary>
    public static DateTimeOffset GetNextScheduledRunUtc(
        DateTimeOffset nowUtc,
        TimeOnly scheduleTime,
        TimeZoneInfo timeZone)
    {
        var localNow = TimeZoneInfo.ConvertTime(nowUtc, timeZone);
        var targetDate = DateOnly.FromDateTime(localNow.DateTime);

        var candidateUtc = ConvertLocalDateTimeToUtc(targetDate, scheduleTime, timeZone);
        if (candidateUtc <= nowUtc)
        {
            candidateUtc = ConvertLocalDateTimeToUtc(targetDate.AddDays(1), scheduleTime, timeZone);
        }

        return candidateUtc;
    }

    public static TimeZoneInfo ResolveTimeZone(string? timeZoneId)
    {
        var requested = string.IsNullOrWhiteSpace(timeZoneId) ? "Europe/Stockholm" : timeZoneId.Trim();

        if (TimeZoneInfo.TryFindSystemTimeZoneById(requested, out var tz))
        {
            return tz;
        }

        // Cross-platform fallback between IANA and Windows IDs for Europe/Stockholm
        if (string.Equals(requested, "Europe/Stockholm", StringComparison.OrdinalIgnoreCase) &&
            TimeZoneInfo.TryFindSystemTimeZoneById("W. Europe Standard Time", out var windowsTz))
        {
            return windowsTz;
        }

        return TimeZoneInfo.Utc;
    }

    private static DateTimeOffset ConvertLocalDateTimeToUtc(DateOnly date, TimeOnly time, TimeZoneInfo timeZone)
    {
        var localUnspecified = date.ToDateTime(time, DateTimeKind.Unspecified);

        // Handle spring-forward invalid local time by advancing until valid
        if (timeZone.IsInvalidTime(localUnspecified))
        {
            var adjusted = localUnspecified.AddHours(1);
            var offset = timeZone.GetUtcOffset(adjusted);
            return new DateTimeOffset(adjusted, offset).ToUniversalTime();
        }

        // Handle fall-back ambiguous local time deterministically (pick earlier/standard or daylight offset)
        var utcOffset = timeZone.GetUtcOffset(localUnspecified);
        return new DateTimeOffset(localUnspecified, utcOffset).ToUniversalTime();
    }
}
