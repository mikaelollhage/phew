using System.Net;
using System.Net.Http.Json;
using System.Text;
using FluentAssertions;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Phew.Core.Models;
using Phew.Infrastructure.Services;

namespace Phew.Tests.Integration;

[Collection("IntegrationTests")]
public class ShoppingListSyncApiTests : IDisposable
{
    private readonly string _tempDataPath;
    private readonly string? _previousStorageEnv;

    public ShoppingListSyncApiTests()
    {
        _tempDataPath = Path.Combine(Path.GetTempPath(), $"phew_sync_api_test_{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempDataPath);
        Directory.CreateDirectory(Path.Combine(_tempDataPath, "images", "recipes"));
        Directory.CreateDirectory(Path.Combine(_tempDataPath, "keys"));

        _previousStorageEnv = Environment.GetEnvironmentVariable("Storage__DataPath");
        Environment.SetEnvironmentVariable("Storage__DataPath", _tempDataPath);
    }

    public void Dispose()
    {
        Environment.SetEnvironmentVariable("Storage__DataPath", _previousStorageEnv);
        try
        {
            if (Directory.Exists(_tempDataPath))
            {
                Directory.Delete(_tempDataPath, recursive: true);
            }
        }
        catch
        {
            // Best effort cleanup in temp directory
        }
    }

    [Fact]
    public async Task GetSnapshotAndPostOperations_ShouldPersistAcrossRestartAndNotCache()
    {
        string datasetId;
        string syncEpoch;
        long revAfterBatch1;
        int addedServerId;

        using (var factory = new WebApplicationFactory<Program>())
        using (var client = factory.CreateClient())
        {
            var snapResponse = await client.GetAsync("/api/v1/shopping-list/sync/snapshot");
            snapResponse.StatusCode.Should().Be(HttpStatusCode.OK);
            snapResponse.Headers.CacheControl!.NoStore.Should().BeTrue();

            var snapshot = await snapResponse.Content.ReadFromJsonAsync<ShoppingListSyncSnapshotDto>();
            snapshot.Should().NotBeNull();
            datasetId = snapshot!.DatasetId;
            syncEpoch = snapshot.SyncEpoch;

            var batchResponse = await client.PostAsJsonAsync("/api/v1/shopping-list/sync/operations", new ShoppingListSyncBatchRequest
            {
                ClientId = "pwa-pixel-1",
                DatasetId = datasetId,
                SyncEpoch = syncEpoch,
                Operations =
                [
                    new ShoppingListSyncOperationDto
                    {
                        OpId = "http-op-1",
                        Seq = 1,
                        Type = ShoppingListSyncOperationTypes.AddItem,
                        LocalItemId = "local-coffee",
                        RawText = "1 pkt kaffe"
                    }
                ]
            });

            batchResponse.StatusCode.Should().Be(HttpStatusCode.OK);
            batchResponse.Headers.CacheControl!.NoStore.Should().BeTrue();
            var batchResult = await batchResponse.Content.ReadFromJsonAsync<ShoppingListSyncBatchResponse>();
            batchResult!.Status.Should().Be(ShoppingListSyncBatchStatuses.Ok);
            batchResult.Results.Single().Outcome.Should().Be(ShoppingListSyncOutcomes.Applied);
            addedServerId = batchResult.Results.Single().ServerItemId!.Value;
            revAfterBatch1 = batchResult.ServerRevision;
        }

        // Normal restart against same SQLite database preserves DatasetId, SyncEpoch, ServerRevision, receipts, and mappings
        using (var restartedFactory = new WebApplicationFactory<Program>())
        using (var client = restartedFactory.CreateClient())
        {
            var snapAfterRestart = await client.GetFromJsonAsync<ShoppingListSyncSnapshotDto>("/api/v1/shopping-list/sync/snapshot");
            snapAfterRestart!.DatasetId.Should().Be(datasetId);
            snapAfterRestart.SyncEpoch.Should().Be(syncEpoch);
            snapAfterRestart.ServerRevision.Should().Be(revAfterBatch1);

            // Duplicate op-1 after restart -> duplicate; op-2 referencing local-coffee -> applied
            var batch2Response = await client.PostAsJsonAsync("/api/v1/shopping-list/sync/operations", new ShoppingListSyncBatchRequest
            {
                ClientId = "pwa-pixel-1",
                DatasetId = datasetId,
                SyncEpoch = syncEpoch,
                Operations =
                [
                    new ShoppingListSyncOperationDto
                    {
                        OpId = "http-op-1",
                        Seq = 1,
                        Type = ShoppingListSyncOperationTypes.AddItem,
                        LocalItemId = "local-coffee",
                        RawText = "1 pkt kaffe"
                    },
                    new ShoppingListSyncOperationDto
                    {
                        OpId = "http-op-2",
                        Seq = 2,
                        Type = ShoppingListSyncOperationTypes.SetChecked,
                        TargetLocalItemId = "local-coffee",
                        DesiredChecked = true
                    }
                ]
            });

            batch2Response.StatusCode.Should().Be(HttpStatusCode.OK);
            var batch2 = await batch2Response.Content.ReadFromJsonAsync<ShoppingListSyncBatchResponse>();
            batch2!.Results[0].Outcome.Should().Be(ShoppingListSyncOutcomes.Duplicate);
            batch2.Results[1].Outcome.Should().Be(ShoppingListSyncOutcomes.Applied);
            batch2.Results[1].ServerItemId.Should().Be(addedServerId);
            batch2.Snapshot!.Items.Single(x => x.Id == addedServerId).IsChecked.Should().BeTrue();
        }
    }

    [Fact]
    public async Task RollbackSentinelFile_ShouldRotateSyncEpochOnStartupAndReturn409Conflict()
    {
        string datasetId;
        string oldEpoch;

        using (var factory = new WebApplicationFactory<Program>())
        using (var client = factory.CreateClient())
        {
            var snap = await client.GetFromJsonAsync<ShoppingListSyncSnapshotDto>("/api/v1/shopping-list/sync/snapshot");
            datasetId = snap!.DatasetId;
            oldEpoch = snap.SyncEpoch;
        }

        // Simulate technical rollback placing the one-shot sentinel file in DataPath
        var sentinelPath = Path.Combine(_tempDataPath, ShoppingListSyncStateHelper.RotateEpochSentinelFileName);
        await File.WriteAllTextAsync(sentinelPath, "rollback");

        using (var restartedFactory = new WebApplicationFactory<Program>())
        using (var client = restartedFactory.CreateClient())
        {
            File.Exists(sentinelPath).Should().BeFalse();

            var response = await client.PostAsJsonAsync("/api/v1/shopping-list/sync/operations", new ShoppingListSyncBatchRequest
            {
                ClientId = "pwa-pixel-1",
                DatasetId = datasetId,
                SyncEpoch = oldEpoch,
                Operations =
                [
                    new ShoppingListSyncOperationDto
                    {
                        OpId = "op-stale",
                        Seq = 1,
                        Type = ShoppingListSyncOperationTypes.AddItem,
                        LocalItemId = "local-1",
                        RawText = "mjölk"
                    }
                ]
            });

            response.StatusCode.Should().Be(HttpStatusCode.Conflict);
            var body = await response.Content.ReadFromJsonAsync<ShoppingListSyncBatchResponse>();
            body!.Status.Should().Be(ShoppingListSyncBatchStatuses.IdentityMismatch);
            body.MismatchReason.Should().Be(ShoppingListSyncMismatchReasons.EpochMismatch);
            body.DatasetId.Should().Be(datasetId);
            body.SyncEpoch.Should().NotBe(oldEpoch);
        }
    }

    [Fact]
    public async Task PostOperations_ShouldEnforceSecurityBoundaryLimitsAndOriginProtection()
    {
        using var factory = new WebApplicationFactory<Program>();
        using var client = factory.CreateClient();

        // 1. Cross-origin Origin header rejected with 403
        using var crossOriginReq = new HttpRequestMessage(HttpMethod.Post, "/api/v1/shopping-list/sync/operations")
        {
            Content = new StringContent("{}", Encoding.UTF8, "application/json")
        };
        crossOriginReq.Headers.Add("Origin", "https://evil.example");
        var crossOriginResp = await client.SendAsync(crossOriginReq);
        crossOriginResp.StatusCode.Should().Be(HttpStatusCode.Forbidden);

        // 2. Sec-Fetch-Site: cross-site rejected with 403
        using var fetchSiteReq = new HttpRequestMessage(HttpMethod.Post, "/api/v1/shopping-list/sync/operations")
        {
            Content = new StringContent("{}", Encoding.UTF8, "application/json")
        };
        fetchSiteReq.Headers.Add("Sec-Fetch-Site", "cross-site");
        var fetchSiteResp = await client.SendAsync(fetchSiteReq);
        fetchSiteResp.StatusCode.Should().Be(HttpStatusCode.Forbidden);

        // 3. Oversized payload (> 64 KB) rejected with 413
        var oversizedJson = new string('a', ShoppingListSyncProtocol.MaxRequestBodyBytes + 1024);
        using var largeReq = new HttpRequestMessage(HttpMethod.Post, "/api/v1/shopping-list/sync/operations")
        {
            Content = new StringContent($"{{\"rawText\":\"{oversizedJson}\"}}", Encoding.UTF8, "application/json")
        };
        var largeResp = await client.SendAsync(largeReq);
        largeResp.StatusCode.Should().Be(HttpStatusCode.RequestEntityTooLarge);

        // 4. Invalid ClientId rejected with 400
        var invalidClientResp = await client.PostAsJsonAsync("/api/v1/shopping-list/sync/operations", new ShoppingListSyncBatchRequest
        {
            ClientId = "bad client/id!",
            DatasetId = "ds",
            SyncEpoch = "ep",
            Operations = []
        });
        invalidClientResp.StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task RotateSyncEpochIfSentinelExists_WhenPersistenceFails_ShouldKeepSentinelAndThrow()
    {
        var sentinelPath = Path.Combine(_tempDataPath, ShoppingListSyncStateHelper.RotateEpochSentinelFileName);
        await File.WriteAllTextAsync(sentinelPath, "rollback");

        // Create an unmigrated SQLite DB so ShoppingListSyncStates table does not exist (simulating DB failure)
        var brokenDbPath = Path.Combine(_tempDataPath, "broken.db");
        var options = new Microsoft.EntityFrameworkCore.DbContextOptionsBuilder<Phew.Infrastructure.Data.AppDbContext>()
            .UseSqlite($"Data Source={brokenDbPath}")
            .Options;

        await using var brokenDb = new Phew.Infrastructure.Data.AppDbContext(options);
        await Assert.ThrowsAnyAsync<Exception>(() =>
            ShoppingListSyncStateHelper.RotateSyncEpochIfSentinelExistsAsync(brokenDb, _tempDataPath));

        File.Exists(sentinelPath).Should().BeTrue();
    }

    [Fact]
    public async Task OfflineShoppingShellAndServiceWorker_ShouldBeServedSuccessfully()
    {
        using var factory = new WebApplicationFactory<Program>();
        using var client = factory.CreateClient();

        var requiredPaths = new[]
        {
            "/app.html",
            "/js/offline/phew-offline-db.js",
            "/js/offline/shopping-sync-model.js",
            "/js/offline/shopping-offline-store.js",
            "/js/offline/shopping-sync-engine.js",
            "/js/offline/shopping-wasm-bridge.js",
            "/sw.js"
        };

        foreach (var path in requiredPaths)
        {
            var resp = await client.GetAsync(path);
            resp.StatusCode.Should().Be(HttpStatusCode.OK, $"Expected {path} to be served with 200 OK");
        }

        var swResp = await client.GetAsync("/sw.js");
        swResp.StatusCode.Should().Be(HttpStatusCode.OK);
        swResp.Headers.CacheControl?.NoCache.Should().BeTrue();
        var swText = await swResp.Content.ReadAsStringAsync();
        swText.Should().Contain("addEventListener('push'");
        swText.Should().Contain("addEventListener('notificationclick'");
        swText.Should().NotContain("__OFFLINE_CACHE_HASH__");
        swText.Should().MatchRegex(@"phew-offline-shell-[0-9a-f]{12}");
    }

    [Fact]
    public async Task PostOperations_OriginPortValidation_ShouldAllowReverseProxyDefaultPortAndRejectMismatch()
    {
        using var factory = new WebApplicationFactory<Program>();
        using var client = factory.CreateClient();

        var snap = await (await client.GetAsync("/api/v1/shopping-list/sync/snapshot"))
            .Content.ReadFromJsonAsync<ShoppingListSyncSnapshotDto>();

        var payload = new ShoppingListSyncBatchRequest
        {
            ContractVersion = 1,
            ClientId = "proxy-origin-client",
            DatasetId = snap!.DatasetId,
            SyncEpoch = snap.SyncEpoch,
            Operations = new List<ShoppingListSyncOperationDto>
            {
                new()
                {
                    OpId = "op-proxy-1",
                    Seq = 1,
                    Type = ShoppingListSyncOperationTypes.AddItem,
                    LocalItemId = "loc-proxy-1",
                    RawText = "Mjölk"
                }
            }
        };

        // Caddy TLS termination: Host has no port, Origin is https://phew.ollhage.home (default port 443)
        using var validProxyReq = new HttpRequestMessage(HttpMethod.Post, "/api/v1/shopping-list/sync/operations");
        validProxyReq.Headers.Host = "phew.ollhage.home";
        validProxyReq.Headers.Add("Origin", "https://phew.ollhage.home");
        validProxyReq.Content = JsonContent.Create(payload);
        var validResp = await client.SendAsync(validProxyReq);
        validResp.StatusCode.Should().Be(HttpStatusCode.OK);

        // Non-default port mismatch when Host has no port must be rejected with 403 Forbidden
        using var badPortReq = new HttpRequestMessage(HttpMethod.Post, "/api/v1/shopping-list/sync/operations");
        badPortReq.Headers.Host = "phew.ollhage.home";
        badPortReq.Headers.Add("Origin", "https://phew.ollhage.home:9999");
        badPortReq.Content = JsonContent.Create(payload);
        var badResp = await client.SendAsync(badPortReq);
        badResp.StatusCode.Should().Be(HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task SetUrgent_AcrossDevices_SynchronizesAndPersists()
    {
        using var factory = new WebApplicationFactory<Program>();
        using var clientA = factory.CreateClient();
        using var clientB = factory.CreateClient();

        var snapA = await (await clientA.GetAsync("/api/v1/shopping-list/sync/snapshot"))
            .Content.ReadFromJsonAsync<ShoppingListSyncSnapshotDto>();
        snapA.Should().NotBeNull();

        // Parent A adds milk and marks it Akut slut
        var batchA = new ShoppingListSyncBatchRequest
        {
            ContractVersion = 1,
            ClientId = "parent-a-phone",
            DatasetId = snapA!.DatasetId,
            SyncEpoch = snapA.SyncEpoch,
            Operations =
            [
                new ShoppingListSyncOperationDto
                {
                    OpId = "api-add-milk",
                    Seq = 1,
                    Type = ShoppingListSyncOperationTypes.AddItem,
                    LocalItemId = "loc-api-milk",
                    RawText = "Mjölk"
                },
                new ShoppingListSyncOperationDto
                {
                    OpId = "api-urgent-milk",
                    Seq = 2,
                    Type = ShoppingListSyncOperationTypes.SetUrgent,
                    TargetLocalItemId = "loc-api-milk",
                    DesiredUrgent = true
                }
            ]
        };

        using var reqA = new HttpRequestMessage(HttpMethod.Post, "/api/v1/shopping-list/sync/operations");
        reqA.Headers.Add("Origin", clientA.BaseAddress!.GetLeftPart(UriPartial.Authority));
        reqA.Content = JsonContent.Create(batchA);
        var respA = await clientA.SendAsync(reqA);
        respA.StatusCode.Should().Be(HttpStatusCode.OK);

        // Parent B opens PHEW! and sees the urgent flag
        var snapB = await (await clientB.GetAsync("/api/v1/shopping-list/sync/snapshot"))
            .Content.ReadFromJsonAsync<ShoppingListSyncSnapshotDto>();
        var milkOnB = snapB!.Items.Should().ContainSingle(i => i.Name == "Mjölk").Subject;
        milkOnB.IsUrgent.Should().BeTrue();

        // Parent B removes the urgent flag
        var batchB = new ShoppingListSyncBatchRequest
        {
            ContractVersion = 1,
            ClientId = "parent-b-phone",
            DatasetId = snapB.DatasetId,
            SyncEpoch = snapB.SyncEpoch,
            Operations =
            [
                new ShoppingListSyncOperationDto
                {
                    OpId = "api-clear-urgent-milk",
                    Seq = 1,
                    Type = ShoppingListSyncOperationTypes.SetUrgent,
                    TargetServerItemId = milkOnB.Id,
                    DesiredUrgent = false
                }
            ]
        };

        using var reqB = new HttpRequestMessage(HttpMethod.Post, "/api/v1/shopping-list/sync/operations");
        reqB.Headers.Add("Origin", clientB.BaseAddress!.GetLeftPart(UriPartial.Authority));
        reqB.Content = JsonContent.Create(batchB);
        var respB = await clientB.SendAsync(reqB);
        respB.StatusCode.Should().Be(HttpStatusCode.OK);

        // Parent A refreshes and sees urgent flag removed
        var snapAAfter = await (await clientA.GetAsync("/api/v1/shopping-list/sync/snapshot"))
            .Content.ReadFromJsonAsync<ShoppingListSyncSnapshotDto>();
        snapAAfter!.Items.Should().ContainSingle(i => i.Id == milkOnB.Id && !i.IsUrgent);
    }
}
