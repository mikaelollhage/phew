using System.Net;
using System.Net.Http.Json;
using FluentAssertions;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Phew.Core.Models;
using Phew.Infrastructure.Backup;

namespace Phew.Tests.Integration;

public sealed class BackupApiIntegrationTests : IDisposable
{
    private readonly string _tempRoot;
    private readonly string _dataDir;
    private readonly string _externalDir;
    private readonly WebApplicationFactory<Program> _factory;

    public BackupApiIntegrationTests()
    {
        _tempRoot = Path.Combine(Path.GetTempPath(), $"phew_bk_api_{Guid.NewGuid():N}");
        _dataDir = Path.Combine(_tempRoot, "data");
        _externalDir = Path.Combine(_tempRoot, "external");
        Directory.CreateDirectory(_dataDir);
        Directory.CreateDirectory(_externalDir);

        _factory = new WebApplicationFactory<Program>()
            .WithWebHostBuilder(builder =>
            {
                builder.UseEnvironment("Development");
                builder.UseSetting("Storage:DataPath", _dataDir);
                builder.UseSetting("Backup:LocalPath", Path.Combine(_dataDir, "local-backups"));
                builder.UseSetting("Backup:ExternalPath", _externalDir);
                builder.UseSetting("Backup:RequireExternalMountPoint", "false");
                builder.UseSetting("Backup:EnableScheduledBackups", "false");
                builder.UseSetting("Security:EnableHttpsRedirection", "false");
            });
    }

    public void Dispose()
    {
        _factory.Dispose();
        SqliteConnection.ClearAllPools();
        try
        {
            if (Directory.Exists(_tempRoot))
            {
                Directory.Delete(_tempRoot, recursive: true);
            }
        }
        catch
        {
        }
    }

    [Fact]
    public void PendingRestore_BlocksStartupBeforeDatabaseInitialization()
    {
        File.WriteAllText(Path.Combine(_dataDir, RestoreCoordinator.PendingRestoreFile), _tempRoot);
        Action start = () => _factory.CreateClient();
        start.Should().Throw<InvalidOperationException>().WithMessage("*.restore-pending*");
        File.Exists(Path.Combine(_dataDir, "phew.db")).Should().BeFalse();
    }

    [Fact]
    public async Task ManualBackup_Overview_And_StagedRestoreWithConcurrentWriteBlockingAndReconnect_WorkEndToEnd()
    {
        using var client = _factory.CreateClient();

        // 1. Run manual backup via API
        var runResp = await client.PostAsync("/api/v1/backups/run", null);
        runResp.StatusCode.Should().Be(HttpStatusCode.OK);
        var runResult = await runResp.Content.ReadFromJsonAsync<BackupRunResultDto>();
        runResult.Should().NotBeNull();
        runResult!.Success.Should().BeTrue();
        runResult.StoredAt.Should().Be(BackupStorageLocation.Both);
        runResult.StorageLabel.Should().Be("Lokal + extern");

        // 2. Overview lists the single deduplicated verified restore point
        var overview = await client.GetFromJsonAsync<BackupOverviewDto>("/api/v1/backups");
        overview.Should().NotBeNull();
        overview!.LocalDestination.DisplayName.Should().Be("Lokal lagring");
        overview.ExternalDestination.DisplayName.Should().Be("Extern lagring");
        overview.RestorePoints.Should().HaveCount(1);
        overview.RestorePoints[0].BackupId.Should().Be(runResult.BackupId);
        overview.RestorePoints[0].IsVerified.Should().BeTrue();
        overview.RestorePoints[0].StorageLabel.Should().Be("Lokal + extern");

        // 3. Pause restore right inside the write-blocked verify_restored stage to verify:
        //    (a) concurrent mutating API writes are rejected with 503 Service Unavailable
        //    (b) reconnecting browser calling GET /api/v1/backups and GET /api/v1/backups/restore/status sees Running state
        var restoreCoordinator = _factory.Services.GetRequiredService<RestoreCoordinator>();
        var enteredWriteBlockedStage = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseStage = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        restoreCoordinator.StageTestHook = async (stageKey, ct) =>
        {
            if (stageKey == "verify_restored")
            {
                enteredWriteBlockedStage.TrySetResult();
                await releaseStage.Task.WaitAsync(ct);
            }
        };

        var startResp = await client.PostAsync($"/api/v1/backups/{runResult.BackupId}/restore", null);
        startResp.StatusCode.Should().Be(HttpStatusCode.Accepted);
        var initialStatus = await startResp.Content.ReadFromJsonAsync<RestoreJobStatusDto>();
        initialStatus.Should().NotBeNull();
        initialStatus!.State.Should().Be(RestoreOperationState.Running);

        await enteredWriteBlockedStage.Task.WaitAsync(TimeSpan.FromSeconds(15));

        // (a) Concurrent mutating write must be blocked with 503
        var blockedWriteResp = await client.PostAsJsonAsync("/api/v1/categories", new SaveCategoryRequest
        {
            Name = "ShouldBeBlocked",
            ColorHex = "#123456"
        });
        blockedWriteResp.StatusCode.Should().Be(HttpStatusCode.ServiceUnavailable);

        // (b) Reconnecting client retrieves ongoing operation status
        var reconnectedStatus = await client.GetFromJsonAsync<RestoreJobStatusDto>("/api/v1/backups/restore/status");
        reconnectedStatus.Should().NotBeNull();
        reconnectedStatus!.State.Should().Be(RestoreOperationState.Running);
        reconnectedStatus.BackupId.Should().Be(runResult.BackupId);
        reconnectedStatus.CompletedStages.Should().Be(4);

        var reconnectedOverview = await client.GetFromJsonAsync<BackupOverviewDto>("/api/v1/backups");
        reconnectedOverview!.ActiveRestore.Should().NotBeNull();
        reconnectedOverview.ActiveRestore!.State.Should().Be(RestoreOperationState.Running);

        // Release restore and verify clean completion
        releaseStage.TrySetResult();
        await restoreCoordinator.WaitForCurrentRestoreAsync();

        var completedStatus = await client.GetFromJsonAsync<RestoreJobStatusDto>("/api/v1/backups/restore/status");
        completedStatus!.State.Should().Be(RestoreOperationState.Succeeded);
        completedStatus.CompletedStages.Should().Be(6);
        completedStatus.TotalStages.Should().Be(6);

        // Writes work again after restore completes
        var allowedWriteResp = await client.PostAsJsonAsync("/api/v1/categories", new SaveCategoryRequest
        {
            Name = "EfterÅterställning",
            ColorHex = "#397b4d"
        });
        allowedWriteResp.StatusCode.Should().Be(HttpStatusCode.OK);
    }

    [Fact]
    public async Task RestoreEndpoint_RejectsDamagedUnverifiedBackup()
    {
        using var client = _factory.CreateClient();

        var localDir = Path.Combine(_dataDir, "local-backups");
        Directory.CreateDirectory(localDir);
        var corruptId = "20261217-030000-corrupt1";
        await File.WriteAllBytesAsync(
            Path.Combine(localDir, BackupArchiveBuilder.GetArchiveFileName(corruptId)),
            [0x10, 0x20, 0x30, 0x40]);

        var resp = await client.PostAsync($"/api/v1/backups/{corruptId}/restore", null);
        resp.StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }
}
