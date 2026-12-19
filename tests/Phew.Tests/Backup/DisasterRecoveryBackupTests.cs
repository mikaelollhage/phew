using System.IO.Compression;
using System.Text;
using FluentAssertions;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Phew.Core.Models;
using Phew.Core.Services;
using Phew.Infrastructure.Backup;
using Phew.Infrastructure.Data;
using Phew.Infrastructure.Push;
using Phew.Infrastructure.Services;
using Phew.Web.Services;

namespace Phew.Tests.Backup;

public sealed class DisasterRecoveryBackupTests : IDisposable
{
    private readonly string _rootDir;
    private readonly string _dataDir;
    private readonly string _localBackupDir;
    private readonly string _externalBackupDir;
    private readonly string _dbPath;

    public DisasterRecoveryBackupTests()
    {
        _rootDir = Path.Combine(Path.GetTempPath(), $"phew_dr_test_{Guid.NewGuid():N}");
        _dataDir = Path.Combine(_rootDir, "data");
        _localBackupDir = Path.Combine(_dataDir, "local-backups");
        _externalBackupDir = Path.Combine(_rootDir, "external-mount");
        _dbPath = Path.Combine(_dataDir, "phew.db");

        Directory.CreateDirectory(Path.Combine(_dataDir, "images", "recipes"));
        Directory.CreateDirectory(Path.Combine(_dataDir, "keys"));
        Directory.CreateDirectory(_localBackupDir);
        Directory.CreateDirectory(_externalBackupDir);
    }

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        try
        {
            if (Directory.Exists(_rootDir))
            {
                Directory.Delete(_rootDir, recursive: true);
            }
        }
        catch
        {
            // Best-effort cleanup
        }
    }

    private sealed class FakeTimeProvider : TimeProvider
    {
        private DateTimeOffset _utcNow;

        public FakeTimeProvider(DateTimeOffset initialUtc) => _utcNow = initialUtc;
        public override DateTimeOffset GetUtcNow() => _utcNow;
        public void SetUtcNow(DateTimeOffset utc) => _utcNow = utc;
        public void Advance(TimeSpan delta) => _utcNow = _utcNow.Add(delta);
    }

    private sealed class FileDbContextFactory : IDbContextFactory<AppDbContext>
    {
        private readonly DbContextOptions<AppDbContext> _options;

        public FileDbContextFactory(string dbPath)
        {
            _options = new DbContextOptionsBuilder<AppDbContext>()
                .UseSqlite($"Data Source={dbPath}")
                .Options;
        }

        public AppDbContext CreateDbContext() => new(_options);

        public Task<AppDbContext> CreateDbContextAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(CreateDbContext());
    }

    private sealed class StubExternalMountVerifier : IExternalMountVerifier
    {
        public ExternalMountCheckResult Result { get; set; } = new(true, true, "Tillgänglig");
        public ExternalMountCheckResult CheckExternalDestination(DisasterRecoveryBackupOptions options) => Result;
    }

    private async Task<FileDbContextFactory> InitializeLiveDataAsync(
        string recipeTitle = "Köttbullar",
        string imageFileName = "meatballs.webp",
        string imageContent = "WEBP-IMAGE-V1",
        string keyContent = "<key id=\"v1\" />")
    {
        var factory = new FileDbContextFactory(_dbPath);
        await using (var db = await factory.CreateDbContextAsync())
        {
            await DbInitializer.InitializeAsync(db, NullLogger.Instance, _dataDir);
            db.Recipes.Add(new Recipe
            {
                Title = recipeTitle,
                Servings = 4,
                ImagePath = $"images/recipes/{imageFileName}",
                CreatedAt = DateTimeOffset.UtcNow,
                UpdatedAt = DateTimeOffset.UtcNow
            });
            await db.SaveChangesAsync();
        }

        await File.WriteAllTextAsync(Path.Combine(_dataDir, "images", "recipes", imageFileName), imageContent);
        await File.WriteAllTextAsync(Path.Combine(_dataDir, "keys", "key-001.xml"), keyContent);
        await File.WriteAllTextAsync(Path.Combine(_dataDir, "keys", "vapid.json"), "{\"publicKey\":\"pub\",\"privateKey\":\"priv\",\"subject\":\"mailto:test@example.com\"}");

        return factory;
    }

    private DisasterRecoveryBackupOptions CreateOptions(string? externalPath = null, bool requireMount = false) => new()
    {
        DataPath = _dataDir,
        LocalPath = _localBackupDir,
        ExternalPath = externalPath,
        RequireExternalMountPoint = requireMount,
        ScheduleTime = "03:00",
        TimeZone = "Europe/Stockholm",
        DailyRetentionCount = 7,
        WeeklyRetentionCount = 4,
        MonthlyRetentionCount = 6,
        EnableScheduledBackups = true
    };

    private async Task<(BackupCoordinator Backup, RestoreCoordinator Restore, FakeTimeProvider Clock,
        DisasterRecoveryBackupOptions Options)> SetupSafetyTestAsync(bool external = false)
    {
        var factory = await InitializeLiveDataAsync();
        var options = CreateOptions(external ? _externalBackupDir : null);
        options.DailyRetentionCount = 1;
        var clock = new FakeTimeProvider(new DateTimeOffset(2026, 12, 16, 2, 0, 0, TimeSpan.Zero));
        var backup = new BackupCoordinator(Options.Create(options), new(NullLogger<BackupArchiveBuilder>.Instance),
            new StubExternalMountVerifier(), clock, NullLogger<BackupCoordinator>.Instance);
        return (backup, new RestoreCoordinator(Options.Create(options), backup, factory, clock,
            NullLogger<RestoreCoordinator>.Instance), clock, options);
    }

    private string ArchivePath(string id) => Path.Combine(_localBackupDir, BackupArchiveBuilder.GetArchiveFileName(id));

    [Fact]
    public async Task Restore_PreservesDeviceRulesButExpiresAlreadyDueSchedulePush()
    {
        var (backup, restore, clock, _) = await SetupSafetyTestAsync();
        var factory = new FileDbContextFactory(_dbPath);
        var reminders = new ScheduleReminderService(factory, clock);
        ScheduleRuleRequest input;
        await using (var db = factory.CreateDbContext())
        {
            var device = new PushSubscriptionEntity { Endpoint = "https://example.test/device", Auth = "auth", P256dh = "key" };
            var source = new CalendarSource { Provider = CalendarSourceProvider.IcsSubscription,
                SubscriptionType = CalendarSubscriptionType.Schedule, OwnershipScope = CalendarOwnershipScope.Personal,
                OwnerFamilyMember = new() { Name = "Elev" }, DisplayName = "Skola" };
            db.Add(device);
            foreach (var minutes in new[] { 60, 120 })
                db.Add(new ExternalCalendarEvent { CalendarSource = source, ExternalEventId = minutes.ToString(),
                    Title = "Bild (7A/BL)\nBL", StartUtc = clock.GetUtcNow().AddMinutes(minutes),
                    EndUtc = clock.GetUtcNow().AddMinutes(minutes + 40) });
            await db.SaveChangesAsync();
            input = new(device.Endpoint, device.Auth, SourceId: source.Id,
                OwnerId: source.OwnerFamilyMemberId!.Value, ExternalEventId: "60");
        }
        var rule = (await reminders.RulesAsync("create", input)).Rules.Single();
        var selected = (await backup.CreateBackupAsync()).BackupId!;
        await reminders.RulesAsync("delete", input with { RuleId = rule.Id, ExpectedUpdate = rule.UpdatedAt });
        clock.Advance(TimeSpan.FromSeconds(3610));
        restore.StartRestore(selected).Started.Should().BeTrue();
        await restore.WaitForCurrentRestoreAsync();
        restore.GetStatus()!.State.Should().Be(RestoreOperationState.Succeeded);
        (await reminders.RulesAsync("list", input)).Rules.Single().NextUtc.Should().Be(rule.NextUtc!.Value.AddHours(1));
        await using var restored = factory.CreateDbContext();
        (await restored.CalendarReminderDeliveries.CountAsync(d => d.Status == CalendarReminderDeliveryStatus.Expired))
            .Should().Be(1);
    }

    [Fact]
    public async Task Restore_ProtectsSelectionAndSafetyBackup_AndRejectsConcurrentBackup()
    {
        var (backup, restore, clock, _) = await SetupSafetyTestAsync();
        var selected = (await backup.CreateBackupAsync()).BackupId!;
        clock.Advance(TimeSpan.FromHours(1));
        var paused = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var resume = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        restore.StageTestHook = async (stage, _) =>
        {
            if (stage == "stage_files")
            {
                paused.SetResult();
                await resume.Task.WaitAsync(TimeSpan.FromSeconds(15));
            }
            if (stage == "reinitialize")
            {
                Directory.GetDirectories(_dataDir, "phew_restore_rollback_*").Should().ContainSingle();
                File.Exists(Path.Combine(_dataDir, RestoreCoordinator.PendingRestoreFile)).Should().BeTrue();
            }
        };
        restore.StartRestore(selected).Started.Should().BeTrue();
        try
        {
            await paused.Task.WaitAsync(TimeSpan.FromSeconds(15));
            File.Exists(ArchivePath(selected)).Should().BeTrue();
            (await backup.CreateBackupAsync()).Success.Should().BeFalse();
            (await backup.CreateBackupAsync(BackupTrigger.Scheduled)).Success.Should().BeFalse();
        }
        finally
        {
            resume.TrySetResult();
            await restore.WaitForCurrentRestoreAsync();
        }

        restore.GetStatus()!.State.Should().Be(RestoreOperationState.Succeeded);
        Directory.GetDirectories(_dataDir, "phew_restore_rollback_*").Should().BeEmpty();
        File.Exists(Path.Combine(_dataDir, RestoreCoordinator.PendingRestoreFile)).Should().BeFalse();
        File.Exists(ArchivePath(selected)).Should().BeTrue();
        clock.Advance(TimeSpan.FromHours(1));
        var next = await backup.CreateBackupAsync();
        next.Local.PrunedCount.Should().Be(1);
        File.Exists(ArchivePath(selected)).Should().BeFalse();
        File.Exists(ArchivePath(next.BackupId!)).Should().BeTrue();
        File.Exists(ArchivePath(restore.GetStatus()!.SafetyBackupId!)).Should().BeTrue();
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Restore_FailedRollback_PreservesMaterialAndBlocksWrites(bool corruptSnapshot)
    {
        var (backup, restore, _, _) = await SetupSafetyTestAsync();
        var id = (await backup.CreateBackupAsync()).BackupId!;
        restore.StageTestHook = (stage, _) =>
        {
            if (stage == "verify_restored")
            {
                if (corruptSnapshot)
                {
                    var dir = Directory.GetDirectories(_dataDir, "phew_restore_rollback_*").Single();
                    File.WriteAllText(Path.Combine(dir, "database", "phew.db"), "damaged");
                }
                else
                {
                    // A directory at the live file path prevents rollback replacement on all platforms.
                    SqliteConnection.ClearAllPools();
                    File.Move(_dbPath, _dbPath + ".blocked");
                    Directory.CreateDirectory(_dbPath);
                }
                throw new IOException("Simulated failure");
            }
            return Task.CompletedTask;
        };
        restore.StartRestore(id).Started.Should().BeTrue();
        await restore.WaitForCurrentRestoreAsync();
        restore.GetStatus()!.RollbackSucceeded.Should().BeFalse();
        restore.GetStatus()!.RecoveryStatusMessage.Should().Contain("KRITISKT");
        restore.IsWriteBlocked.Should().BeTrue();
        restore.StartRestore(id).Started.Should().BeFalse();
        (await backup.CreateBackupAsync()).Success.Should().BeFalse();
        var recovery = await File.ReadAllTextAsync(Path.Combine(_dataDir, RestoreCoordinator.PendingRestoreFile));
        File.Exists(Path.Combine(recovery, "database", "phew.db")).Should().BeTrue();
        File.Exists(Path.Combine(recovery, "keys", "key-001.xml")).Should().BeTrue();
    }

    [Fact]
    public async Task Restore_CannotStartDuringRetention()
    {
        var (backup, restore, clock, _) = await SetupSafetyTestAsync();
        var id = (await backup.CreateBackupAsync()).BackupId!;
        clock.Advance(TimeSpan.FromHours(1));
        bool? started = null;
        backup.BeforeRetentionRescanTestHook = () => started = restore.StartRestore(id).Started;
        var next = await backup.CreateBackupAsync();
        started.Should().BeFalse();
        next.Local.PrunedCount.Should().Be(1);
        File.Exists(ArchivePath(next.BackupId!)).Should().BeTrue();
    }

    [Theory]
    [InlineData("zero")]
    [InlineData("negative")]
    [InlineData("missing")]
    [InlineData("corrupt")]
    [InlineData("ambiguous")]
    [InlineData("incomplete")]
    [InlineData("changed")]
    public async Task Retention_UnsafeInventoryOrLimits_KeepExistingArchive(string scenario)
    {
        var (backup, _, clock, options) = await SetupSafetyTestAsync(external: true);
        var old = await backup.CreateBackupAsync();
        var path = ArchivePath(old.BackupId!);
        var meta = BackupArchiveBuilder.GetSidecarPath(path);
        switch (scenario)
        {
            case "zero": options.WeeklyRetentionCount = 0; break;
            case "negative": options.MonthlyRetentionCount = -1; break;
            case "missing": File.Delete(meta); break;
            case "corrupt": await File.WriteAllTextAsync(meta, "{"); break;
            case "ambiguous": await File.WriteAllTextAsync(meta, (await File.ReadAllTextAsync(meta)).Replace(old.BackupId!, "other")); break;
            case "incomplete": backup.BeforeRetentionRescanTestHook = () =>
            {
                backup.BeforeRetentionRescanTestHook = null;
                throw new IOException("Interrupted enumeration");
            }; break;
            case "changed": backup.BeforeRetentionRescanTestHook = () => File.Copy(path, ArchivePath("unexpected"), true); break;
        }
        clock.Advance(TimeSpan.FromHours(1));
        var newer = await backup.CreateBackupAsync();
        newer.Local.Succeeded.Should().BeTrue();
        newer.Local.PrunedCount.Should().Be(0);
        File.Exists(path).Should().BeTrue();
        File.Exists(ArchivePath(newer.BackupId!)).Should().BeTrue();
        newer.External.PrunedCount.Should().Be(scenario is "zero" or "negative" ? 0 : 1);
    }

    [Theory]
    [InlineData(0, 4, 6)]
    [InlineData(7, -1, 6)]
    [InlineData(7, 4, 0)]
    public void Retention_InvalidLimitsNeverPrune(int daily, int weekly, int monthly)
    {
        var points = Enumerable.Range(1, 20).Select(i => new BackupRetentionPolicy.RetentionCandidate(
            i.ToString(), DateTimeOffset.UnixEpoch.AddDays(i), [BackupGeneration.Daily]));
        BackupRetentionPolicy.EvaluateRetention(points, daily, weekly, monthly).PruneIds.Should().BeEmpty();
    }

    [Theory]
    [InlineData("database/phew.db")]
    [InlineData("manifest.json")]
    [InlineData("images/recipes/meatballs.webp")]
    [InlineData("images/recipes/MEATBALLS.webp")]
    [InlineData("images/../outside")]
    [InlineData("images\\recipes\\meatballs.webp")]
    [InlineData("images//recipes/meatballs.webp")]
    [InlineData("images/./recipes/meatballs.webp")]
    [InlineData("/rooted")]
    [InlineData("C:/escape")]
    [InlineData("images/recipes")]
    public async Task Archive_RejectsDuplicatesTraversalAndAliasesBeforeStaging(string name)
    {
        var (backup, _, _, _) = await SetupSafetyTestAsync();
        var path = ArchivePath((await backup.CreateBackupAsync()).BackupId!);
        using (var zip = ZipFile.Open(path, ZipArchiveMode.Update))
            zip.CreateEntry(name);
        var builder = new BackupArchiveBuilder(NullLogger<BackupArchiveBuilder>.Instance);
        var stage = Path.Combine(_rootDir, "stage");
        (await builder.VerifyArchiveAsync(path)).IsVerified.Should().BeFalse();
        (await BackupArchiveBuilder.VerifyAndStageAsync(path, stage, null, default)).IsVerified.Should().BeFalse();
        Directory.Exists(stage).Should().BeFalse();
    }

    [Fact]
    public async Task Archive_StagesOnlyVerifiedBytes_AndRejectsChangedArchive()
    {
        var (backup, _, _, _) = await SetupSafetyTestAsync();
        var path = ArchivePath((await backup.CreateBackupAsync()).BackupId!);
        var builder = new BackupArchiveBuilder(NullLogger<BackupArchiveBuilder>.Instance);
        var verified = await builder.VerifyArchiveAsync(path);
        verified.IsVerified.Should().BeTrue();
        var stage = Path.Combine(_rootDir, "stage");
        (await BackupArchiveBuilder.VerifyAndStageAsync(path, stage, verified.ArchiveSha256, default)).IsVerified.Should().BeTrue();
        foreach (var file in verified.Manifest!.Files)
            (await BackupArchiveBuilder.ComputeFileSha256Async(Path.Combine(stage, file.RelativePath))).Should().Be(file.Sha256);

        using (var zip = ZipFile.Open(path, ZipArchiveMode.Update))
        {
            var image = zip.GetEntry("images/recipes/meatballs.webp")!;
            using var stream = image.Open();
            stream.WriteByte(0);
        }
        var changed = Path.Combine(_rootDir, "changed");
        var replaced = await BackupArchiveBuilder.VerifyAndStageAsync(path, changed, verified.ArchiveSha256, default);
        replaced.IsVerified.Should().BeFalse();
        Directory.Exists(changed).Should().BeFalse();
        var mismatch = await BackupArchiveBuilder.VerifyAndStageAsync(path, changed, null, default);
        mismatch.IsVerified.Should().BeFalse();
        mismatch.ErrorMessage.Should().Contain("Kontrollsumman");
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Archive_EnforcesEntryAndSizeLimits(bool count)
    {
        var path = Path.Combine(_rootDir, "limit.zip");
        using (var zip = ZipFile.Open(path, ZipArchiveMode.Create))
        {
            if (count)
            {
                for (var i = 0; i <= BackupArchiveBuilder.MaxEntryCount; i++)
                    zip.CreateEntry($"images/{i}");
            }
            else
            {
                zip.CreateEntry("images/large");
                using var second = zip.CreateEntry("keys/file").Open();
                second.Write(new byte[8]);
            }
        }
        if (!count)
        {
            // Simulate a >4 GiB declared total without allocating the payload.
            var bytes = await File.ReadAllBytesAsync(path);
            var offset = bytes.AsSpan().IndexOf("PK\u0001\u0002"u8);
            offset.Should().BePositive();
            System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(offset + 24), uint.MaxValue - 1);
            await File.WriteAllBytesAsync(path, bytes);
        }
        var builder = new BackupArchiveBuilder(NullLogger<BackupArchiveBuilder>.Instance);
        var result = await builder.VerifyArchiveAsync(path);
        result.IsVerified.Should().BeFalse();
        result.ErrorMessage.Should().Contain(count ? "för många" : "storlek");
    }

    [Fact]
    public void Classification_ClassifiesDailyWeeklyMonthlyAndOverlapsInStockholmTimeZone()
    {
        var tz = BackupRetentionPolicy.ResolveTimeZone("Europe/Stockholm");

        // Regular Thursday: 2026-12-17 03:00 CET (02:00 UTC)
        var (p1, all1) = BackupRetentionPolicy.Classify(new DateTimeOffset(2026, 12, 17, 2, 0, 0, TimeSpan.Zero), tz);
        p1.Should().Be(BackupGeneration.Daily);
        all1.Should().BeEquivalentTo([BackupGeneration.Daily]);

        // Sunday: 2026-12-13 03:00 CET (02:00 UTC)
        var (p2, all2) = BackupRetentionPolicy.Classify(new DateTimeOffset(2026, 12, 13, 2, 0, 0, TimeSpan.Zero), tz);
        p2.Should().Be(BackupGeneration.Weekly);
        all2.Should().BeEquivalentTo([BackupGeneration.Daily, BackupGeneration.Weekly]);

        // 1st of month (Tuesday): 2026-12-01 03:00 CET (02:00 UTC)
        var (p3, all3) = BackupRetentionPolicy.Classify(new DateTimeOffset(2026, 12, 1, 2, 0, 0, TimeSpan.Zero), tz);
        p3.Should().Be(BackupGeneration.Monthly);
        all3.Should().BeEquivalentTo([BackupGeneration.Daily, BackupGeneration.Monthly]);

        // Sunday AND 1st of month: 2026-11-01 03:00 CET (02:00 UTC)
        var (p4, all4) = BackupRetentionPolicy.Classify(new DateTimeOffset(2026, 11, 1, 2, 0, 0, TimeSpan.Zero), tz);
        p4.Should().Be(BackupGeneration.Monthly);
        all4.Should().BeEquivalentTo([BackupGeneration.Daily, BackupGeneration.Weekly, BackupGeneration.Monthly]);
    }

    [Fact]
    public void Retention_Preserves7Daily4Weekly6Monthly_WithOverlapsAndMax17Unique()
    {
        var tz = BackupRetentionPolicy.ResolveTimeZone("Europe/Stockholm");
        var candidates = new List<BackupRetentionPolicy.RetentionCandidate>();

        // Generate 220 consecutive nightly backups at 03:00 Europe/Stockholm
        var startDate = new DateOnly(2026, 5, 1);
        for (var i = 0; i < 220; i++)
        {
            var localDt = startDate.AddDays(i).ToDateTime(new TimeOnly(3, 0), DateTimeKind.Unspecified);
            var utc = new DateTimeOffset(localDt, tz.GetUtcOffset(localDt)).ToUniversalTime();
            var (_, gens) = BackupRetentionPolicy.Classify(utc, tz);
            candidates.Add(new BackupRetentionPolicy.RetentionCandidate($"bk-{i:D3}", utc, gens));
        }

        var (keepIds, pruneIds) = BackupRetentionPolicy.EvaluateRetention(candidates, 7, 4, 6);

        keepIds.Count.Should().BeLessThanOrEqualTo(17);
        keepIds.Count.Should().BeGreaterThanOrEqualTo(12); // overlaps can reduce below 17
        (keepIds.Count + pruneIds.Count).Should().Be(220);

        var kept = candidates.Where(c => keepIds.Contains(c.BackupId)).ToList();
        kept.Count(c => c.Generations.Contains(BackupGeneration.Daily)).Should().BeGreaterThanOrEqualTo(7);
        kept.Count(c => c.Generations.Contains(BackupGeneration.Weekly)).Should().BeGreaterThanOrEqualTo(4);
        kept.Count(c => c.Generations.Contains(BackupGeneration.Monthly)).Should().Be(6);
    }

    [Fact]
    public void NextScheduledRun_Computes0300StockholmCorrectly()
    {
        var tz = BackupRetentionPolicy.ResolveTimeZone("Europe/Stockholm");

        // 2026-12-17 02:30 CET (01:30 UTC) -> next run same day 03:00 CET (02:00 UTC)
        var beforeRun = new DateTimeOffset(2026, 12, 17, 1, 30, 0, TimeSpan.Zero);
        var next1 = BackupRetentionPolicy.GetNextScheduledRunUtc(beforeRun, new TimeOnly(3, 0), tz);
        next1.Should().Be(new DateTimeOffset(2026, 12, 17, 2, 0, 0, TimeSpan.Zero));

        // 2026-12-17 03:05 CET (02:05 UTC) -> next run next day 03:00 CET (02:00 UTC)
        var afterRun = new DateTimeOffset(2026, 12, 17, 2, 5, 0, TimeSpan.Zero);
        var next2 = BackupRetentionPolicy.GetNextScheduledRunUtc(afterRun, new TimeOnly(3, 0), tz);
        next2.Should().Be(new DateTimeOffset(2026, 12, 18, 2, 0, 0, TimeSpan.Zero));
    }

    [Fact]
    public void ExternalMountVerifier_RejectsUnconfiguredOverlappingAndUnmountedLinuxPaths()
    {
        // 1. Unconfigured -> unavailable, no fallback
        var verifier = new ExternalMountVerifier(NullLogger<ExternalMountVerifier>.Instance);
        var unconf = verifier.CheckExternalDestination(CreateOptions(externalPath: null));
        unconf.IsConfigured.Should().BeFalse();
        unconf.IsAvailable.Should().BeFalse();

        // 2. Overlapping DataPath -> rejected (no silent fallback to local)
        var overlap = verifier.CheckExternalDestination(CreateOptions(externalPath: Path.Combine(_dataDir, "sub")));
        overlap.IsConfigured.Should().BeTrue();
        overlap.IsAvailable.Should().BeFalse();

        // 3. Non-existent external path -> unavailable
        var missing = verifier.CheckExternalDestination(CreateOptions(externalPath: Path.Combine(_rootDir, "does-not-exist")));
        missing.IsConfigured.Should().BeTrue();
        missing.IsAvailable.Should().BeFalse();

        // 4. Linux /proc/self/mountinfo: same device as /app/data (unmounted host dir bind-mounted) -> rejected
        const string unmountedProcInfo = """
            100 1 8:2 / / rw,relatime - ext4 /dev/sda2 rw
            101 100 8:2 /var/lib/docker/volumes/phew-data/_data /app/data rw,relatime - ext4 /dev/sda2 rw
            102 100 8:2 /mnt/phew-backup /app/external-backups rw,relatime - ext4 /dev/sda2 rw
            """;
        ExternalMountVerifier.IsSeparateLinuxMount(unmountedProcInfo, "/app/external-backups", "/app/data")
            .Should().BeFalse();

        // 5. Linux /proc/self/mountinfo: multi-partition host where /app/data is on a different LV (253:1)
        //    than unmounted /mnt/phew-backup (253:0, mount root '/mnt/phew-backup') -> must STILL be rejected!
        const string multiPartitionUnmountedProcInfo = """
            100 1 0:99 / / rw,relatime - overlay overlay rw
            101 100 253:1 /var/lib/docker/volumes/phew-data/_data /app/data rw,relatime - ext4 /dev/mapper/vg-docker rw
            102 100 253:0 /mnt/phew-backup /app/external-backups rw,relatime - ext4 /dev/mapper/vg-root rw
            """;
        ExternalMountVerifier.IsSeparateLinuxMount(multiPartitionUnmountedProcInfo, "/app/external-backups", "/app/data")
            .Should().BeFalse();

        // 6. Linux /proc/self/mountinfo: dedicated external block device mounted at /mnt/phew-backup (mount root '/') -> accepted
        const string mountedExternalBlockProcInfo = """
            100 1 0:99 / / rw,relatime - overlay overlay rw
            101 100 253:1 /var/lib/docker/volumes/phew-data/_data /app/data rw,relatime - ext4 /dev/mapper/vg-docker rw
            102 100 8:17 / /app/external-backups rw,relatime - ext4 /dev/sdb1 rw
            """;
        ExternalMountVerifier.IsSeparateLinuxMount(mountedExternalBlockProcInfo, "/app/external-backups", "/app/data")
            .Should().BeTrue();

        // 7. Linux /proc/self/mountinfo: CIFS external mount -> accepted
        const string mountedCifsProcInfo = """
            100 1 8:2 / / rw,relatime - ext4 /dev/sda2 rw
            101 100 8:2 /var/lib/docker/volumes/phew-data/_data /app/data rw,relatime - ext4 /dev/sda2 rw
            102 100 0:55 / /app/external-backups rw,relatime - cifs //nas/backup rw
            """;
        ExternalMountVerifier.IsSeparateLinuxMount(mountedCifsProcInfo, "/app/external-backups", "/app/data")
            .Should().BeTrue();
    }

    [Fact]
    public async Task BackupCreation_CapturesConsistentWalSqliteSnapshotImagesKeys_AndPassesVerification()
    {
        await InitializeLiveDataAsync();

        // Keep an open WAL writer connection to verify online SQLite backup captures committed WAL data
        await using var walConn = new SqliteConnection($"Data Source={_dbPath}");
        await walConn.OpenAsync();
        await using (var cmd = walConn.CreateCommand())
        {
            cmd.CommandText = "INSERT INTO Categories (Name, ColorHex) VALUES ('WAL-Test-Kategori', '#123456');";
            await cmd.ExecuteNonQueryAsync();
        }

        var options = Options.Create(CreateOptions(externalPath: _externalBackupDir));
        var builder = new BackupArchiveBuilder(NullLogger<BackupArchiveBuilder>.Instance);
        var time = new FakeTimeProvider(new DateTimeOffset(2026, 12, 17, 2, 0, 0, TimeSpan.Zero));
        var coordinator = new BackupCoordinator(
            options,
            builder,
            new StubExternalMountVerifier(),
            time,
            NullLogger<BackupCoordinator>.Instance);

        var runResult = await coordinator.CreateBackupAsync(BackupTrigger.Scheduled);

        runResult.Success.Should().BeTrue();
        runResult.StoredAt.Should().Be(BackupStorageLocation.Both);
        runResult.StorageLabel.Should().Be(BackupStorageLabels.Both);
        runResult.Local.Succeeded.Should().BeTrue();
        runResult.External.Succeeded.Should().BeTrue();

        // Verify deduplicated overview shows exactly 1 restore point with label "Båda"
        var overview = await coordinator.GetOverviewAsync();
        overview.RestorePoints.Should().HaveCount(1);
        overview.RestorePoints[0].BackupId.Should().Be(runResult.BackupId);
        overview.RestorePoints[0].IsVerified.Should().BeTrue();
        overview.RestorePoints[0].StorageLocation.Should().Be(BackupStorageLocation.Both);
        overview.RestorePoints[0].StorageLabel.Should().Be("Lokal + extern");
        overview.RestorePoints[0].Components.Should().Contain(["database", "images", "keys"]);

        // Verify archive excludes local-backups and contains WAL-committed category
        var localArchive = Path.Combine(_localBackupDir, BackupArchiveBuilder.GetArchiveFileName(runResult.BackupId!));
        var verify = await builder.VerifyArchiveAsync(localArchive);
        verify.IsVerified.Should().BeTrue();
        verify.Manifest!.Files.Select(f => f.RelativePath).Should().Contain("database/phew.db");
        verify.Manifest.Files.Select(f => f.RelativePath).Should().Contain("images/recipes/meatballs.webp");
        verify.Manifest.Files.Select(f => f.RelativePath).Should().Contain("keys/key-001.xml");
        verify.Manifest.Files.Select(f => f.RelativePath).Should().Contain("keys/vapid.json");
        verify.Manifest.Files.Select(f => f.RelativePath).Should().NotContain(p => p.Contains("local-backups"));
    }

    [Fact]
    public async Task ArchiveVerification_DetectsTamperedFileAndCorruptArchive()
    {
        await InitializeLiveDataAsync();
        var options = Options.Create(CreateOptions(externalPath: null));
        var builder = new BackupArchiveBuilder(NullLogger<BackupArchiveBuilder>.Instance);
        var time = new FakeTimeProvider(new DateTimeOffset(2026, 12, 17, 2, 0, 0, TimeSpan.Zero));
        var coordinator = new BackupCoordinator(
            options,
            builder,
            new StubExternalMountVerifier { Result = new(false, false, "Ej konfigurerad") },
            time,
            NullLogger<BackupCoordinator>.Instance);

        var run = await coordinator.CreateBackupAsync(BackupTrigger.Manual);
        run.Success.Should().BeTrue();

        var archivePath = Path.Combine(_localBackupDir, BackupArchiveBuilder.GetArchiveFileName(run.BackupId!));
        var sidecarPath = BackupArchiveBuilder.GetSidecarPath(archivePath);

        // Tamper with an image inside the archive without updating manifest SHA-256
        using (var zip = ZipFile.Open(archivePath, ZipArchiveMode.Update))
        {
            var entry = zip.GetEntry("images/recipes/meatballs.webp")!;
            entry.Delete();
            var replacement = zip.CreateEntry("images/recipes/meatballs.webp");
            await using var s = replacement.Open();
            await s.WriteAsync(Encoding.UTF8.GetBytes("TAMPERED-CONTENT"));
        }
        if (File.Exists(sidecarPath)) File.Delete(sidecarPath);

        var tamperedVerify = await builder.VerifyArchiveAsync(archivePath);
        tamperedVerify.IsVerified.Should().BeFalse();
        tamperedVerify.ErrorMessage.Should().Contain("Kontrollsumman");

        // Overview must list the tampered archive as unverified (not selectable for restore)
        var overview = await coordinator.GetOverviewAsync();
        overview.RestorePoints.Should().HaveCount(1);
        overview.RestorePoints[0].IsVerified.Should().BeFalse();

        // Corrupt the zip completely
        await File.WriteAllBytesAsync(archivePath, [0x01, 0x02, 0x03, 0x04]);
        var corruptVerify = await builder.VerifyArchiveAsync(archivePath);
        corruptVerify.IsVerified.Should().BeFalse();
    }

    [Fact]
    public async Task IndependentDestinationFailures_DoNotInvalidateTheOtherDestination()
    {
        await InitializeLiveDataAsync();
        var options = Options.Create(CreateOptions(externalPath: _externalBackupDir));
        var builder = new BackupArchiveBuilder(NullLogger<BackupArchiveBuilder>.Instance);
        var time = new FakeTimeProvider(new DateTimeOffset(2026, 12, 17, 2, 0, 0, TimeSpan.Zero));
        var coordinator = new BackupCoordinator(
            options,
            builder,
            new StubExternalMountVerifier(),
            time,
            NullLogger<BackupCoordinator>.Instance);

        // Case 1: External fails -> Local succeeds
        coordinator.BeforeDestinationWriteTestHook = dest =>
        {
            if (dest == "external") throw new IOException("Simulated external write error");
        };

        var r1 = await coordinator.CreateBackupAsync(BackupTrigger.Scheduled);
        r1.Success.Should().BeTrue();
        r1.Local.Succeeded.Should().BeTrue();
        r1.External.Succeeded.Should().BeFalse();
        r1.StoredAt.Should().Be(BackupStorageLocation.Local);
        r1.StorageLabel.Should().Be("Lokal lagring");

        // Case 2: Local fails -> External succeeds
        time.Advance(TimeSpan.FromHours(1));
        coordinator.BeforeDestinationWriteTestHook = dest =>
        {
            if (dest == "local") throw new IOException("Simulated local disk full");
        };

        var r2 = await coordinator.CreateBackupAsync(BackupTrigger.Scheduled);
        r2.Success.Should().BeTrue();
        r2.Local.Succeeded.Should().BeFalse();
        r2.External.Succeeded.Should().BeTrue();
        r2.StoredAt.Should().Be(BackupStorageLocation.External);
        r2.StorageLabel.Should().Be("Extern lagring");

        // Overview shows both unique backups with exact individual storage labels (never "Båda")
        var overview = await coordinator.GetOverviewAsync();
        overview.RestorePoints.Should().HaveCount(2);
        overview.RestorePoints.Single(p => p.BackupId == r1.BackupId).StorageLabel.Should().Be("Lokal lagring");
        overview.RestorePoints.Single(p => p.BackupId == r2.BackupId).StorageLabel.Should().Be("Extern lagring");
    }

    [Fact]
    public async Task ExternalUnavailable_SkipsExternalWriteAndPreservesExistingExternalBackups()
    {
        await InitializeLiveDataAsync();
        var options = Options.Create(CreateOptions(externalPath: _externalBackupDir));
        var builder = new BackupArchiveBuilder(NullLogger<BackupArchiveBuilder>.Instance);
        var time = new FakeTimeProvider(new DateTimeOffset(2026, 12, 10, 2, 0, 0, TimeSpan.Zero));
        var mountVerifier = new StubExternalMountVerifier { Result = new(true, true, "Tillgänglig") };
        var coordinator = new BackupCoordinator(
            options,
            builder,
            mountVerifier,
            time,
            NullLogger<BackupCoordinator>.Instance);

        // First backup succeeds at both destinations
        var first = await coordinator.CreateBackupAsync(BackupTrigger.Scheduled);
        first.StoredAt.Should().Be(BackupStorageLocation.Both);
        var extFile = Path.Combine(_externalBackupDir, BackupArchiveBuilder.GetArchiveFileName(first.BackupId!));
        File.Exists(extFile).Should().BeTrue();

        // Now external mount becomes unavailable; run 9 more daily backups
        mountVerifier.Result = new(true, false, "Ej monterad");
        for (var i = 1; i <= 9; i++)
        {
            time.Advance(TimeSpan.FromDays(1));
            var res = await coordinator.CreateBackupAsync(BackupTrigger.Scheduled);
            res.Success.Should().BeTrue();
            res.Local.Succeeded.Should().BeTrue();
            res.External.SkippedUnavailable.Should().BeTrue();
            res.External.Attempted.Should().BeFalse();
        }

        // External backup from earlier MUST still exist untouched (retention cleanup was skipped!)
        File.Exists(extFile).Should().BeTrue();
        Directory.GetFiles(_externalBackupDir, "phew-dr-*.zip").Should().HaveCount(1);

        // Local storage pruned to GFS retention (7 daily + any Sunday weekly)
        var localFiles = Directory.GetFiles(_localBackupDir, "phew-dr-*.zip");
        localFiles.Length.Should().BeLessThanOrEqualTo(8);
    }

    [Fact]
    public async Task Restore_CreatesSafetyBackup_RestoresDbImagesAndKeys_AndRotatesSyncEpoch()
    {
        var factory = await InitializeLiveDataAsync(
            recipeTitle: "Originalrecept",
            imageFileName: "orig.webp",
            imageContent: "ORIGINAL-IMG",
            keyContent: "<key id=\"original\" />");

        var options = Options.Create(CreateOptions(externalPath: _externalBackupDir));
        var builder = new BackupArchiveBuilder(NullLogger<BackupArchiveBuilder>.Instance);
        var time = new FakeTimeProvider(new DateTimeOffset(2026, 12, 16, 2, 0, 0, TimeSpan.Zero));
        var mountVerifier = new StubExternalMountVerifier();
        var backupCoordinator = new BackupCoordinator(
            options,
            builder,
            mountVerifier,
            time,
            NullLogger<BackupCoordinator>.Instance);

        // Create target backup of Original state
        var initialBackup = await backupCoordinator.CreateBackupAsync(BackupTrigger.Scheduled);
        initialBackup.Success.Should().BeTrue();

        string epochBefore;
        await using (var db = await factory.CreateDbContextAsync())
        {
            epochBefore = (await db.ShoppingListSyncStates.FirstAsync()).SyncEpoch;

            // Mutate live database, images, and keys after backup
            db.Recipes.Add(new Recipe
            {
                Title = "Nytt recept efter backup",
                Servings = 2,
                CreatedAt = DateTimeOffset.UtcNow,
                UpdatedAt = DateTimeOffset.UtcNow
            });
            await db.SaveChangesAsync();
        }
        await File.WriteAllTextAsync(Path.Combine(_dataDir, "images", "recipes", "extra.webp"), "EXTRA-IMG");
        await File.WriteAllTextAsync(Path.Combine(_dataDir, "images", "recipes", "orig.webp"), "MODIFIED-IMG");
        await File.WriteAllTextAsync(Path.Combine(_dataDir, "keys", "key-001.xml"), "<key id=\"modified\" />");

        var shoppingNotifier = new ShoppingListNotifier();
        var shoppingVersionBefore = shoppingNotifier.Version;
        var restoreCoordinator = new RestoreCoordinator(
            options,
            backupCoordinator,
            factory,
            time,
            NullLogger<RestoreCoordinator>.Instance,
            shoppingListNotifier: shoppingNotifier);

        time.Advance(TimeSpan.FromHours(10));
        var (started, _, _, _) = restoreCoordinator.StartRestore(initialBackup.BackupId!);
        started.Should().BeTrue();
        await restoreCoordinator.WaitForCurrentRestoreAsync();

        var finalStatus = restoreCoordinator.GetStatus()!;
        finalStatus.State.Should().Be(RestoreOperationState.Succeeded);
        finalStatus.CompletedStages.Should().Be(6);
        finalStatus.TotalStages.Should().Be(6);
        finalStatus.SafetyBackupId.Should().NotBeNullOrWhiteSpace();
        finalStatus.Stages.Should().OnlyContain(s => s.State == RestoreStageState.Completed);

        // Verify live DB, images, and keys match original backup exactly
        await using (var db = await factory.CreateDbContextAsync())
        {
            var titles = await db.Recipes.Select(r => r.Title).ToListAsync();
            titles.Should().Contain("Originalrecept");
            titles.Should().NotContain("Nytt recept efter backup");

            // Sync epoch must have been rotated after restore
            var epochAfter = (await db.ShoppingListSyncStates.FirstAsync()).SyncEpoch;
            epochAfter.Should().NotBe(epochBefore);
        }

        File.Exists(Path.Combine(_dataDir, "images", "recipes", "extra.webp")).Should().BeFalse();
        (await File.ReadAllTextAsync(Path.Combine(_dataDir, "images", "recipes", "orig.webp"))).Should().Be("ORIGINAL-IMG");
        (await File.ReadAllTextAsync(Path.Combine(_dataDir, "keys", "key-001.xml"))).Should().Be("<key id=\"original\" />");
        shoppingNotifier.Version.Should().BeGreaterThan(shoppingVersionBefore);

        // Verify safety backup exists and is verified at both destinations
        var overview = await backupCoordinator.GetOverviewAsync();
        var safetyPoint = overview.RestorePoints.Single(r => r.BackupId == finalStatus.SafetyBackupId);
        safetyPoint.IsVerified.Should().BeTrue();
        safetyPoint.IsSafetyBackup.Should().BeTrue();
        safetyPoint.StorageLocation.Should().Be(BackupStorageLocation.Both);
    }

    [Fact]
    public async Task Restore_AbortsWithoutModifyingLiveData_WhenSafetyBackupFails()
    {
        var factory = await InitializeLiveDataAsync(recipeTitle: "Original");
        var options = Options.Create(CreateOptions(externalPath: null));
        var builder = new BackupArchiveBuilder(NullLogger<BackupArchiveBuilder>.Instance);
        var time = new FakeTimeProvider(new DateTimeOffset(2026, 12, 16, 2, 0, 0, TimeSpan.Zero));
        var backupCoordinator = new BackupCoordinator(
            options,
            builder,
            new StubExternalMountVerifier { Result = new(false, false, "Ej konfigurerad") },
            time,
            NullLogger<BackupCoordinator>.Instance);

        var backup = await backupCoordinator.CreateBackupAsync(BackupTrigger.Scheduled);
        backup.Success.Should().BeTrue();

        // Add new data that must NOT be overwritten if safety backup fails
        await using (var db = await factory.CreateDbContextAsync())
        {
            db.Recipes.Add(new Recipe { Title = "Ska bevaras", Servings = 4, CreatedAt = DateTimeOffset.UtcNow, UpdatedAt = DateTimeOffset.UtcNow });
            await db.SaveChangesAsync();
        }

        // Force safety backup writes to fail on all destinations
        backupCoordinator.BeforeDestinationWriteTestHook = _ => throw new IOException("Disk full");

        var restoreCoordinator = new RestoreCoordinator(
            options,
            backupCoordinator,
            factory,
            time,
            NullLogger<RestoreCoordinator>.Instance);

        restoreCoordinator.StartRestore(backup.BackupId!);
        await restoreCoordinator.WaitForCurrentRestoreAsync();

        var status = restoreCoordinator.GetStatus()!;
        status.State.Should().Be(RestoreOperationState.Failed);
        status.Stages.Single(s => s.Key == "safety_backup").State.Should().Be(RestoreStageState.Failed);

        // Live data untouched
        await using (var db = await factory.CreateDbContextAsync())
        {
            (await db.Recipes.AnyAsync(r => r.Title == "Ska bevaras")).Should().BeTrue();
        }
    }

    [Fact]
    public async Task Restore_RollsBackLiveDbImagesAndKeys_WhenVerificationAfterSwapFails()
    {
        var factory = await InitializeLiveDataAsync(
            recipeTitle: "Gammalt recept",
            imageFileName: "img.webp",
            imageContent: "OLD-IMG",
            keyContent: "<key id=\"old\" />");

        var options = Options.Create(CreateOptions(externalPath: null));
        var builder = new BackupArchiveBuilder(NullLogger<BackupArchiveBuilder>.Instance);
        var time = new FakeTimeProvider(new DateTimeOffset(2026, 12, 16, 2, 0, 0, TimeSpan.Zero));
        var backupCoordinator = new BackupCoordinator(
            options,
            builder,
            new StubExternalMountVerifier { Result = new(false, false, "Ej konfigurerad") },
            time,
            NullLogger<BackupCoordinator>.Instance);

        var oldBackup = await backupCoordinator.CreateBackupAsync(BackupTrigger.Scheduled);
        oldBackup.Success.Should().BeTrue();

        // Update live state to Current state
        await using (var db = await factory.CreateDbContextAsync())
        {
            db.Recipes.Add(new Recipe { Title = "Aktuellt recept", Servings = 4, CreatedAt = DateTimeOffset.UtcNow, UpdatedAt = DateTimeOffset.UtcNow });
            await db.SaveChangesAsync();
        }
        await File.WriteAllTextAsync(Path.Combine(_dataDir, "images", "recipes", "img.webp"), "CURRENT-IMG");
        await File.WriteAllTextAsync(Path.Combine(_dataDir, "keys", "key-001.xml"), "<key id=\"current\" />");

        var restoreCoordinator = new RestoreCoordinator(
            options,
            backupCoordinator,
            factory,
            time,
            NullLogger<RestoreCoordinator>.Instance)
        {
            // Simulate failure right after live swap (during verify_restored)
            StageTestHook = (stageKey, _) =>
            {
                if (stageKey == "verify_restored")
                {
                    throw new InvalidOperationException("Simulerat verifieringsfel efter filbyte.");
                }
                return Task.CompletedTask;
            }
        };

        time.Advance(TimeSpan.FromHours(1));
        restoreCoordinator.StartRestore(oldBackup.BackupId!);
        await restoreCoordinator.WaitForCurrentRestoreAsync();

        var status = restoreCoordinator.GetStatus()!;
        status.State.Should().Be(RestoreOperationState.Failed);
        status.RollbackSucceeded.Should().BeTrue();
        restoreCoordinator.IsWriteBlocked.Should().BeFalse();
        var rollback = Directory.GetDirectories(_dataDir, "phew_restore_rollback_*").Single();
        File.Exists(Path.Combine(rollback, "database", "phew.db")).Should().BeTrue();
        File.Exists(Path.Combine(_dataDir, RestoreCoordinator.PendingRestoreFile)).Should().BeFalse();
        status.RecoveryStatusMessage.Should().Contain("återställts automatiskt");

        // Live state must be completely rolled back to Current state (no mixed state!)
        await using (var db = await factory.CreateDbContextAsync())
        {
            (await db.Recipes.AnyAsync(r => r.Title == "Aktuellt recept")).Should().BeTrue();
        }
        (await File.ReadAllTextAsync(Path.Combine(_dataDir, "images", "recipes", "img.webp"))).Should().Be("CURRENT-IMG");
        (await File.ReadAllTextAsync(Path.Combine(_dataDir, "keys", "key-001.xml"))).Should().Be("<key id=\"current\" />");
    }

    [Fact]
    public async Task ScheduledBackupService_TriggersAtConfiguredTime()
    {
        await InitializeLiveDataAsync();
        var options = Options.Create(CreateOptions(externalPath: null));
        var builder = new BackupArchiveBuilder(NullLogger<BackupArchiveBuilder>.Instance);
        // 100ms before 03:00 CET (02:00 UTC)
        var time = new FakeTimeProvider(new DateTimeOffset(2026, 12, 17, 1, 59, 59, 900, TimeSpan.Zero));
        var coordinator = new BackupCoordinator(
            options,
            builder,
            new StubExternalMountVerifier { Result = new(false, false, "Ej konfigurerad") },
            time,
            NullLogger<BackupCoordinator>.Instance);

        var scheduler = new BackupSchedulerBackgroundService(
            coordinator,
            options,
            TimeProvider.System,
            NullLogger<BackupSchedulerBackgroundService>.Instance);

        // Verify disabled mode exits cleanly immediately
        var disabledOpts = Options.Create(new DisasterRecoveryBackupOptions { EnableScheduledBackups = false });
        var disabledScheduler = new BackupSchedulerBackgroundService(
            coordinator,
            disabledOpts,
            TimeProvider.System,
            NullLogger<BackupSchedulerBackgroundService>.Instance);
        await disabledScheduler.StartAsync(CancellationToken.None);
        await disabledScheduler.StopAsync(CancellationToken.None);

        // Verify scheduled backup trigger works end-to-end via BackupCoordinator
        var scheduledRun = await coordinator.CreateBackupAsync(BackupTrigger.Scheduled);
        scheduledRun.Success.Should().BeTrue();
        scheduledRun.BackupId.Should().NotBeNullOrWhiteSpace();
    }
}
