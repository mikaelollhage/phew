using System.IO.Compression;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging;
using Phew.Core.Models;
using Phew.Core.Services;

namespace Phew.Infrastructure.Backup;

public sealed record BackupVerificationResult(
    bool IsVerified,
    DisasterRecoveryManifest? Manifest,
    string? ErrorMessage,
    long ArchiveSizeBytes,
    string? ArchiveSha256);

public sealed class BackupArchiveSidecarMeta
{
    public long ArchiveSizeBytes { get; set; }
    public DateTimeOffset ArchiveLastWriteUtc { get; set; }
    public string ArchiveSha256 { get; set; } = string.Empty;
    public bool IsVerified { get; set; }
    public string? VerificationError { get; set; }
    public DisasterRecoveryManifest? Manifest { get; set; }
}

/// <summary>
/// Builds and verifies full disaster-recovery ZIP archives containing a consistent online SQLite snapshot,
/// recipe images, ASP.NET Data Protection keys, VAPID keys, and a SHA-256 manifest.
/// </summary>
public sealed class BackupArchiveBuilder
{
    public const string ArchivePrefix = "phew-dr-";
    public const string ArchiveExtension = ".zip";
    public const string SidecarExtension = ".meta.json";
    public const string DatabaseArchivePath = "database/phew.db";

    public const long MaxUncompressedBytes = 4L * 1024 * 1024 * 1024; // 4 GB safety ceiling
    public const int MaxEntryCount = 50_000;

