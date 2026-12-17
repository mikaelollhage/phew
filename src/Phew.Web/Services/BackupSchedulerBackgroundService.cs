using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Phew.Core.Models;
using Phew.Core.Services;
using Phew.Infrastructure.Backup;

namespace Phew.Web.Services;

/// <summary>
/// Single scheduled background service that runs automated nightly backups
/// (default 03:00 Europe/Stockholm) using <see cref="BackupCoordinator"/>.
/// </summary>
public sealed class BackupSchedulerBackgroundService : BackgroundService
{
    private readonly BackupCoordinator _backupCoordinator;
    private readonly DisasterRecoveryBackupOptions _options;
    private readonly TimeProvider _timeProvider;
    private readonly ILogger<BackupSchedulerBackgroundService> _logger;

    public BackupSchedulerBackgroundService(
        BackupCoordinator backupCoordinator,
        IOptions<DisasterRecoveryBackupOptions> options,
        TimeProvider timeProvider,
        ILogger<BackupSchedulerBackgroundService> logger)
    {
        _backupCoordinator = backupCoordinator;
        _options = options.Value;
        _timeProvider = timeProvider;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!_options.EnableScheduledBackups)
        {
            _logger.LogInformation("Schemalagd säkerhetskopiering är inaktiverad via konfiguration.");
            return;
        }

        var scheduleTime = _options.GetParsedScheduleTime();
        var timeZone = _options.GetResolvedTimeZone();

        while (!stoppingToken.IsCancellationRequested)
        {
            var nowUtc = _timeProvider.GetUtcNow();
            var nextRunUtc = BackupRetentionPolicy.GetNextScheduledRunUtc(nowUtc, scheduleTime, timeZone);
            var delay = nextRunUtc - nowUtc;
            if (delay < TimeSpan.Zero)
            {
                delay = TimeSpan.Zero;
            }

            _logger.LogInformation(
                "Nästa schemalagda säkerhetskopiering körs {NextRunUtc:O} ({ScheduleTime} {TimeZone}).",
                nextRunUtc,
                scheduleTime.ToString("HH:mm"),
                _options.TimeZone);

            try
            {
                await Task.Delay(delay, _timeProvider, stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }

            try
            {
                var result = await _backupCoordinator.CreateBackupAsync(BackupTrigger.Scheduled, stoppingToken);
                if (result.Success)
                {
                    _logger.LogInformation(
                        "Schemalagd säkerhetskopiering {BackupId} slutförd ({StorageLabel}).",
                        result.BackupId,
                        result.StorageLabel);
                }
                else
                {
                    _logger.LogError(
                        "Schemalagd säkerhetskopiering misslyckades: {Error}",
                        result.ErrorMessage);
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Oväntat fel vid schemalagd säkerhetskopiering.");
            }
        }
    }
}
