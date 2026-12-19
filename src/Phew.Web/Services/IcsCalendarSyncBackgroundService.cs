using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Phew.Infrastructure.Backup;
using Phew.Infrastructure.Services;

namespace Phew.Web.Services;

/// <summary>
/// Hosted background service that periodically synchronizes due ICS/iCalendar subscriptions
/// while respecting <see cref="RestoreCoordinator.IsWriteBlocked"/> and configurable polling intervals.
/// </summary>
public sealed class IcsCalendarSyncBackgroundService : BackgroundService
{
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly IcsSyncOptions _options;
    private readonly ILogger<IcsCalendarSyncBackgroundService> _logger;
    private readonly TimeProvider _timeProvider;
    private readonly RestoreCoordinator? _restore;

    public IcsCalendarSyncBackgroundService(
        IServiceScopeFactory scopeFactory,
        IOptions<IcsSyncOptions> options,
        ILogger<IcsCalendarSyncBackgroundService> logger,
        TimeProvider? timeProvider = null,
        RestoreCoordinator? restore = null)
    {
        _scopeFactory = scopeFactory;
        _options = options?.Value ?? new IcsSyncOptions();
        _logger = logger;
        _timeProvider = timeProvider ?? TimeProvider.System;
        _restore = restore;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var pollInterval = TimeSpan.FromSeconds(Math.Clamp(_options.PollIntervalSeconds, 15, 3600));
        using var timer = new PeriodicTimer(pollInterval, _timeProvider);

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                if (_restore?.IsWriteBlocked != true)
                {
                    using var scope = _scopeFactory.CreateScope();
                    var icsService = scope.ServiceProvider.GetRequiredService<IcsSubscriptionService>();
                    await icsService.SyncDueSubscriptionsAsync(stoppingToken);
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Oväntat fel i bakgrundstjänsten för ICS-synkronisering.");
            }

            try
            {
                if (!await timer.WaitForNextTickAsync(stoppingToken))
                {
                    break;
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
        }
    }
}
