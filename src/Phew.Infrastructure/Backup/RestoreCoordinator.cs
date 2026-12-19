using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Phew.Core.Models;
using Phew.Core.Services;
using Phew.Infrastructure.Data;
using Phew.Infrastructure.Push;
using Phew.Infrastructure.Services;

namespace Phew.Infrastructure.Backup;

/// <summary>
/// Server-controlled, staged disaster-recovery restore coordinator.
/// Runs independently of browser HTTP requests so clients can disconnect and reconnect cleanly,
/// creates and verifies a mandatory safety backup before touching live data, blocks concurrent writes
/// using existing application locks + HTTP write gate, and verifies rollback on failure.
/// </summary>
public sealed class RestoreCoordinator
{
    private readonly DisasterRecoveryBackupOptions _options;
    private readonly BackupCoordinator _backupCoordinator;
    private readonly IDbContextFactory<AppDbContext> _dbFactory;
    private readonly TimeProvider _timeProvider;
    private readonly ILogger<RestoreCoordinator> _logger;
    private readonly IVapidKeyProvider? _vapidKeyProvider;
    private readonly ShoppingListNotifier? _shoppingListNotifier;
    private readonly CalendarNotifier? _calendarNotifier;
    private readonly TodoNotifier? _todoNotifier;
    private readonly FamilyMemberNotifier? _familyMemberNotifier;
    private readonly RecipeRatingNotifier? _recipeRatingNotifier;

    private readonly object _stateGate = new();
    private RestoreJobStatusDto? _currentJob;
    private volatile bool _isWriteBlocked;
    private Task? _runningTask;

    /// <summary>
    /// Optional test hook invoked at the start of a stage (by stage key) to test failure/rollback
    /// or pause to observe in-progress reconnection.
    /// </summary>
    internal Func<string, CancellationToken, Task>? StageTestHook { get; set; }

    public RestoreCoordinator(
        IOptions<DisasterRecoveryBackupOptions> options,
        BackupCoordinator backupCoordinator,
        IDbContextFactory<AppDbContext> dbFactory,
        TimeProvider timeProvider,
        ILogger<RestoreCoordinator> logger,
        IVapidKeyProvider? vapidKeyProvider = null,
        ShoppingListNotifier? shoppingListNotifier = null,
        CalendarNotifier? calendarNotifier = null,
        TodoNotifier? todoNotifier = null,
        FamilyMemberNotifier? familyMemberNotifier = null,
        RecipeRatingNotifier? recipeRatingNotifier = null)
    {
        _options = options.Value;
        _backupCoordinator = backupCoordinator;
        _dbFactory = dbFactory;
        _timeProvider = timeProvider;
        _logger = logger;
        _vapidKeyProvider = vapidKeyProvider;
        _shoppingListNotifier = shoppingListNotifier;
        _calendarNotifier = calendarNotifier;
        _todoNotifier = todoNotifier;
        _familyMemberNotifier = familyMemberNotifier;
        _recipeRatingNotifier = recipeRatingNotifier;
    }

    public const string PendingRestoreFile = ".restore-pending";

    public bool IsWriteBlocked => _isWriteBlocked;

    public bool IsRestoreRunning
    {
        get
        {
            lock (_stateGate)
            {
                return _currentJob is { State: RestoreOperationState.Running };
            }
        }
    }

    public RestoreJobStatusDto? GetStatus()
    {
        lock (_stateGate)
        {
            return _currentJob == null ? null : CloneStatus(_currentJob);
        }
    }