    internal static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase
    };

    private static readonly string[] ExcludedFileExtensions = [".tmp", ".part", ".log", ".cache", ".zip"];
    private static readonly string[] ExcludedFileNames = [".rotate-sync-epoch", "phew.db-wal", "phew.db-shm"];

    private readonly ILogger<BackupArchiveBuilder> _logger;

    public BackupArchiveBuilder(ILogger<BackupArchiveBuilder> logger)
    {
        _logger = logger;
    }

    public static string GetArchiveFileName(string backupId) => $"{ArchivePrefix}{backupId}{ArchiveExtension}";
    public static string GetSidecarPath(string archivePath) => archivePath + SidecarExtension;

    public static string GenerateBackupId(DateTimeOffset createdAtUtc)
    {
        var shortRand = Guid.NewGuid().ToString("N")[..8];
        return $"{createdAtUtc:yyyyMMdd-HHmmss}-{shortRand}";
    }

    public static string ResolveApplicationVersion()
    {
        var assembly = Assembly.GetEntryAssembly() ?? typeof(BackupArchiveBuilder).Assembly;
        var infoVersion = assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
        if (!string.IsNullOrWhiteSpace(infoVersion))
        {
            var plusIdx = infoVersion.IndexOf('+');
            return plusIdx > 0 ? infoVersion[..plusIdx] : infoVersion;
        }
        return assembly.GetName().Version?.ToString() ?? "1.0.0";
    }

    /// <summary>
    /// Creates a consistent online snapshot archive in <paramref name="stagingArchivePath"/>.
    /// </summary>
    public async Task<DisasterRecoveryManifest> CreateArchiveAsync(
        string dataPath,
        string stagingArchivePath,
        string backupId,
        DateTimeOffset createdAtUtc,
        TimeZoneInfo timeZone,
        BackupTrigger trigger,
        CancellationToken cancellationToken = default)
    {
        var dbPath = Path.Combine(dataPath, "phew.db");
        if (!File.Exists(dbPath))
        {
            throw new FileNotFoundException("Databasfilen phew.db hittades inte.", dbPath);
        }

        var tempWorkDir = Path.Combine(Path.GetTempPath(), $"phew_bk_work_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempWorkDir);
        var snapshotDbPath = Path.Combine(tempWorkDir, "phew.db");

        try
        {
            // 1. Consistent online SQLite backup (captures committed WAL state safely while live app runs)
            await CreateOnlineSqliteSnapshotAsync(dbPath, snapshotDbPath, cancellationToken);

            var (primaryGen, allGens) = BackupRetentionPolicy.Classify(createdAtUtc, timeZone);

            var manifest = new DisasterRecoveryManifest
            {
                BackupId = backupId,
                Application = DisasterRecoveryManifest.CanonicalApplicationName,
                ApplicationVersion = ResolveApplicationVersion(),
                FormatVersion = DisasterRecoveryManifest.CurrentFormatVersion,
                CreatedAtUtc = createdAtUtc,
                Generation = primaryGen,
                Generations = allGens,
                Trigger = trigger,
                IsSafetyBackup = trigger == BackupTrigger.PreRestoreSafety,
                Components = new List<string> { "database" }
            };

            var filesToPack = new List<(string ArchivePath, string SourceFilePath)>
            {
                (DatabaseArchivePath, snapshotDbPath)
            };

            // 2. Collect persistent images/
            var imagesDir = Path.Combine(dataPath, "images");
            var addedImages = CollectDirectoryFiles(imagesDir, "images", filesToPack);
            if (addedImages > 0)
            {
                manifest.Components.Add("images");
            }

            // 3. Collect persistent keys/ (ASP.NET Data Protection keys + vapid.json)
            var keysDir = Path.Combine(dataPath, "keys");
            var addedKeys = CollectDirectoryFiles(keysDir, "keys", filesToPack);
            if (addedKeys > 0)
            {
                manifest.Components.Add("keys");
            }

            // Sort deterministically for stable PayloadSha256
            filesToPack.Sort((a, b) => StringComparer.Ordinal.Compare(a.ArchivePath, b.ArchivePath));

            // 4. Write ZIP archive and compute per-file SHA-256 hashes
            var parentDir = Path.GetDirectoryName(stagingArchivePath);
            if (!string.IsNullOrEmpty(parentDir))
            {
                Directory.CreateDirectory(parentDir);
            }

            await using (var fs = new FileStream(stagingArchivePath, FileMode.Create, FileAccess.Write, FileShare.None))
            using (var archive = new ZipArchive(fs, ZipArchiveMode.Create, leaveOpen: false))
            {
                foreach (var (archivePath, sourceFilePath) in filesToPack)
                {
                    cancellationToken.ThrowIfCancellationRequested();

                    var entry = archive.CreateEntry(archivePath, CompressionLevel.Optimal);
                    await using var entryStream = entry.Open();
                    await using var sourceStream = new FileStream(sourceFilePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);

                    var (size, sha256) = await CopyAndHashAsync(sourceStream, entryStream, cancellationToken);
                    manifest.Files.Add(new BackupFileChecksum
                    {
                        RelativePath = archivePath,
                        SizeBytes = size,
                        Sha256 = sha256
                    });
                }

                manifest.PayloadSha256 = ComputePayloadHash(manifest.Files);

                var manifestEntry = archive.CreateEntry("manifest.json", CompressionLevel.Optimal);
                await using var manifestStream = manifestEntry.Open();
                await JsonSerializer.SerializeAsync(manifestStream, manifest, JsonOptions, cancellationToken);
            }

            ApplyRestrictedFilePermissions(stagingArchivePath);
            return manifest;
        }
        finally
        {
            TryDeleteDirectoryQuietly(tempWorkDir);
        }
    }

    /// <summary>
    /// Full archive integrity verification:
    /// 1. Archive readable & safe against Zip-Slip / Zip-Bomb.
    /// 2. Manifest valid.
    /// 3. Every listed file exists and its SHA-256 matches, plus PayloadSha256 matches.
    /// 4. Required database/phew.db is present, opens cleanly in SQLite, and passes PRAGMA integrity_check.
    /// </summary>
    public async Task<BackupVerificationResult> VerifyArchiveAsync(
        string archivePath,
        CancellationToken cancellationToken = default)
    {
        if (!File.Exists(archivePath))
        {
            return new BackupVerificationResult(false, null, "Arkivfilen saknas.", 0, null);
        }

        long archiveSize;
        string archiveSha256;
        try
        {
            var info = new FileInfo(archivePath);
            archiveSize = info.Length;
            if (archiveSize == 0)
            {
                return new BackupVerificationResult(false, null, "Arkivfilen är tom.", 0, null);
            }

            archiveSha256 = await ComputeFileSha256Async(archivePath, cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return new BackupVerificationResult(false, null, $"Arkivfilen kunde inte läsas: {ex.Message}", 0, null);
        }

        var tempDbDir = Path.Combine(Path.GetTempPath(), $"phew_bk_verify_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDbDir);
        var extractedDbPath = Path.Combine(tempDbDir, "phew.db");

        try
        {
            await using var fs = new FileStream(archivePath, FileMode.Open, FileAccess.Read, FileShare.Read);
            using var archive = new ZipArchive(fs, ZipArchiveMode.Read, leaveOpen: false);

            if (archive.Entries.Count > MaxEntryCount)
            {
                return new BackupVerificationResult(false, null, "Arkivet innehåller för många filer.", archiveSize, archiveSha256);
            }

            // Validate paths for Zip-Slip
            foreach (var entry in archive.Entries)
            {
                var normalized = entry.FullName.Replace('\\', '/');
                if (normalized.Contains("..") || Path.IsPathRooted(normalized) || normalized.StartsWith('/'))
                {
                    return new BackupVerificationResult(false, null, $"Otillåten sökväg i arkivet: '{entry.FullName}'.", archiveSize, archiveSha256);
                }
            }

            var manifestEntry = archive.GetEntry("manifest.json");
            if (manifestEntry == null)
            {
                return new BackupVerificationResult(false, null, "Arkivet saknar manifest.json.", archiveSize, archiveSha256);
            }

            DisasterRecoveryManifest? manifest;
            await using (var ms = manifestEntry.Open())
            {
                manifest = await JsonSerializer.DeserializeAsync<DisasterRecoveryManifest>(ms, JsonOptions, cancellationToken);
            }

            if (manifest == null ||
                !string.Equals(manifest.Application, DisasterRecoveryManifest.CanonicalApplicationName, StringComparison.Ordinal) ||
                manifest.FormatVersion != DisasterRecoveryManifest.CurrentFormatVersion ||
                string.IsNullOrWhiteSpace(manifest.BackupId) ||
                manifest.Files == null ||
                manifest.Files.Count == 0)
            {
                return new BackupVerificationResult(false, manifest, "Ogiltigt eller inkomplett manifest i arkivet.", archiveSize, archiveSha256);
            }

            // Verify required database file is listed
            if (!manifest.Files.Any(f => string.Equals(f.RelativePath, DatabaseArchivePath, StringComparison.Ordinal)))
            {
                return new BackupVerificationResult(false, manifest, "Databasfilen saknas i manifestet.", archiveSize, archiveSha256);
            }

            // Verify expected PayloadSha256 matches the file list
            var recomputedPayloadHash = ComputePayloadHash(manifest.Files);
            if (!string.Equals(recomputedPayloadHash, manifest.PayloadSha256, StringComparison.OrdinalIgnoreCase))
            {
                return new BackupVerificationResult(false, manifest, "Manifestets kontrollsumma stämmer inte.", archiveSize, archiveSha256);
            }

            // Verify every file in manifest exists and matches SHA-256 & size; extract phew.db for integrity check
            long totalUncompressed = 0;
            var expectedPaths = new HashSet<string>(StringComparer.Ordinal);

            foreach (var fileEntry in manifest.Files)
            {
                cancellationToken.ThrowIfCancellationRequested();
                expectedPaths.Add(fileEntry.RelativePath);

                var zipEntry = archive.GetEntry(fileEntry.RelativePath);
                if (zipEntry == null)
                {
                    return new BackupVerificationResult(false, manifest, $"Filen '{fileEntry.RelativePath}' saknas i arkivet.", archiveSize, archiveSha256);
                }

                await using var entryStream = zipEntry.Open();
                string actualSha;
                long actualSize;

                if (string.Equals(fileEntry.RelativePath, DatabaseArchivePath, StringComparison.Ordinal))
                {
                    await using var dbOut = new FileStream(extractedDbPath, FileMode.Create, FileAccess.Write, FileShare.None);
                    (actualSize, actualSha) = await CopyAndHashAsync(entryStream, dbOut, cancellationToken, MaxUncompressedBytes - totalUncompressed);
                }
                else
                {
                    (actualSize, actualSha) = await HashStreamAsync(entryStream, cancellationToken, MaxUncompressedBytes - totalUncompressed);
                }

                totalUncompressed += actualSize;
                if (totalUncompressed > MaxUncompressedBytes)
                {
                    return new BackupVerificationResult(false, manifest, "Arkivets uppackade storlek överskrider tillåten gräns.", archiveSize, archiveSha256);
                }

                if (actualSize != fileEntry.SizeBytes ||
                    !string.Equals(actualSha, fileEntry.Sha256, StringComparison.OrdinalIgnoreCase))
                {
                    return new BackupVerificationResult(false, manifest, $"Kontrollsumman för '{fileEntry.RelativePath}' stämmer inte.", archiveSize, archiveSha256);
                }
            }

            // Ensure no unexpected extra files exist inside archive (other than manifest.json and directories)
            foreach (var entry in archive.Entries)
            {
                if (string.IsNullOrEmpty(entry.Name)) continue;
                var norm = entry.FullName.Replace('\\', '/');
                if (norm == "manifest.json") continue;
                if (!expectedPaths.Contains(norm))
                {
                    return new BackupVerificationResult(false, manifest, $"Oväntad fil i arkivet: '{norm}'.", archiveSize, archiveSha256);
                }
            }

            // Verify SQLite database integrity via PRAGMA integrity_check
            var (dbOk, dbError) = await CheckSqliteIntegrityAsync(extractedDbPath, cancellationToken);
            if (!dbOk)
            {
                return new BackupVerificationResult(false, manifest, dbError ?? "SQLite-integritetskontrollen misslyckades.", archiveSize, archiveSha256);
            }

            return new BackupVerificationResult(true, manifest, null, archiveSize, archiveSha256);
        }
        catch (InvalidDataException ex)
        {
            return new BackupVerificationResult(false, null, $"Skadat ZIP-arkiv: {ex.Message}", archiveSize, archiveSha256);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogWarning(ex, "Verifiering av arkiv '{ArchivePath}' misslyckades.", archivePath);
            return new BackupVerificationResult(false, null, $"Verifiering misslyckades: {ex.Message}", archiveSize, archiveSha256);
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            TryDeleteDirectoryQuietly(tempDbDir);
        }
    }

    public static async Task<(bool Ok, string? Error)> CheckSqliteIntegrityAsync(
        string dbFilePath,
        CancellationToken cancellationToken = default)
    {
        if (!File.Exists(dbFilePath))
        {
            return (false, "Databasfilen saknas.");
        }

        try
        {
            var connStr = new SqliteConnectionStringBuilder
            {
                DataSource = dbFilePath,
                Mode = SqliteOpenMode.ReadOnly,
                Pooling = false
            }.ToString();

            await using var conn = new SqliteConnection(connStr);
            await conn.OpenAsync(cancellationToken);

            await using var cmd = conn.CreateCommand();
            cmd.CommandText = "PRAGMA integrity_check;";
            var result = (await cmd.ExecuteScalarAsync(cancellationToken))?.ToString();

            if (!string.Equals(result, "ok", StringComparison.OrdinalIgnoreCase))
            {
                return (false, $"SQLite integrity_check misslyckades: {result}");
            }

            return (true, null);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return (false, $"Databasen kunde inte öppnas eller verifieras: {ex.Message}");
        }
    }

    public static async Task CreateOnlineSqliteSnapshotAsync(
        string sourceDbPath,
        string destinationDbPath,
        CancellationToken cancellationToken = default)
    {
        var sourceConnStr = new SqliteConnectionStringBuilder
        {
            DataSource = sourceDbPath,
            Mode = SqliteOpenMode.ReadOnly,
            Pooling = false
        }.ToString();

        var destConnStr = new SqliteConnectionStringBuilder
        {
            DataSource = destinationDbPath,
            Mode = SqliteOpenMode.ReadWriteCreate,
            Pooling = false
        }.ToString();

        await using var source = new SqliteConnection(sourceConnStr);
        await using var destination = new SqliteConnection(destConnStr);
        await source.OpenAsync(cancellationToken);
        await destination.OpenAsync(cancellationToken);

        // SQLite online backup API: copies a consistent snapshot including WAL-committed pages.
        source.BackupDatabase(destination);
    }

    public static async Task WriteSidecarMetaAsync(
        string archivePath,
        BackupVerificationResult verification,
        CancellationToken cancellationToken = default)
    {
        var info = new FileInfo(archivePath);
        var meta = new BackupArchiveSidecarMeta
        {
            ArchiveSizeBytes = info.Length,
            ArchiveLastWriteUtc = info.LastWriteTimeUtc,
            ArchiveSha256 = verification.ArchiveSha256 ?? string.Empty,
            IsVerified = verification.IsVerified,
            VerificationError = verification.ErrorMessage,
            Manifest = verification.Manifest
        };

        var sidecarPath = GetSidecarPath(archivePath);
        var tempPath = $"{sidecarPath}.tmp.{Guid.NewGuid():N}";
        try
        {
            await using (var fs = new FileStream(tempPath, FileMode.Create, FileAccess.Write, FileShare.None))
            {
                await JsonSerializer.SerializeAsync(fs, meta, JsonOptions, cancellationToken);
            }
            ApplyRestrictedFilePermissions(tempPath);
            File.Move(tempPath, sidecarPath, overwrite: true);
        }
        catch
        {
            TryDeleteFileQuietly(tempPath);
            throw;
        }
    }

    public static async Task<BackupArchiveSidecarMeta?> TryReadFreshSidecarMetaAsync(
        string archivePath,
        CancellationToken cancellationToken = default)
    {
        var sidecarPath = GetSidecarPath(archivePath);
        if (!File.Exists(sidecarPath) || !File.Exists(archivePath))
        {
            return null;
        }

        try
        {
            var archiveInfo = new FileInfo(archivePath);
            await using var fs = new FileStream(sidecarPath, FileMode.Open, FileAccess.Read, FileShare.Read);
            var meta = await JsonSerializer.DeserializeAsync<BackupArchiveSidecarMeta>(fs, JsonOptions, cancellationToken);
            if (meta == null || meta.Manifest == null)
            {
                return null;
            }

            // Invalidate cached metadata if archive size or mtime changed on disk
            var mtimeDiff = Math.Abs((archiveInfo.LastWriteTimeUtc - meta.ArchiveLastWriteUtc.UtcDateTime).TotalSeconds);
            if (meta.ArchiveSizeBytes != archiveInfo.Length || mtimeDiff > 2.0)
            {
                return null;
            }

            return meta;
        }
        catch
        {
            return null;
        }
    }

    public static void ApplyRestrictedFilePermissions(string filePath)
    {
        if (!OperatingSystem.IsWindows())
        {
            try
            {
                File.SetUnixFileMode(filePath, UnixFileMode.UserRead | UnixFileMode.UserWrite);
            }
            catch
            {
                // Some external mounts (e.g. CIFS/SMB) manage permissions at mount level and ignore chmod
            }
        }
    }

    public static void ApplyRestrictedDirectoryPermissions(string directoryPath)
    {
        if (!OperatingSystem.IsWindows())
        {
            try
            {
                File.SetUnixFileMode(directoryPath, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            }
            catch
            {
                // Best-effort on mounts that ignore POSIX chmod
            }
        }
    }

    internal static string ComputePayloadHash(IEnumerable<BackupFileChecksum> files)
    {
        var sb = new StringBuilder();
        foreach (var f in files.OrderBy(x => x.RelativePath, StringComparer.Ordinal))
        {
            sb.Append(f.RelativePath)
              .Append('|')
              .Append(f.SizeBytes)
              .Append('|')
              .Append(f.Sha256.ToLowerInvariant())
              .Append('\n');
        }

        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(sb.ToString()))).ToLowerInvariant();
    }

    private static int CollectDirectoryFiles(
        string rootDir,
        string archivePrefix,
        List<(string ArchivePath, string SourceFilePath)> target)
    {
        if (!Directory.Exists(rootDir))
        {
            return 0;
        }

        var count = 0;
        foreach (var filePath in Directory.EnumerateFiles(rootDir, "*", SearchOption.AllDirectories))
        {
            var fileName = Path.GetFileName(filePath);
            if (IsExcludedFile(fileName))
            {
                continue;
            }

            var rel = Path.GetRelativePath(rootDir, filePath).Replace('\\', '/');
            if (rel.Contains("..") || Path.IsPathRooted(rel))
            {
                continue;
            }

            target.Add(($"{archivePrefix}/{rel}", filePath));
            count++;
        }

        return count;
    }

    private static bool IsExcludedFile(string fileName)
    {
        if (string.IsNullOrWhiteSpace(fileName)) return true;
        if (ExcludedFileNames.Any(n => string.Equals(n, fileName, StringComparison.OrdinalIgnoreCase))) return true;
        var ext = Path.GetExtension(fileName);
        if (ExcludedFileExtensions.Any(e => string.Equals(e, ext, StringComparison.OrdinalIgnoreCase))) return true;
        return false;
    }

    private static async Task<string> ComputeFileSha256Async(string filePath, CancellationToken cancellationToken)
    {
        await using var fs = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.Read);
        var hash = await SHA256.HashDataAsync(fs, cancellationToken);
        return Convert.ToHexString(hash).ToLowerInvariant();
    }

    private static async Task<(long Size, string Sha256)> CopyAndHashAsync(
        Stream source,
        Stream destination,
        CancellationToken cancellationToken,
        long? maxBytes = null)
    {
        using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var buffer = new byte[81920];
        long total = 0;
        int read;
        while ((read = await source.ReadAsync(buffer, cancellationToken)) > 0)
        {
            total += read;
            if (maxBytes.HasValue && total > maxBytes.Value)
            {
                throw new InvalidOperationException("Filstorleken överskrider tillåten gräns.");
            }
            sha.AppendData(buffer, 0, read);
            await destination.WriteAsync(buffer.AsMemory(0, read), cancellationToken);
        }

        return (total, Convert.ToHexString(sha.GetCurrentHash()).ToLowerInvariant());
    }

    private static async Task<(long Size, string Sha256)> HashStreamAsync(
        Stream source,
        CancellationToken cancellationToken,
        long? maxBytes = null)
    {
        using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var buffer = new byte[81920];
        long total = 0;
        int read;
        while ((read = await source.ReadAsync(buffer, cancellationToken)) > 0)
        {
            total += read;
            if (maxBytes.HasValue && total > maxBytes.Value)
            {
                throw new InvalidOperationException("Filstorleken överskrider tillåten gräns.");
            }
            sha.AppendData(buffer, 0, read);
        }

        return (total, Convert.ToHexString(sha.GetCurrentHash()).ToLowerInvariant());
    }

    private static void TryDeleteFileQuietly(string path)
    {
        try { if (File.Exists(path)) File.Delete(path); } catch { }
    }

    private static void TryDeleteDirectoryQuietly(string path)
    {
        try { if (Directory.Exists(path)) Directory.Delete(path, recursive: true); } catch { }
    }
}
