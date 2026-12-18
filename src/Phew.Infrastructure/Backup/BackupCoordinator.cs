using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Phew.Core.Models;
using Phew.Core.Services;

namespace Phew.Infrastructure.Backup;

public sealed record ResolvedBackupArchive(
    string BackupId,
    string ArchivePath,
    BackupStorageLocation SourceDestination,
    BackupVerificationResult Verification);

/// <summary>
/// Coordinates backup creation, dual-destination atomic storage, independent verification,
/// independent GFS retention, and deduplicated restore-point discovery.
/// </summary>
public sealed class BackupCoordinator
{
    private readonly DisasterRecoveryBackupOptions _options;
    private readonly BackupArchiveBuilder _archiveBuilder;
    private readonly IExternalMountVerifier _mountVerifier;
    private readonly TimeProvider _timeProvider;
    private readonly ILogger<BackupCoordinator> _logger;
    private readonly SemaphoreSlim _backupLock = new(1, 1);

    private readonly object _statusGate = new();
    private DateTimeOffset? _lastBackupUtc;
    private bool? _lastBackupSucceeded;
    private string? _lastBackupMessage;

    /// <summary>
    /// Optional test hook invoked before writing to a destination ("local" or "external")
    /// to simulate independent destination failures in automated tests.
    /// </summary>
    internal Action<string>? BeforeDestinationWriteTestHook { get; set; }

    public BackupCoordinator(
        IOptions<DisasterRecoveryBackupOptions> options,
        BackupArchiveBuilder archiveBuilder,
        IExternalMountVerifier mountVerifier,
        TimeProvider timeProvider,
        ILogger<BackupCoordinator> logger)
    {
        _options = options.Value;
        _archiveBuilder = archiveBuilder;
        _mountVerifier = mountVerifier;
        _timeProvider = timeProvider;
        _logger = logger;
    }

    private volatile bool _restoreActive;
    internal Action? BeforeRetentionRescanTestHook { get; set; }

    internal bool TryBeginRestore()
    {
        if (!_backupLock.Wait(0)) return false;
        _restoreActive = true;
        return true;
    }

    internal void EndRestore(bool safeToResume)
    {
        _restoreActive = !safeToResume;
        _backupLock.Release();
    }

    internal Task<BackupRunResultDto> CreateSafetyBackupUnderLockAsync(CancellationToken ct) =>
        CreateBackupCoreAsync(BackupTrigger.PreRestoreSafety, ct);

    public async Task<BackupRunResultDto> CreateBackupAsync(
        BackupTrigger trigger = BackupTrigger.Manual,
        CancellationToken cancellationToken = default)
    {
        if (_restoreActive) return new() { ErrorMessage = "Återställning eller manuell återställningskontroll pågår." };
        await _backupLock.WaitAsync(cancellationToken);
        try
        {
            if (_restoreActive) return new() { ErrorMessage = "Säkerhetskopiering spärrad efter återställningsfel." };
            return await CreateBackupCoreAsync(trigger, cancellationToken);
        }
        finally
        {
            _backupLock.Release();
        }
    }