    /// <summary>
    /// Starts a server-controlled restore operation in the background.
    /// Returns immediately with the initial job status.
    /// </summary>
    public (bool Started, bool AlreadyRunning, string? ErrorMessage, RestoreJobStatusDto? Status) StartRestore(
        string backupId,
        DateTimeOffset? backupCreatedAtUtc = null,
        string? backupStorageLabel = null,
        CancellationToken serverStoppingToken = default)
    {
        if (string.IsNullOrWhiteSpace(backupId))
        {
            return (false, false, "Ingen säkerhetskopia valdes.", null);
        }

        lock (_stateGate)
        {
            if (_currentJob is { State: RestoreOperationState.Running })
            {
                return (false, true, "En återställning pågår redan.", CloneStatus(_currentJob));
            }

            if (_isWriteBlocked || !_backupCoordinator.TryBeginRestore())
                return (false, true, "Säkerhetskopiering pågår eller återställning är spärrad.", GetStatus());

            var nowUtc = _timeProvider.GetUtcNow();
            var stages = CreateInitialStages();
            _currentJob = new RestoreJobStatusDto
            {
                OperationId = Guid.NewGuid().ToString("N")[..12],
                BackupId = backupId,
                BackupCreatedAtUtc = backupCreatedAtUtc,
                BackupStorageLabel = backupStorageLabel ?? string.Empty,
                State = RestoreOperationState.Running,
                StartedAtUtc = nowUtc,
                CompletedStages = 0,
                TotalStages = stages.Count,
                CurrentStageTitle = stages[0].Title,
                Stages = stages
            };

            var snapshot = CloneStatus(_currentJob);
            _runningTask = Task.Run(() => ExecuteRestoreAsync(backupId, serverStoppingToken));
            return (true, false, null, snapshot);
        }
    }

    /// <summary>
    /// Awaits the currently running restore task (intended for tests).
    /// </summary>
    internal Task WaitForCurrentRestoreAsync()
    {
        Task? task;
        lock (_stateGate)
        {
            task = _runningTask;
        }
        return task ?? Task.CompletedTask;
    }

