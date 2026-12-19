using Microsoft.Extensions.DependencyInjection;
using Phew.Infrastructure.Backup;
using Phew.Infrastructure.Services;

namespace Phew.Web.Services;

/// <summary>
/// Hosted background service that periodically processes due recurring expense rules
/// without requiring a user to open PHEW!.
/// </summary>
public sealed class RecurringExpenseBackgroundService : BackgroundService
{
    public static readonly TimeSpan PollInterval = TimeSpan.FromMinutes(1);

    private readonly IServiceScopeFactory _scopeFactory;
    private readonly ILogger<RecurringExpenseBackgroundService> _logger;
    private readonly TimeProvider _timeProvider;
    private readonly RestoreCoordinator? _restore;

    public RecurringExpenseBackgroundService(
        IServiceScopeFactory scopeFactory,
        ILogger<RecurringExpenseBackgroundService> logger,
        TimeProvider? timeProvider = null,
        RestoreCoordinator? restore = null)
    {
        _scopeFactory = scopeFactory;
        _logger = logger;
        _timeProvider = timeProvider ?? TimeProvider.System;
        _restore = restore;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(PollInterval, _timeProvider);

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                if (_restore?.IsWriteBlocked != true)
                {
                    using var scope = _scopeFactory.CreateScope();
                    var recurringService = scope.ServiceProvider.GetRequiredService<RecurringExpenseService>();
                    await recurringService.ProcessDueOccurrencesAsync(stoppingToken);
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Oväntat fel i bakgrundstjänsten för återkommande utgifter.");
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
