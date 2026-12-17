using Microsoft.Extensions.Logging;

namespace Phew.Infrastructure.Backup;

public sealed record ExternalMountCheckResult(
    bool IsConfigured,
    bool IsAvailable,
    string StatusMessage);

public interface IExternalMountVerifier
{
    ExternalMountCheckResult CheckExternalDestination(DisasterRecoveryBackupOptions options);
}

/// <summary>
/// Verifies that the configured external backup path is genuinely mounted, separate from local data,
/// and readable/writable before any backup read, write, or retention delete is attempted.
/// Never silently falls back to local storage.
/// </summary>
public sealed class ExternalMountVerifier : IExternalMountVerifier
{
    private readonly ILogger<ExternalMountVerifier> _logger;
    private readonly Func<string?> _readMountInfo;

    public ExternalMountVerifier(
        ILogger<ExternalMountVerifier> logger,
        Func<string?>? readMountInfo = null)
    {
        _logger = logger;
        _readMountInfo = readMountInfo ?? ReadLinuxMountInfo;
    }

    public ExternalMountCheckResult CheckExternalDestination(DisasterRecoveryBackupOptions options)
    {
        if (string.IsNullOrWhiteSpace(options.ExternalPath))
        {
            return new ExternalMountCheckResult(
                IsConfigured: false,
                IsAvailable: false,
                StatusMessage: "Ej konfigurerad");
        }

        string externalFull;
        string dataFull;
        string localFull;
        try
        {
            externalFull = NormalizeDirPath(options.ExternalPath);
            dataFull = NormalizeDirPath(options.DataPath);
            localFull = NormalizeDirPath(options.LocalPath);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Ogiltig sökväg för extern lagring.");
            return new ExternalMountCheckResult(
                IsConfigured: true,
                IsAvailable: false,
                StatusMessage: "Ogiltig sökväg");
        }

        // Guard against misconfiguration pointing external storage inside local data/backups.
        if (PathsOverlap(externalFull, dataFull) || PathsOverlap(externalFull, localFull))
        {
            _logger.LogWarning(
                "Extern lagringssökväg ({ExternalPath}) överlappar lokal lagring ({DataPath}). Avvisas.",
                externalFull,
                dataFull);
            return new ExternalMountCheckResult(
                IsConfigured: true,
                IsAvailable: false,
                StatusMessage: "Ej monterad (överlappar lokal lagring)");
        }

        if (!Directory.Exists(externalFull))
        {
            return new ExternalMountCheckResult(
                IsConfigured: true,
                IsAvailable: false,
                StatusMessage: "Ej monterad eller otillgänglig");
        }

        if (options.RequireExternalMountPoint)
        {
            var mountInfo = _readMountInfo();
            if (!IsSeparateLinuxMount(mountInfo, externalFull, dataFull))
            {
                _logger.LogWarning(
                    "Extern lagring ({ExternalPath}) är inte verifierad som en separat montering.",
                    externalFull);
                return new ExternalMountCheckResult(
                    IsConfigured: true,
                    IsAvailable: false,
                    StatusMessage: "Ej monterad");
            }
        }

        // Probe read + write accessibility so stale/disconnected network mounts fail immediately.
        var probeFile = Path.Combine(externalFull, $".phew-mount-probe-{Guid.NewGuid():N}.tmp");
        try
        {
            _ = Directory.EnumerateFileSystemEntries(externalFull).FirstOrDefault();
            using (var fs = new FileStream(probeFile, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                fs.WriteByte(0x50);
                fs.Flush(flushToDisk: true);
            }
            File.Delete(probeFile);
        }
        catch (Exception ex)
        {
            TryDeleteQuietly(probeFile);
            _logger.LogWarning(ex, "Extern lagring ({ExternalPath}) svarar inte vid åtkomstkontroll.", externalFull);
            return new ExternalMountCheckResult(
                IsConfigured: true,
                IsAvailable: false,
                StatusMessage: "Ej åtkomlig");
        }

        return new ExternalMountCheckResult(
            IsConfigured: true,
            IsAvailable: true,
            StatusMessage: "Tillgänglig");
    }

    internal static bool IsSeparateLinuxMount(string? mountInfoContent, string externalPath, string dataPath)
    {
        if (string.IsNullOrWhiteSpace(mountInfoContent))
        {
            return false;
        }

        var mounts = ParseMountInfo(mountInfoContent);
        if (mounts.Count == 0)
        {
            return false;
        }

        var externalMount = FindLongestMatchingMount(mounts, externalPath);
        if (externalMount == null)
        {
            return false;
        }

        // Must not resolve to container rootfs '/'
        if (string.Equals(externalMount.MountPoint, "/", StringComparison.Ordinal))
        {
            return false;
        }

        // Must be the root of a mounted filesystem ('/'), not a bind-mounted local host subdirectory
        // (e.g. '/mnt/phew-backup' on an unmounted host partition).
        if (!string.Equals(externalMount.MountRoot, "/", StringComparison.Ordinal))
        {
            return false;
        }

        var dataMount = FindLongestMatchingMount(mounts, dataPath);

        // If external mount is a network/FUSE filesystem (e.g. cifs, smb3, nfs, nfs4, fuse*), it is externally mounted.
        if (IsExternalFilesystemType(externalMount.FsType))
        {
            return true;
        }

        // Otherwise, require a distinct device major:minor from both rootfs and the local data volume.
        var rootMount = FindLongestMatchingMount(mounts, "/");
        if (rootMount != null && string.Equals(externalMount.DeviceId, rootMount.DeviceId, StringComparison.Ordinal))
        {
            return false;
        }

        if (dataMount != null && string.Equals(externalMount.DeviceId, dataMount.DeviceId, StringComparison.Ordinal))
        {
            return false;
        }

        return true;
    }

    private sealed record MountInfoEntry(string DeviceId, string MountRoot, string MountPoint, string FsType);

    private static List<MountInfoEntry> ParseMountInfo(string content)
    {
        var list = new List<MountInfoEntry>();
        foreach (var rawLine in content.Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            var line = rawLine.Trim();
            if (line.Length == 0) continue;

            // Format: mountID parentID major:minor root mountPoint mountOptions [optional...] - fsType mountSource superOptions
            var separatorIdx = line.IndexOf(" - ", StringComparison.Ordinal);
            if (separatorIdx < 0) continue;

            var left = line[..separatorIdx].Split(' ', StringSplitOptions.RemoveEmptyEntries);
            var right = line[(separatorIdx + 3)..].Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (left.Length < 5 || right.Length < 1) continue;

            var deviceId = left[2];
            var mountRoot = UnescapeMountPath(left[3]);
            var mountPoint = UnescapeMountPath(left[4]);
            var fsType = right[0];
            list.Add(new MountInfoEntry(deviceId, mountRoot, mountPoint, fsType));
        }

        return list;
    }

    private static MountInfoEntry? FindLongestMatchingMount(List<MountInfoEntry> mounts, string path)
    {
        var normalized = path.Replace('\\', '/').TrimEnd('/');
        if (normalized.Length == 0) normalized = "/";

        MountInfoEntry? best = null;
        var bestLen = -1;

        foreach (var mount in mounts)
        {
            var mp = mount.MountPoint.TrimEnd('/');
            if (mp.Length == 0) mp = "/";

            var matches = mp == "/"
                ? normalized.StartsWith('/')
                : string.Equals(normalized, mp, StringComparison.Ordinal) ||
                  normalized.StartsWith(mp + "/", StringComparison.Ordinal);

            if (matches && mp.Length > bestLen)
            {
                best = mount;
                bestLen = mp.Length;
            }
        }

        return best;
    }

    private static bool IsExternalFilesystemType(string fsType) =>
        fsType.Equals("cifs", StringComparison.OrdinalIgnoreCase) ||
        fsType.Equals("smb3", StringComparison.OrdinalIgnoreCase) ||
        fsType.Equals("nfs", StringComparison.OrdinalIgnoreCase) ||
        fsType.Equals("nfs4", StringComparison.OrdinalIgnoreCase) ||
        fsType.StartsWith("fuse", StringComparison.OrdinalIgnoreCase);

    private static string UnescapeMountPath(string value) =>
        value
            .Replace("\\040", " ", StringComparison.Ordinal)
            .Replace("\\011", "\t", StringComparison.Ordinal)
            .Replace("\\012", "\n", StringComparison.Ordinal)
            .Replace("\\134", "\\", StringComparison.Ordinal);

    private static string? ReadLinuxMountInfo()
    {
        const string path = "/proc/self/mountinfo";
        if (!File.Exists(path)) return null;
        try
        {
            return File.ReadAllText(path);
        }
        catch
        {
            return null;
        }
    }

    private static string NormalizeDirPath(string path)
    {
        var full = Path.GetFullPath(path.Trim());
        return full.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
    }

    private static bool PathsOverlap(string a, string b)
    {
        var cmp = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        if (string.Equals(a, b, cmp)) return true;
        var sep = Path.DirectorySeparatorChar;
        return a.StartsWith(b + sep, cmp) || b.StartsWith(a + sep, cmp);
    }

    private static void TryDeleteQuietly(string path)
    {
        try
        {
            if (File.Exists(path)) File.Delete(path);
        }
        catch
        {
            // Best-effort cleanup
        }
    }
}