    private async Task ExecuteRestoreAsync(string backupId, CancellationToken cancellationToken)
    {
        var stagingDir = Path.Combine(Path.GetTempPath(), $"phew_restore_stage_{Guid.NewGuid():N}");
        var pending = Path.Combine(_options.DataPath, PendingRestoreFile);
        var rollbackDir = Path.Combine(_options.DataPath, $"phew_restore_rollback_{Guid.NewGuid():N}");
        var liveSwapStarted = false;
        var verifiedRestore = false;
        var safeToResume = true;
        var rollbackHashes = new Dictionary<string, string>(StringComparer.Ordinal);

        try
        {
            // Stage 1: Verify the selected backup
            BeginStage("verify_backup", "Verifierar arkiv, kontrollsummor och databasintegritet...");
            if (StageTestHook != null) await StageTestHook("verify_backup", cancellationToken);

            var (resolved, resolveError) = await _backupCoordinator.ResolveAndVerifyForRestoreAsync(backupId, cancellationToken);
            if (resolved == null || !resolved.Verification.IsVerified || resolved.Verification.Manifest == null)
            {
                FailStage("verify_backup", resolveError ?? "Vald säkerhetskopia är skadad eller saknas.");
                FinishFailed(
                    resolveError ?? "Vald säkerhetskopia kunde inte verifieras. Återställningen avbröts.",
                    rollbackSucceeded: null,
                    recoveryMessage: "Nuvarande data har inte ändrats.");
                return;
            }

            UpdateBackupMetadata(
                resolved.Verification.Manifest.CreatedAtUtc,
                BackupStorageLabels.ToLabel(resolved.SourceDestination));
            CompleteStage("verify_backup", $"Verifierad ({BackupStorageLabels.ToLabel(resolved.SourceDestination)}).");

            // Stage 2: Create and verify fresh safety backup of current state
            BeginStage("safety_backup", "Skapar och verifierar en säkerhetskopia av nuvarande data...");
            if (StageTestHook != null) await StageTestHook("safety_backup", cancellationToken);

            _isWriteBlocked = true;
            var safetyResult = await _backupCoordinator.CreateSafetyBackupUnderLockAsync(cancellationToken);
            if (!safetyResult.Success || string.IsNullOrWhiteSpace(safetyResult.BackupId))
            {
                var err = safetyResult.ErrorMessage ?? "Kunde inte skapa en verifierad säkerhetskopia av nuvarande data.";
                FailStage("safety_backup", err);
                FinishFailed(
                    $"Återställningen avbröts eftersom säkerhetskopian av nuvarande data inte kunde skapas och verifieras: {err}",
                    rollbackSucceeded: null,
                    recoveryMessage: "Nuvarande data har inte ändrats.");
                return;
            }

            SetSafetyBackupId(safetyResult.BackupId);
            CompleteStage("safety_backup", $"Sparad och verifierad ({safetyResult.StorageLabel}).");

            // Stage 3: Stage database and required files from the verified archive
            BeginStage("stage_files", "Packar upp och förbereder databas, bilder och nycklar...");
            if (StageTestHook != null) await StageTestHook("stage_files", cancellationToken);

            Directory.CreateDirectory(stagingDir);
            var staged = await BackupArchiveBuilder.VerifyAndStageAsync(
                resolved.ArchivePath, stagingDir, resolved.Verification.ArchiveSha256, cancellationToken);
            if (!staged.IsVerified)
            {
                var err = staged.ErrorMessage ?? "Den förberedda databasen klarade inte integritetskontrollen.";
                FailStage("stage_files", err);
                FinishFailed(
                    $"Återställningen avbröts vid förberedelse av filer: {err}",
                    rollbackSucceeded: null,
                    recoveryMessage: "Nuvarande data har inte ändrats.");
                return;
            }

            CompleteStage("stage_files", "Databas och filer förberedda.");

            // Stage 4: Restore database and persistent files (under write gate + existing service locks)
            BeginStage("restore_data", "Ersätter databas, bilder och nycklar...");
            if (StageTestHook != null) await StageTestHook("restore_data", cancellationToken);

            var todoLocked = false;
            var shoppingLocked = false;
            var familyLocked = false;
            var ratingLocked = false;

            try
            {
                // Acquire existing application write locks in deterministic order
                await TodoService.AcquireWriteLockAsync(cancellationToken);
                todoLocked = true;
                await ShoppingListService.AcquireWriteLockAsync(cancellationToken);
                shoppingLocked = true;
                await FamilyMemberService.AcquireWriteLockAsync(cancellationToken);
                familyLocked = true;
                await RecipeRatingService.AcquireWriteLockAsync(cancellationToken);
                ratingLocked = true;

                // Flush and release SQLite connection pools before swapping live files
                SqliteConnection.ClearAllPools();

                // Snapshot current live state into rollback directory before modifying anything
                Directory.CreateDirectory(rollbackDir);
                BackupArchiveBuilder.ApplyRestrictedDirectoryPermissions(rollbackDir);
                await BackupLiveStateToRollbackDirAsync(_options.DataPath, rollbackDir, cancellationToken);
                foreach (var file in Directory.EnumerateFiles(rollbackDir, "*", SearchOption.AllDirectories))
                {
                    if (Path.GetRelativePath(rollbackDir, file).Replace('\\', '/') is "database/phew.db-shm" or "database/phew.db-wal") continue;
                    rollbackHashes.Add(file, await BackupArchiveBuilder.ComputeFileSha256Async(file, cancellationToken));
                }
                await File.WriteAllTextAsync(pending, rollbackDir, cancellationToken);
                safeToResume = false;
                liveSwapStarted = true;

                // Swap live database, images, and keys from staging
                ApplyStagedStateToLive(_options.DataPath, stagingDir);
                CompleteStage("restore_data", "Databas och filer återställda.");

                // Stage 5: Verify restored database and files
                BeginStage("verify_restored", "Kontrollerar den återställda databasen och filerna...");
                if (StageTestHook != null) await StageTestHook("verify_restored", cancellationToken);

                var liveDbPath = Path.Combine(_options.DataPath, "phew.db");
                var (restoredOk, restoredErr) = await BackupArchiveBuilder.CheckSqliteIntegrityAsync(liveDbPath, cancellationToken);
                if (!restoredOk)
                {
                    throw new InvalidOperationException(restoredErr ?? "Den återställda databasen klarade inte integritetskontrollen.");
                }

                await VerifyRestoredFilesMatchStagingAsync(_options.DataPath, stagingDir);
                CompleteStage("verify_restored", "Databas och filer verifierade.");

                // Stage 6: Complete restoration and perform application reinitialization
                BeginStage("reinitialize", "Initierar om applikationen och uppdaterar synkronisering...");
                if (StageTestHook != null) await StageTestHook("reinitialize", cancellationToken);

                await using (var db = await _dbFactory.CreateDbContextAsync(cancellationToken))
                {
                    await DbInitializer.InitializeAsync(db, _logger, _options.DataPath, cancellationToken);
                    await ScheduleReminderService.ExpireRestoredAsync(db, _timeProvider.GetUtcNow(), cancellationToken);
                    await ShoppingListSyncStateHelper.RotateSyncEpochAsync(db, _timeProvider, cancellationToken);
                }

                _vapidKeyProvider?.ResetCache();
                CompleteStage("reinitialize", "PHEW! har återställts och är redo att användas.");

                File.Delete(pending);
                verifiedRestore = safeToResume = true;
                FinishSucceeded();
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Återställning av säkerhetskopia {BackupId} misslyckades under skrivfasen.", backupId);
                MarkCurrentInProgressStageFailed(ex.Message);

                bool? rollbackOk = null;
                string recoveryMsg;

                if (liveSwapStarted)
                {
                    rollbackOk = await TryRollbackLiveStateAsync(_options.DataPath, rollbackDir, pending, rollbackHashes);
                    safeToResume = rollbackOk.Value;
                    recoveryMsg = rollbackOk == true
                        ? "Tidigare data har återställts automatiskt och verifierats."
                        : "KRITISKT: Automatisk återgång kunde inte verifieras. Skrivningar är spärrade. Manuell kontroll krävs.";
                }
                else
                {
                    recoveryMsg = "Nuvarande data har inte ändrats.";
                }

                FinishFailed(
                    $"Återställningen misslyckades: {ex.Message}",
                    rollbackSucceeded: rollbackOk,
                    recoveryMessage: recoveryMsg);
                return;
            }
            finally
            {
                if (ratingLocked) RecipeRatingService.ReleaseWriteLock();
                if (familyLocked) FamilyMemberService.ReleaseWriteLock();
                if (shoppingLocked) ShoppingListService.ReleaseWriteLock();
                if (todoLocked) TodoService.ReleaseWriteLock();
            }

            // Notify connected clients outside locks so SSE clients reload fresh restored data
            NotifyAllClients();
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Oväntat fel vid återställning av {BackupId}.", backupId);
            MarkCurrentInProgressStageFailed(ex.Message);
            FinishFailed(
                $"Återställningen avbröts oväntat: {ex.Message}",
                rollbackSucceeded: null,
                recoveryMessage: "Nuvarande data har inte ändrats.");
        }
        finally
        {
            TryDeleteDirectoryQuietly(stagingDir);
            if (verifiedRestore) TryDeleteDirectoryQuietly(rollbackDir);
            else if (Directory.Exists(rollbackDir))
                _logger.LogWarning("Återställningsunderlag sparat i {RollbackDir}.", rollbackDir);
            _isWriteBlocked = !safeToResume;
            _backupCoordinator.EndRestore(safeToResume);
        }
    }

