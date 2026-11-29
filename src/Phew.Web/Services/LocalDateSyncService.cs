using Phew.Core.Interfaces;

namespace Phew.Web.Services;

/// <summary>
/// Circuit-scoped coordinator for client local-date updates and midnight rollover notifications.
/// Eliminates per-page polling timers by notifying subscribed pages only when the local date actually changes.
/// </summary>
public sealed class LocalDateSyncService
{
    private readonly ILocalDateProvider _localDateProvider;
    private DateOnly _lastNotifiedDate;

    public LocalDateSyncService(ILocalDateProvider localDateProvider)
    {
        _localDateProvider = localDateProvider;
        _lastNotifiedDate = localDateProvider.GetLocalToday();
    }

    public event Action<DateOnly>? OnDateChanged;

    public DateOnly CurrentDate => _localDateProvider.GetLocalToday();

    /// <summary>
    /// Applies a browser-reported local date and optional IANA timezone, raising <see cref="OnDateChanged"/>
    /// only when the effective local date changes.
    /// </summary>
    public bool UpdateClientDate(DateOnly clientDate, string? timeZoneId = null)
    {
        _localDateProvider.SetClientLocalDate(clientDate, timeZoneId);
        return NotifyIfDateChanged();
    }

    /// <summary>
    /// Re-evaluates <see cref="ILocalDateProvider.GetLocalToday"/> and raises <see cref="OnDateChanged"/>
    /// if the date has advanced since the last notification.
    /// </summary>
    public bool Reconcile() => NotifyIfDateChanged();

    private bool NotifyIfDateChanged()
    {
        var latestDate = _localDateProvider.GetLocalToday();
        if (latestDate == _lastNotifiedDate)
        {
            return false;
        }

        _lastNotifiedDate = latestDate;
        OnDateChanged?.Invoke(latestDate);
        return true;
    }
}