    public async Task<BackupOverviewDto> GetOverviewAsync(
        RestoreJobStatusDto? activeRestore = null,
        CancellationToken cancellationToken = default)
    {
        var localEntries = new Dictionary<string, ScannedArchive>(StringComparer.Ordinal);
        var localAvailable = false;
        string localStatusMsg;

        try
        {
            Directory.CreateDirectory(_options.LocalPath);
            BackupArchiveBuilder.ApplyRestrictedDirectoryPermissions(_options.LocalPath);
            localAvailable = true;
            localStatusMsg = "Tillgänglig";
            await ScanDestinationAsync(_options.LocalPath, localEntries, cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogWarning(ex, "Lokal lagring ({LocalPath}) är inte tillgänglig.", _options.LocalPath);
            localStatusMsg = "Ej åtkomlig";
        }

        var externalCheck = _mountVerifier.CheckExternalDestination(_options);
        var externalEntries = new Dictionary<string, ScannedArchive>(StringComparer.Ordinal);
        if (externalCheck.IsAvailable && !string.IsNullOrWhiteSpace(_options.ExternalPath))
        {
            try
            {
                await ScanDestinationAsync(_options.ExternalPath, externalEntries, cancellationToken);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _logger.LogWarning(ex, "Kunde inte läsa extern lagring ({ExternalPath}).", _options.ExternalPath);
                externalCheck = new ExternalMountCheckResult(true, false, "Ej åtkomlig");
            }
        }

        // Deduplicate by BackupId across destinations.
        var allIds = new HashSet<string>(localEntries.Keys, StringComparer.Ordinal);
        allIds.UnionWith(externalEntries.Keys);

        var restorePoints = new List<BackupRestorePointDto>();
        foreach (var id in allIds)
        {
            localEntries.TryGetValue(id, out var local);
            externalEntries.TryGetValue(id, out var external);

            var localVerified = local is { IsVerified: true };
            var externalVerified = external is { IsVerified: true };

            BackupStorageLocation storageLocation;
            bool isVerified;
            string? verificationError = null;
            ScannedArchive primary;

            if (localVerified && externalVerified)
            {
                storageLocation = BackupStorageLocation.Both;
                isVerified = true;
                primary = local!;
            }
            else if (localVerified)
            {
                storageLocation = BackupStorageLocation.Local;
                isVerified = true;
                primary = local!;
            }
            else if (externalVerified)
            {
                storageLocation = BackupStorageLocation.External;
                isVerified = true;
                primary = external!;
            }
            else
            {
                // Unverified or damaged everywhere it exists
                isVerified = false;
                storageLocation = (local != null && external != null)
                    ? BackupStorageLocation.Both
                    : local != null
                        ? BackupStorageLocation.Local
                        : BackupStorageLocation.External;
                primary = local ?? external!;
                verificationError = primary.VerificationError ?? "Säkerhetskopian kunde inte verifieras.";
            }

            var manifest = primary.Manifest;
            restorePoints.Add(new BackupRestorePointDto
            {
                BackupId = id,
                CreatedAtUtc = manifest?.CreatedAtUtc ?? primary.FallbackTimestampUtc,
                SizeBytes = primary.ArchiveSizeBytes,
                Generation = manifest?.Generation ?? BackupGeneration.Daily,
                Generations = manifest?.Generations is { Count: > 0 }
                    ? manifest.Generations
                    : new List<BackupGeneration> { manifest?.Generation ?? BackupGeneration.Daily },
                Trigger = manifest?.Trigger ?? BackupTrigger.Scheduled,
                IsSafetyBackup = manifest?.IsSafetyBackup ?? false,
                IsVerified = isVerified,
                VerificationError = verificationError,
                StorageLocation = storageLocation,
                StorageLabel = BackupStorageLabels.ToLabel(storageLocation),
                Components = manifest?.Components ?? new List<string>(),
                ApplicationVersion = manifest?.ApplicationVersion ?? string.Empty,
                FormatVersion = manifest?.FormatVersion ?? 0
            });
        }

        restorePoints.Sort((a, b) =>
        {
            var cmp = b.CreatedAtUtc.CompareTo(a.CreatedAtUtc);
            return cmp != 0 ? cmp : StringComparer.Ordinal.Compare(b.BackupId, a.BackupId);
        });

        var tz = _options.GetResolvedTimeZone();
        var schedTime = _options.GetParsedScheduleTime();
        var nextRunUtc = _options.EnableScheduledBackups
            ? BackupRetentionPolicy.GetNextScheduledRunUtc(_timeProvider.GetUtcNow(), schedTime, tz)
            : (DateTimeOffset?)null;

        DateTimeOffset? lastBackupUtc;
        bool? lastBackupSucceeded;
        string? lastBackupMessage;
        lock (_statusGate)
        {
            lastBackupUtc = _lastBackupUtc ?? restorePoints.FirstOrDefault(r => r.IsVerified)?.CreatedAtUtc;
            lastBackupSucceeded = _lastBackupSucceeded ?? (restorePoints.Any(r => r.IsVerified) ? true : null);
            lastBackupMessage = _lastBackupMessage;
        }

        return new BackupOverviewDto
        {
            LocalDestination = new DestinationStatusDto
            {
                DestinationId = "local",
                DisplayName = BackupStorageLabels.Local,
                IsConfigured = true,
                IsAvailable = localAvailable,
                VerifiedBackupCount = localEntries.Values.Count(e => e.IsVerified),
                UnverifiedBackupCount = localEntries.Values.Count(e => !e.IsVerified),
                StatusMessage = localStatusMsg
            },
            ExternalDestination = new DestinationStatusDto
            {
                DestinationId = "external",
                DisplayName = BackupStorageLabels.External,
                IsConfigured = externalCheck.IsConfigured,
                IsAvailable = externalCheck.IsAvailable,
                VerifiedBackupCount = externalEntries.Values.Count(e => e.IsVerified),
                UnverifiedBackupCount = externalEntries.Values.Count(e => !e.IsVerified),
                StatusMessage = externalCheck.StatusMessage
            },
            Schedule = new BackupScheduleInfoDto
            {
                Enabled = _options.EnableScheduledBackups,
                ScheduleTime = schedTime.ToString("HH:mm"),
                TimeZone = _options.TimeZone,
                NextRunUtc = nextRunUtc,
                LastBackupUtc = lastBackupUtc,
                LastBackupSucceeded = lastBackupSucceeded,
                LastBackupMessage = lastBackupMessage,
                DailyRetentionCount = _options.DailyRetentionCount,
                WeeklyRetentionCount = _options.WeeklyRetentionCount,
                MonthlyRetentionCount = _options.MonthlyRetentionCount
            },
            RestorePoints = restorePoints,
            ActiveRestore = activeRestore
        };
    }

    /// <summary>
    /// Locates and fully verifies a copy of <paramref name="backupId"/> for restoration.
    /// Prefers Local storage for speed and falls back to External storage if Local is missing or damaged.
    /// </summary>
    public async Task<(ResolvedBackupArchive? Archive, string? ErrorMessage)> ResolveAndVerifyForRestoreAsync(
        string backupId,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(backupId) ||
            backupId.Contains("..") ||
            backupId.Contains('/') ||
            backupId.Contains('\\'))
        {
            return (null, "Ogiltigt säkerhetskopie-ID.");
        }

        var fileName = BackupArchiveBuilder.GetArchiveFileName(backupId);
        var errors = new List<string>();

        // 1. Try Local storage
        var localArchive = Path.Combine(_options.LocalPath, fileName);
        if (File.Exists(localArchive))
        {
            var verification = await _archiveBuilder.VerifyArchiveAsync(localArchive, cancellationToken);
            if (verification.IsVerified && verification.Manifest?.BackupId == backupId)
            {
                return (new ResolvedBackupArchive(backupId, localArchive, BackupStorageLocation.Local, verification), null);
            }
            errors.Add($"{BackupStorageLabels.Local}: {verification.ErrorMessage ?? "ogiltig säkerhetskopia"}");
        }

        // 2. Try External storage (only if genuinely mounted & available)
        var extCheck = _mountVerifier.CheckExternalDestination(_options);
        if (extCheck.IsAvailable && !string.IsNullOrWhiteSpace(_options.ExternalPath))
        {
            var externalArchive = Path.Combine(_options.ExternalPath, fileName);
            if (File.Exists(externalArchive))
            {
                var verification = await _archiveBuilder.VerifyArchiveAsync(externalArchive, cancellationToken);
                if (verification.IsVerified && verification.Manifest?.BackupId == backupId)
                {
                    return (new ResolvedBackupArchive(backupId, externalArchive, BackupStorageLocation.External, verification), null);
                }
                errors.Add($"{BackupStorageLabels.External}: {verification.ErrorMessage ?? "ogiltig säkerhetskopia"}");
            }
        }

        if (errors.Count > 0)
        {
            return (null, $"Vald säkerhetskopia kunde inte verifieras ({string.Join("; ", errors)}).");
        }

        return (null, "Vald säkerhetskopia hittades inte på någon tillgänglig lagringsplats.");
    }