    private static async Task BackupLiveStateToRollbackDirAsync(string dataPath, string rollbackDir, CancellationToken ct)
    {
        var rbDbDir = Directory.CreateDirectory(Path.Combine(rollbackDir, "database"));
        var snapshot = Path.Combine(rbDbDir.FullName, "phew.db");
        await BackupArchiveBuilder.CreateOnlineSqliteSnapshotAsync(Path.Combine(dataPath, "phew.db"), snapshot, ct);
        var (ok, error) = await BackupArchiveBuilder.CheckSqliteIntegrityAsync(snapshot, ct);
        if (!ok) throw new InvalidDataException(error);

        CopyDirectoryContents(Path.Combine(dataPath, "images"), Path.Combine(rollbackDir, "images"));
        CopyDirectoryContents(Path.Combine(dataPath, "keys"), Path.Combine(rollbackDir, "keys"));
    }

    private static void ApplyStagedStateToLive(string dataPath, string stagingDir)
    {
        var liveDb = Path.Combine(dataPath, "phew.db");
        var stagedDb = Path.Combine(stagingDir, "database", "phew.db");

        // Remove stale WAL/SHM sidecar files before replacing phew.db
        File.Delete(liveDb + "-wal");
        File.Delete(liveDb + "-shm");

        File.Copy(stagedDb, liveDb, overwrite: true);
        BackupArchiveBuilder.ApplyRestrictedFilePermissions(liveDb);

        // Replace images/ cleanly (ensure images/recipes exists even if backup had no images)
        var liveImages = Path.Combine(dataPath, "images");
        ReplaceDirectoryContents(Path.Combine(stagingDir, "images"), liveImages);
        Directory.CreateDirectory(Path.Combine(liveImages, "recipes"));

        // Replace keys/ cleanly
        var liveKeys = Path.Combine(dataPath, "keys");
        ReplaceDirectoryContents(Path.Combine(stagingDir, "keys"), liveKeys);
        Directory.CreateDirectory(liveKeys);
    }

