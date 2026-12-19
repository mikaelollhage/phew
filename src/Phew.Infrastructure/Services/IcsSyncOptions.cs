namespace Phew.Infrastructure.Services;

/// <summary>
/// Configuration options for ICS/iCalendar subscription fetching and background synchronization.
/// Bound from configuration section <c>Calendar:IcsSync</c>.
/// </summary>
public sealed class IcsSyncOptions
{
    public const string SectionName = "Calendar:IcsSync";

    public const int AbsoluteMinSyncIntervalMinutes = 15;
    public const int AbsoluteMaxSyncIntervalMinutes = 1440; // 24 hours

    /// <summary>
    /// Default periodic synchronization interval in minutes when a subscription does not specify its own.
    /// </summary>
    public int DefaultSyncIntervalMinutes { get; set; } = 60;

    /// <summary>
    /// How frequently the background service checks for due subscriptions (in seconds).
    /// </summary>
    public int PollIntervalSeconds { get; set; } = 60;

    /// <summary>
    /// Number of days in the past included in the ICS recurrence expansion window.
    /// </summary>
    public int SyncWindowPastDays { get; set; } = 30;

    /// <summary>
    /// Number of days in the future included in the ICS recurrence expansion window.
    /// </summary>
    public int SyncWindowFutureDays { get; set; } = 180;

    /// <summary>
    /// Maximum allowed ICS response payload size in bytes (default 5 MB).
    /// </summary>
    public long MaxResponseBytes { get; set; } = 5 * 1024 * 1024;

    /// <summary>
    /// Per-HTTP-request timeout in seconds.
    /// </summary>
    public int RequestTimeoutSeconds { get; set; } = 15;

    /// <summary>
    /// Maximum number of HTTP redirects followed per fetch.
    /// </summary>
    public int MaxRedirects { get; set; } = 5;

    /// <summary>
    /// Maximum number of bounded retries on transient network or 5xx errors.
    /// </summary>
    public int MaxRetries { get; set; } = 2;

    /// <summary>
    /// Base retry delay in milliseconds (scaled linearly/exponentially per attempt). Set to 0 in unit tests.
    /// </summary>
    public int RetryBaseDelayMs { get; set; } = 500;

    public int ResolveEffectiveIntervalMinutes(int? requestedMinutes)
    {
        var raw = requestedMinutes ?? DefaultSyncIntervalMinutes;
        return Math.Clamp(raw, AbsoluteMinSyncIntervalMinutes, AbsoluteMaxSyncIntervalMinutes);
    }
}