    private async Task<BackupRunResultDto> CreateBackupCoreAsync(
        BackupTrigger trigger,
        CancellationToken cancellationToken)
    {
        var nowUtc = _timeProvider.GetUtcNow();
        var tz = _options.GetResolvedTimeZone();
        var backupId = BackupArchiveBuilder.GenerateBackupId(nowUtc);
        var archiveFileName = BackupArchiveBuilder.GetArchiveFileName(backupId);

        var tempStagingDir = Path.Combine(Path.GetTempPath(), $"phew_bk_stage_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempStagingDir);
        var stagingArchivePath = Path.Combine(tempStagingDir, archiveFileName);

        var localOutcome = new BackupDestinationRunOutcomeDto
        {
            DestinationId = "local",
            DisplayName = BackupStorageLabels.Local
        };
        var externalOutcome = new BackupDestinationRunOutcomeDto
        {
            DestinationId = "external",
            DisplayName = BackupStorageLabels.External
        };

        try
        {
            // 1. Build consistent online snapshot archive in temporary staging area
            var manifest = await _archiveBuilder.CreateArchiveAsync(
                _options.DataPath,
                stagingArchivePath,
                backupId,
                nowUtc,
                tz,
                trigger,
                cancellationToken);

            // 2. Verify staged archive before writing to any destination
            var stagedVerification = await _archiveBuilder.VerifyArchiveAsync(stagingArchivePath, cancellationToken);
            if (!stagedVerification.IsVerified)
            {
                var err = $"Säkerhetskopian kunde inte verifieras: {stagedVerification.ErrorMessage}";
                RecordLastStatus(nowUtc, false, err);
                return new BackupRunResultDto
                {
                    Success = false,
                    BackupId = backupId,
                    CreatedAtUtc = nowUtc,
                    Generation = manifest.Generation,
                    Generations = manifest.Generations,
                    Local = localOutcome,
                    External = externalOutcome,
                    ErrorMessage = err
                };
            }

            // 3. Independently store and verify at Local storage
            localOutcome = await StoreAtDestinationAsync(
                destinationId: "local",
                displayName: BackupStorageLabels.Local,
                destinationDir: _options.LocalPath,
                stagingArchivePath: stagingArchivePath,
                archiveFileName: archiveFileName,
                backupId: backupId,
                cancellationToken: cancellationToken);

            // 4. Independently store and verify at External storage (only if mounted and accessible)
            var extCheck = _mountVerifier.CheckExternalDestination(_options);
            if (!extCheck.IsAvailable || string.IsNullOrWhiteSpace(_options.ExternalPath))
            {
                externalOutcome = new BackupDestinationRunOutcomeDto
                {
                    DestinationId = "external",
                    DisplayName = BackupStorageLabels.External,
                    Attempted = false,
                    Succeeded = false,
                    SkippedUnavailable = true,
                    ErrorMessage = extCheck.StatusMessage
                };
                _logger.LogInformation(
                    "Hoppar över extern säkerhetskopiering och rensning ({Reason}).",
                    extCheck.StatusMessage);
            }
            else
            {
                externalOutcome = await StoreAtDestinationAsync(
                    destinationId: "external",
                    displayName: BackupStorageLabels.External,
                    destinationDir: _options.ExternalPath,
                    stagingArchivePath: stagingArchivePath,
                    archiveFileName: archiveFileName,
                    backupId: backupId,
                    cancellationToken: cancellationToken);
            }

            var storedAt = (localOutcome.Succeeded, externalOutcome.Succeeded) switch
            {
                (true, true) => BackupStorageLocation.Both,
                (true, false) => BackupStorageLocation.Local,
                (false, true) => BackupStorageLocation.External,
                _ => BackupStorageLocation.None
            };

            var overallSuccess = localOutcome.Succeeded || externalOutcome.Succeeded;
            string? summaryMessage = overallSuccess
                ? $"Säkerhetskopia skapad ({BackupStorageLabels.ToLabel(storedAt)})."
                : $"Säkerhetskopiering misslyckades på alla lagringsplatser. Lokal: {localOutcome.ErrorMessage ?? "okänt fel"}. Extern: {externalOutcome.ErrorMessage ?? "ej tillgänglig"}.";

            RecordLastStatus(nowUtc, overallSuccess, summaryMessage);

            return new BackupRunResultDto
            {
                Success = overallSuccess,
                BackupId = backupId,
                CreatedAtUtc = nowUtc,
                Generation = manifest.Generation,
                Generations = manifest.Generations,
                SizeBytes = stagedVerification.ArchiveSizeBytes,
                StoredAt = storedAt,
                StorageLabel = storedAt == BackupStorageLocation.None ? string.Empty : BackupStorageLabels.ToLabel(storedAt),
                Local = localOutcome,
                External = externalOutcome,
                ErrorMessage = overallSuccess ? null : summaryMessage
            };
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogError(ex, "Säkerhetskopiering misslyckades oväntat.");
            var err = $"Säkerhetskopiering misslyckades: {ex.Message}";
            RecordLastStatus(nowUtc, false, err);
            return new BackupRunResultDto
            {
                Success = false,
                BackupId = backupId,
                CreatedAtUtc = nowUtc,
                Local = localOutcome,
                External = externalOutcome,
                ErrorMessage = err
            };
        }
        finally
        {
            TryDeleteDirectoryQuietly(tempStagingDir);
        }
    }

    private async Task<BackupDestinationRunOutcomeDto> StoreAtDestinationAsync(
        string destinationId,
        string displayName,
        string destinationDir,
        string stagingArchivePath,
        string archiveFileName,
        string backupId,
        CancellationToken cancellationToken)
    {
        var outcome = new BackupDestinationRunOutcomeDto
        {
            DestinationId = destinationId,
            DisplayName = displayName,
            Attempted = true
        };

        var partPath = Path.Combine(destinationDir, $".tmp-{backupId}-{Guid.NewGuid():N}.zip.part");
        var finalPath = Path.Combine(destinationDir, archiveFileName);

        try
        {
            BeforeDestinationWriteTestHook?.Invoke(destinationId);

            Directory.CreateDirectory(destinationDir);
            BackupArchiveBuilder.ApplyRestrictedDirectoryPermissions(destinationDir);

            // Copy to .part file atomically
            await using (var src = new FileStream(stagingArchivePath, FileMode.Open, FileAccess.Read, FileShare.Read))
            await using (var dst = new FileStream(partPath, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                await src.CopyToAsync(dst, cancellationToken);
                await dst.FlushAsync(cancellationToken);
            }

            BackupArchiveBuilder.ApplyRestrictedFilePermissions(partPath);

            // Verify written copy at the destination before promoting to final filename
            var destVerification = await _archiveBuilder.VerifyArchiveAsync(partPath, cancellationToken);
            if (!destVerification.IsVerified)
            {
                TryDeleteFileQuietly(partPath);
                outcome.Succeeded = false;
                outcome.ErrorMessage = $"Verifiering vid {displayName} misslyckades: {destVerification.ErrorMessage}";
                return outcome;
            }

            // Atomic promote
            File.Move(partPath, finalPath, overwrite: false);
            await BackupArchiveBuilder.WriteSidecarMetaAsync(finalPath, destVerification, cancellationToken);

            outcome.Succeeded = true;
            _logger.LogInformation(
                "Säkerhetskopia {BackupId} sparad och verifierad på {Destination}.",
                backupId,
                displayName);

            // Run GFS retention independently for this destination
            if (destVerification.Manifest!.Trigger != BackupTrigger.PreRestoreSafety)
            {
                try
                {
                    outcome.PrunedCount = await ApplyRetentionAsync(destinationDir, destinationId == "external", backupId, cancellationToken);
                    CleanupStalePartFiles(destinationDir);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    _logger.LogWarning(ex, "Rensning avbruten för {Destination}.", displayName);
                }
            }
            return outcome;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            TryDeleteFileQuietly(partPath);
            _logger.LogError(ex, "Kunde inte spara säkerhetskopia {BackupId} till {Destination}.", backupId, displayName);
            outcome.Succeeded = false;
            outcome.ErrorMessage = ex.Message;
            return outcome;
        }
    }

    private async Task<int> ApplyRetentionAsync(string destinationDir, bool external, string newId, CancellationToken cancellationToken)
    {
        bool Available() => Directory.Exists(destinationDir) &&
            (!external || _mountVerifier.CheckExternalDestination(_options).IsAvailable);
        string[] ListArchives() => Directory.GetFiles(destinationDir, $"{BackupArchiveBuilder.ArchivePrefix}*.zip")
            .Order(StringComparer.Ordinal).ToArray();

        if (!Available() || _options.DailyRetentionCount <= 0 ||
            _options.WeeklyRetentionCount <= 0 || _options.MonthlyRetentionCount <= 0) return 0;

        var paths = ListArchives();
        if (paths.Length <= _options.DailyRetentionCount) return 0;

        // A display scan can repair metadata and merge IDs. Deletion requires an unambiguous,
        // complete inventory and independent verification of the on-disk files.
        var scanned = new Dictionary<string, (string ArchivePath, string Hash)>(StringComparer.Ordinal);
        var candidates = new List<BackupRetentionPolicy.RetentionCandidate>();
        foreach (var path in paths)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var meta = await BackupArchiveBuilder.TryReadFreshSidecarMetaAsync(path, cancellationToken);
            if (meta is not { IsVerified: true, Manifest: not null } || File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint))
                return 0;
            var result = await _archiveBuilder.VerifyArchiveAsync(path, cancellationToken);
            var manifest = result.Manifest;
            if (!result.IsVerified || manifest == null || result.ArchiveSha256 != meta.ArchiveSha256 ||
                !BackupArchiveBuilder.SameManifest(manifest, meta.Manifest) ||
                BackupArchiveBuilder.GetArchiveFileName(manifest.BackupId) != Path.GetFileName(path) ||
                !scanned.TryAdd(manifest.BackupId, (path, meta.ArchiveSha256))) return 0;

            if (!manifest.IsSafetyBackup)
                candidates.Add(new(manifest.BackupId, manifest.CreatedAtUtc, manifest.Generations));
        }

        if (!scanned.ContainsKey(newId)) return 0;
        BeforeRetentionRescanTestHook?.Invoke();
        if (!Available() || !paths.SequenceEqual(ListArchives())) return 0;

        var (_, pruneIds) = BackupRetentionPolicy.EvaluateRetention(
            candidates,
            _options.DailyRetentionCount,
            _options.WeeklyRetentionCount,
            _options.MonthlyRetentionCount);

        var pruned = 0;
        foreach (var id in pruneIds)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (id == newId) continue;
            if (!Available()) break;
            if (scanned.TryGetValue(id, out var entry))
            {
                try
                {
                    if (await BackupArchiveBuilder.ComputeFileSha256Async(entry.ArchivePath, cancellationToken) != entry.Hash)
                        break;
                    File.Delete(entry.ArchivePath);
                    var sidecar = BackupArchiveBuilder.GetSidecarPath(entry.ArchivePath);
                    TryDeleteFileQuietly(sidecar);
                    pruned++;
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    _logger.LogWarning(ex, "Kunde inte rensa gammal säkerhetskopia {BackupId}.", id);
                    break;
                }
            }
        }