    private static async Task VerifyRestoredFilesMatchStagingAsync(string dataPath, string stagingDir)
    {
        foreach (var sub in new[] { "images", "keys" })
        {
            var stagedSub = Path.Combine(stagingDir, sub);
            if (!Directory.Exists(stagedSub)) continue;

            var liveSub = Path.Combine(dataPath, sub);
            foreach (var stagedFile in Directory.EnumerateFiles(stagedSub, "*", SearchOption.AllDirectories))
            {
                var rel = Path.GetRelativePath(stagedSub, stagedFile);
                var liveFile = Path.Combine(liveSub, rel);
                if (!File.Exists(liveFile) || await BackupArchiveBuilder.ComputeFileSha256Async(liveFile) !=
                    await BackupArchiveBuilder.ComputeFileSha256Async(stagedFile))
                {
                    throw new InvalidOperationException($"Återställd fil saknas eller avviker: '{sub}/{rel}'.");
                }
            }
        }
    }

    private async Task<bool> TryRollbackLiveStateAsync(string dataPath, string rollbackDir, string pending,
        Dictionary<string, string> rollbackHashes)
    {
        try
        {
            SqliteConnection.ClearAllPools();

            var liveDb = Path.Combine(dataPath, "phew.db");
            var rbDb = Path.Combine(rollbackDir, "database", "phew.db");
            foreach (var (file, hash) in rollbackHashes)
                if (await BackupArchiveBuilder.ComputeFileSha256Async(file) != hash)
                    throw new InvalidDataException("Återställningsunderlaget har ändrats.");
            var (valid, error) = await BackupArchiveBuilder.CheckSqliteIntegrityAsync(rbDb);
            if (!valid) throw new InvalidDataException(error);
            File.Delete(liveDb + "-wal");
            File.Delete(liveDb + "-shm");
            File.Copy(rbDb, liveDb, overwrite: true);
            if (await BackupArchiveBuilder.ComputeFileSha256Async(rbDb) != await BackupArchiveBuilder.ComputeFileSha256Async(liveDb))
                throw new InvalidDataException("Felaktig databaskopia vid återgång.");

            var liveImages = Path.Combine(dataPath, "images");
            ReplaceDirectoryContents(Path.Combine(rollbackDir, "images"), liveImages);
            Directory.CreateDirectory(Path.Combine(liveImages, "recipes"));

            var liveKeys = Path.Combine(dataPath, "keys");
            ReplaceDirectoryContents(Path.Combine(rollbackDir, "keys"), liveKeys);
            Directory.CreateDirectory(liveKeys);

            await VerifyRestoredFilesMatchStagingAsync(dataPath, rollbackDir);
            var (ok, liveError) = await BackupArchiveBuilder.CheckSqliteIntegrityAsync(liveDb);
            if (!ok) throw new InvalidDataException(liveError);
            _vapidKeyProvider?.ResetCache();
            File.Delete(pending);
            return true;
        }
        catch (Exception ex)
        {
            _logger.LogCritical(ex, "Rollback av live-data misslyckades efter avbruten återställning.");
            return false;
        }
    }

