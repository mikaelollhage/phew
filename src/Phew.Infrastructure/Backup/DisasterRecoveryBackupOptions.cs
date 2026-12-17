using Phew.Core.Services;

namespace Phew.Infrastructure.Backup;

public sealed class DisasterRecoveryBackupOptions
{
    public const string SectionName = "Backup";

    /// <summary>
    /// Root application persistent data path (typically /app/data).
    /// </summary>
    public string DataPath { get; set; } = "/app/data";

    /// <summary>
    /// Local backup directory inside the persistent data volume.
    /// </summary>
    public string LocalPath { get; set; } = "/app/data/local-backups";

    /// <summary>
    /// Optional external backup mount directory inside the container (e.g. /app/external-backups).
    /// Empty or null disables external storage.
    /// </summary>
    public string? ExternalPath { get; set; }

    /// <summary>
    /// When true on Linux, verifies via /proc/self/mountinfo that ExternalPath is backed by
    /// a real mount distinct from the container rootfs and DataPath device.
    /// Defaults to true on Linux and false on non-Linux development hosts.
    /// </summary>
    public bool RequireExternalMountPoint { get; set; } = OperatingSystem.IsLinux();

    /// <summary>
    /// Daily backup schedule time in HH:mm format (default 03:00).
    /// </summary>
    public string ScheduleTime { get; set; } = "03:00";

    /// <summary>
    /// IANA or system time zone ID for schedule and GFS classification (default Europe/Stockholm).
    /// </summary>
    public string TimeZone { get; set; } = "Europe/Stockholm";

    public int DailyRetentionCount { get; set; } = BackupRetentionPolicy.DefaultDailyRetention;
    public int WeeklyRetentionCount { get; set; } = BackupRetentionPolicy.DefaultWeeklyRetention;
    public int MonthlyRetentionCount { get; set; } = BackupRetentionPolicy.DefaultMonthlyRetention;

    public bool EnableScheduledBackups { get; set; } = true;

    public TimeOnly GetParsedScheduleTime()
    {
        if (TimeOnly.TryParse(ScheduleTime, out var parsed))
        {
            return parsed;
        }
        return new TimeOnly(3, 0);
    }

    public TimeZoneInfo GetResolvedTimeZone() => BackupRetentionPolicy.ResolveTimeZone(TimeZone);
}
