namespace Phew.Core.Models;

public enum BackupGeneration
{
    Daily = 0,
    Weekly = 1,
    Monthly = 2
}

public enum BackupTrigger
{
    Scheduled = 0,
    Manual = 1,
    PreRestoreSafety = 2
}

public enum BackupStorageLocation
{
    None = 0,
    Local = 1,
    External = 2,
    Both = 3
}

public enum RestoreOperationState
{
    Idle = 0,
    Running = 1,
    Succeeded = 2,
    Failed = 3
}

public enum RestoreStageState
{
    Pending = 0,
    InProgress = 1,
    Completed = 2,
    Failed = 3
}

public static class BackupStorageLabels
{
    public const string Local = "Lokal lagring";
    public const string External = "Extern lagring";
    public const string Both = "Lokal + extern";

    public static string ToLabel(BackupStorageLocation location) => location switch
    {
        BackupStorageLocation.Local => Local,
        BackupStorageLocation.External => External,
        BackupStorageLocation.Both => Both,
        _ => "Okänd"
    };
}

public sealed class DisasterRecoveryManifest
{
    public const int CurrentFormatVersion = 2;
    public const string CanonicalApplicationName = "Phew";

    public string BackupId { get; set; } = string.Empty;
    public string Application { get; set; } = CanonicalApplicationName;
    public string ApplicationVersion { get; set; } = "1.0.0";
    public int FormatVersion { get; set; } = CurrentFormatVersion;
    public DateTimeOffset CreatedAtUtc { get; set; }
    public BackupGeneration Generation { get; set; } = BackupGeneration.Daily;
    public List<BackupGeneration> Generations { get; set; } = new() { BackupGeneration.Daily };
    public BackupTrigger Trigger { get; set; } = BackupTrigger.Scheduled;
    public bool IsSafetyBackup { get; set; }
    public List<string> Components { get; set; } = new();
    public List<BackupFileChecksum> Files { get; set; } = new();
    public string PayloadSha256 { get; set; } = string.Empty;
}

public sealed class BackupFileChecksum
{
    public string RelativePath { get; set; } = string.Empty;
    public long SizeBytes { get; set; }
    public string Sha256 { get; set; } = string.Empty;
}

public sealed class BackupOverviewDto
{
    public DestinationStatusDto LocalDestination { get; set; } = new();
    public DestinationStatusDto ExternalDestination { get; set; } = new();
    public BackupScheduleInfoDto Schedule { get; set; } = new();
    public List<BackupRestorePointDto> RestorePoints { get; set; } = new();
    public RestoreJobStatusDto? ActiveRestore { get; set; }
}

public sealed class DestinationStatusDto
{
    public string DestinationId { get; set; } = string.Empty;
    public string DisplayName { get; set; } = string.Empty;
    public bool IsConfigured { get; set; }
    public bool IsAvailable { get; set; }
    public int VerifiedBackupCount { get; set; }
    public int UnverifiedBackupCount { get; set; }
    public string StatusMessage { get; set; } = string.Empty;
}

public sealed class BackupScheduleInfoDto
{
    public bool Enabled { get; set; } = true;
    public string ScheduleTime { get; set; } = "03:00";
    public string TimeZone { get; set; } = "Europe/Stockholm";
    public DateTimeOffset? NextRunUtc { get; set; }
    public DateTimeOffset? LastBackupUtc { get; set; }
    public bool? LastBackupSucceeded { get; set; }
    public string? LastBackupMessage { get; set; }
    public int DailyRetentionCount { get; set; } = 7;
    public int WeeklyRetentionCount { get; set; } = 4;
    public int MonthlyRetentionCount { get; set; } = 6;
}

public sealed class BackupRestorePointDto
{
    public string BackupId { get; set; } = string.Empty;
    public DateTimeOffset CreatedAtUtc { get; set; }
    public long SizeBytes { get; set; }
    public BackupGeneration Generation { get; set; } = BackupGeneration.Daily;
    public List<BackupGeneration> Generations { get; set; } = new();
    public BackupTrigger Trigger { get; set; } = BackupTrigger.Scheduled;
    public bool IsSafetyBackup { get; set; }
    public bool IsVerified { get; set; }
    public string? VerificationError { get; set; }
    public BackupStorageLocation StorageLocation { get; set; } = BackupStorageLocation.Local;
    public string StorageLabel { get; set; } = BackupStorageLabels.Local;
    public List<string> Components { get; set; } = new();
    public string ApplicationVersion { get; set; } = string.Empty;
    public int FormatVersion { get; set; } = DisasterRecoveryManifest.CurrentFormatVersion;
}

public sealed class BackupDestinationRunOutcomeDto
{
    public string DestinationId { get; set; } = string.Empty;
    public string DisplayName { get; set; } = string.Empty;
    public bool Attempted { get; set; }
    public bool Succeeded { get; set; }
    public bool SkippedUnavailable { get; set; }
    public string? ErrorMessage { get; set; }
    public int PrunedCount { get; set; }
}

public sealed class BackupRunResultDto
{
    public bool Success { get; set; }
    public string? BackupId { get; set; }
    public DateTimeOffset CreatedAtUtc { get; set; }
    public BackupGeneration Generation { get; set; }
    public List<BackupGeneration> Generations { get; set; } = new();
    public long SizeBytes { get; set; }
    public BackupStorageLocation StoredAt { get; set; }
    public string StorageLabel { get; set; } = string.Empty;
    public BackupDestinationRunOutcomeDto Local { get; set; } = new();
    public BackupDestinationRunOutcomeDto External { get; set; } = new();
    public string? ErrorMessage { get; set; }
}

public sealed class RestoreJobStatusDto
{
    public string OperationId { get; set; } = string.Empty;
    public string BackupId { get; set; } = string.Empty;
    public DateTimeOffset? BackupCreatedAtUtc { get; set; }
    public string BackupStorageLabel { get; set; } = string.Empty;
    public RestoreOperationState State { get; set; } = RestoreOperationState.Idle;
    public DateTimeOffset? StartedAtUtc { get; set; }
    public DateTimeOffset? CompletedAtUtc { get; set; }
    public int CompletedStages { get; set; }
    public int TotalStages { get; set; }
    public string CurrentStageTitle { get; set; } = string.Empty;
    public string? SafetyBackupId { get; set; }
    public string? ErrorMessage { get; set; }
    public bool? RollbackSucceeded { get; set; }
    public string? RecoveryStatusMessage { get; set; }
    public List<RestoreStageDto> Stages { get; set; } = new();
}

public sealed class RestoreStageDto
{
    public int Order { get; set; }
    public string Key { get; set; } = string.Empty;
    public string Title { get; set; } = string.Empty;
    public RestoreStageState State { get; set; } = RestoreStageState.Pending;
    public string? Detail { get; set; }
    public DateTimeOffset? StartedAtUtc { get; set; }
    public DateTimeOffset? CompletedAtUtc { get; set; }
}