    private void NotifyAllClients()
    {
        try { _shoppingListNotifier?.NotifyChanged(); } catch { }
        try { _calendarNotifier?.NotifyChanged(); } catch { }
        try { _todoNotifier?.NotifyChanged(); } catch { }
        try { _familyMemberNotifier?.NotifyChanged(); } catch { }
        try { _recipeRatingNotifier?.NotifyChanged(); } catch { }
    }

    private static List<RestoreStageDto> CreateInitialStages() =>
    [
        new() { Order = 1, Key = "verify_backup", Title = "Verifierar säkerhetskopian" },
        new() { Order = 2, Key = "safety_backup", Title = "Skapar säkerhetskopia av nuvarande data" },
        new() { Order = 3, Key = "stage_files", Title = "Förbereder databas och filer" },
        new() { Order = 4, Key = "restore_data", Title = "Återställer databas och filer" },
        new() { Order = 5, Key = "verify_restored", Title = "Kontrollerar återställd data" },
        new() { Order = 6, Key = "reinitialize", Title = "Slutför och laddar om PHEW!" }
    ];

    private void BeginStage(string key, string? detail = null)
    {
        lock (_stateGate)
        {
            if (_currentJob == null) return;
            var stage = _currentJob.Stages.FirstOrDefault(s => s.Key == key);
            if (stage == null) return;
            stage.State = RestoreStageState.InProgress;
            stage.Detail = detail;
            stage.StartedAtUtc = _timeProvider.GetUtcNow();
            _currentJob.CurrentStageTitle = stage.Title;
        }
    }

    private void CompleteStage(string key, string? detail = null)
    {
        lock (_stateGate)
        {
            if (_currentJob == null) return;
            var stage = _currentJob.Stages.FirstOrDefault(s => s.Key == key);
            if (stage == null) return;
            stage.State = RestoreStageState.Completed;
            stage.Detail = detail;
            stage.CompletedAtUtc = _timeProvider.GetUtcNow();
            _currentJob.CompletedStages = _currentJob.Stages.Count(s => s.State == RestoreStageState.Completed);
        }
    }

    private void FailStage(string key, string detail)
    {
        lock (_stateGate)
        {
            if (_currentJob == null) return;
            var stage = _currentJob.Stages.FirstOrDefault(s => s.Key == key);
            if (stage == null) return;
            stage.State = RestoreStageState.Failed;
            stage.Detail = detail;
            stage.CompletedAtUtc = _timeProvider.GetUtcNow();
        }
    }

    private void MarkCurrentInProgressStageFailed(string detail)
    {
        lock (_stateGate)
        {
            if (_currentJob == null) return;
            var stage = _currentJob.Stages.FirstOrDefault(s => s.State == RestoreStageState.InProgress);
            if (stage != null)
            {
                stage.State = RestoreStageState.Failed;
                stage.Detail = detail;
                stage.CompletedAtUtc = _timeProvider.GetUtcNow();
            }
        }
    }

