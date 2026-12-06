using Phew.Core.Interfaces;

namespace Phew.Client.Services;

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

    public bool UpdateClientDate(DateOnly clientDate, string? timeZoneId = null)
    {
        _localDateProvider.SetClientLocalDate(clientDate, timeZoneId);
        return NotifyIfDateChanged();
    }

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