        return pruned;
    }

    private async Task ScanDestinationAsync(
        string destinationDir,
        Dictionary<string, ScannedArchive> results,
        CancellationToken cancellationToken)
    {
        if (!Directory.Exists(destinationDir))
        {
            return;
        }

        foreach (var filePath in Directory.EnumerateFiles(destinationDir, $"{BackupArchiveBuilder.ArchivePrefix}*{BackupArchiveBuilder.ArchiveExtension}"))
        {
            cancellationToken.ThrowIfCancellationRequested();

            var fileName = Path.GetFileName(filePath);
            // Ignore any temporary or hidden files
            if (fileName.StartsWith('.'))
            {
                continue;
            }

            var fallbackId = ExtractBackupIdFromFileName(fileName);
            var info = new FileInfo(filePath);

            var sidecar = await BackupArchiveBuilder.TryReadFreshSidecarMetaAsync(filePath, cancellationToken);
            if (sidecar != null && sidecar.Manifest != null)
            {
                var id = string.IsNullOrWhiteSpace(sidecar.Manifest.BackupId) ? fallbackId : sidecar.Manifest.BackupId;
                results[id] = new ScannedArchive(
                    BackupId: id,
                    ArchivePath: filePath,
                    ArchiveSizeBytes: sidecar.ArchiveSizeBytes,
                    FallbackTimestampUtc: info.LastWriteTimeUtc,
                    IsVerified: sidecar.IsVerified,
                    VerificationError: sidecar.VerificationError,
                    Manifest: sidecar.Manifest);
                continue;
            }

            // No valid fresh sidecar -> perform full archive + checksum + SQLite verification
            var verification = await _archiveBuilder.VerifyArchiveAsync(filePath, cancellationToken);
            try
            {
                await BackupArchiveBuilder.WriteSidecarMetaAsync(filePath, verification, cancellationToken);
            }
            catch
            {
                // Sidecar write is best-effort during read scan (e.g., if mount is temporarily read-only)
            }

            var resolvedId = !string.IsNullOrWhiteSpace(verification.Manifest?.BackupId)
                ? verification.Manifest!.BackupId
                : fallbackId;

            results[resolvedId] = new ScannedArchive(
                BackupId: resolvedId,
                ArchivePath: filePath,
                ArchiveSizeBytes: verification.ArchiveSizeBytes,
                FallbackTimestampUtc: info.LastWriteTimeUtc,
                IsVerified: verification.IsVerified,
                VerificationError: verification.ErrorMessage,
                Manifest: verification.Manifest);
        }
    }

    private void CleanupStalePartFiles(string destinationDir)
    {
        try
        {
            var cutoff = _timeProvider.GetUtcNow().UtcDateTime.AddHours(-1);
            foreach (var partFile in Directory.EnumerateFiles(destinationDir, ".tmp-*.zip.part"))
            {
                var info = new FileInfo(partFile);
                if (info.LastWriteTimeUtc < cutoff)
                {
                    TryDeleteFileQuietly(partFile);
                }
            }
        }
        catch
        {
            // Best-effort cleanup
        }
    }

    private static string ExtractBackupIdFromFileName(string fileName)
    {
        var id = fileName;
        if (id.StartsWith(BackupArchiveBuilder.ArchivePrefix, StringComparison.OrdinalIgnoreCase))
        {
            id = id[BackupArchiveBuilder.ArchivePrefix.Length..];
        }
        if (id.EndsWith(BackupArchiveBuilder.ArchiveExtension, StringComparison.OrdinalIgnoreCase))
        {
            id = id[..^BackupArchiveBuilder.ArchiveExtension.Length];
        }
        return id;
    }

    private void RecordLastStatus(DateTimeOffset utc, bool succeeded, string message)
    {
        lock (_statusGate)
        {
            _lastBackupUtc = utc;
            _lastBackupSucceeded = succeeded;
            _lastBackupMessage = message;
        }
    }

    private static void TryDeleteFileQuietly(string path)
    {
        try { if (File.Exists(path)) File.Delete(path); } catch { }
    }

    private static void TryDeleteDirectoryQuietly(string path)
    {
        try { if (Directory.Exists(path)) Directory.Delete(path, recursive: true); } catch { }
    }

    private sealed record ScannedArchive(
        string BackupId,
        string ArchivePath,
        long ArchiveSizeBytes,
        DateTimeOffset FallbackTimestampUtc,
        bool IsVerified,
        string? VerificationError,
        DisasterRecoveryManifest? Manifest);
}