    private void UpdateBackupMetadata(DateTimeOffset createdAtUtc, string storageLabel)
    {
        lock (_stateGate)
        {
            if (_currentJob == null) return;
            _currentJob.BackupCreatedAtUtc = createdAtUtc;
            if (string.IsNullOrWhiteSpace(_currentJob.BackupStorageLabel))
            {
                _currentJob.BackupStorageLabel = storageLabel;
            }
        }
    }

    private void SetSafetyBackupId(string safetyBackupId)
    {
        lock (_stateGate)
        {
            if (_currentJob == null) return;
            _currentJob.SafetyBackupId = safetyBackupId;
        }
    }

    private void FinishSucceeded()
    {
        lock (_stateGate)
        {
            if (_currentJob == null) return;
            _currentJob.State = RestoreOperationState.Succeeded;
            _currentJob.CompletedAtUtc = _timeProvider.GetUtcNow();
            _currentJob.CompletedStages = _currentJob.TotalStages;
            _currentJob.CurrentStageTitle = "Återställning slutförd";
            _currentJob.RecoveryStatusMessage = "PHEW! har återställts och verifierats.";
        }
    }

    private void FinishFailed(string errorMessage, bool? rollbackSucceeded, string recoveryMessage)
    {
        lock (_stateGate)
        {
            if (_currentJob == null) return;
            _currentJob.State = RestoreOperationState.Failed;
            _currentJob.CompletedAtUtc = _timeProvider.GetUtcNow();
            _currentJob.ErrorMessage = errorMessage;
            _currentJob.RollbackSucceeded = rollbackSucceeded;
            _currentJob.RecoveryStatusMessage = recoveryMessage;
        }
    }

    private static RestoreJobStatusDto CloneStatus(RestoreJobStatusDto src) => new()
    {
        OperationId = src.OperationId,
        BackupId = src.BackupId,
        BackupCreatedAtUtc = src.BackupCreatedAtUtc,
        BackupStorageLabel = src.BackupStorageLabel,
        State = src.State,
        StartedAtUtc = src.StartedAtUtc,
        CompletedAtUtc = src.CompletedAtUtc,
        CompletedStages = src.CompletedStages,
        TotalStages = src.TotalStages,
        CurrentStageTitle = src.CurrentStageTitle,
        SafetyBackupId = src.SafetyBackupId,
        ErrorMessage = src.ErrorMessage,
        RollbackSucceeded = src.RollbackSucceeded,
        RecoveryStatusMessage = src.RecoveryStatusMessage,
        Stages = src.Stages.Select(s => new RestoreStageDto
        {
            Order = s.Order,
            Key = s.Key,
            Title = s.Title,
            State = s.State,
            Detail = s.Detail,
            StartedAtUtc = s.StartedAtUtc,
            CompletedAtUtc = s.CompletedAtUtc
        }).ToList()
    };

    private static void CopyDirectoryContents(string sourceDir, string destDir)
    {
        if (!Directory.Exists(sourceDir)) return;
        Directory.CreateDirectory(destDir);

        foreach (var file in Directory.EnumerateFiles(sourceDir, "*", SearchOption.AllDirectories))
        {
            var rel = Path.GetRelativePath(sourceDir, file);
            var target = Path.Combine(destDir, rel);
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.Copy(file, target, overwrite: true);
        }
    }

    private static void ReplaceDirectoryContents(string sourceDir, string targetDir)
    {
        Directory.CreateDirectory(targetDir);

        foreach (var existingFile in Directory.EnumerateFiles(targetDir, "*", SearchOption.AllDirectories))
        {
            File.Delete(existingFile);
        }

        foreach (var existingDir in Directory.EnumerateDirectories(targetDir))
        {
            Directory.Delete(existingDir, recursive: true);
        }

        CopyDirectoryContents(sourceDir, targetDir);
    }

    private static void TryDeleteDirectoryQuietly(string path)
    {
        try { if (Directory.Exists(path)) Directory.Delete(path, recursive: true); } catch { }
    }
}
