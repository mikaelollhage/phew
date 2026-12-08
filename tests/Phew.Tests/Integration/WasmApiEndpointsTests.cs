using System.Net;
using System.Net.Http.Json;
using FluentAssertions;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Phew.Core.Models;
using Phew.Infrastructure.Data;

namespace Phew.Tests.Integration;

/// <summary>
/// End-to-end integration tests for the production /api/v1/* endpoints powering Phew.Client WASM,
/// including idempotency guards, backup-restore conflict handling, and SSE streaming.
/// </summary>
public class WasmApiEndpointsTests : IDisposable
{
    private readonly string _tempDataPath;
    private readonly WebApplicationFactory<Program> _factory;

    public WasmApiEndpointsTests()
    {
        _tempDataPath = Path.Combine(Path.GetTempPath(), $"phew-api-test-{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempDataPath);

        _factory = new WebApplicationFactory<Program>()
            .WithWebHostBuilder(builder =>
            {
                builder.UseEnvironment("Development");
                builder.UseSetting("Storage:DataPath", _tempDataPath);
            });
    }

    [Fact]
    public async Task TodoApi_AddItem_IsIdempotent_ByClientOperationId()
    {
        using var client = _factory.CreateClient();

        var createListResp = await client.PostAsJsonAsync("/api/v1/todo/lists", new CreateTodoListRequest { Name = "Idem-Testlista" });
        createListResp.StatusCode.Should().Be(HttpStatusCode.OK);
        var list = (await createListResp.Content.ReadFromJsonAsync<TodoListDto>())!;

        var opId = $"op_{Guid.NewGuid():N}";
        var req = new AddTodoItemRequest
        {
            TodoListId = list.Id,
            Title = "Köpa batterier",
            ClientOperationId = opId
        };

        var firstResp = await client.PostAsJsonAsync("/api/v1/todo/items", req);
        firstResp.StatusCode.Should().Be(HttpStatusCode.OK);
        var firstItem = (await firstResp.Content.ReadFromJsonAsync<TodoItemDto>())!;

        var retryResp = await client.PostAsJsonAsync("/api/v1/todo/items", req);
        retryResp.StatusCode.Should().Be(HttpStatusCode.OK);
        var retryItem = (await retryResp.Content.ReadFromJsonAsync<TodoItemDto>())!;

        retryItem.Id.Should().Be(firstItem.Id);

        var snapshot = (await client.GetFromJsonAsync<TodoSnapshotDto>("/api/v1/todo/snapshot"))!;
        snapshot.Lists.Single(l => l.Id == list.Id).Items.Should().HaveCount(1);
    }

    [Fact]
    public async Task TodoApi_AssignResetAndDuplicate_WorkEndToEnd()
    {
        using var client = _factory.CreateClient();

        var memberResp = await client.PostAsJsonAsync("/api/v1/family-members", new CreateFamilyMemberRequest { Name = "TestMedlem" });
        memberResp.StatusCode.Should().Be(HttpStatusCode.OK);
        var member = (await memberResp.Content.ReadFromJsonAsync<FamilyMemberSummaryDto>())!;

        var listResp = await client.PostAsJsonAsync("/api/v1/todo/lists", new CreateTodoListRequest { Name = "API-Testlista" });
        listResp.StatusCode.Should().Be(HttpStatusCode.OK);
        var list = (await listResp.Content.ReadFromJsonAsync<TodoListDto>())!;

        var itemResp = await client.PostAsJsonAsync("/api/v1/todo/items", new AddTodoItemRequest { TodoListId = list.Id, Title = "Uppgift A" });
        var item = (await itemResp.Content.ReadFromJsonAsync<TodoItemDto>())!;

        var assignResp = await client.PostAsJsonAsync($"/api/v1/todo/items/{item.Id}/assign", new AssignTodoItemRequest { AssignedFamilyMemberId = member.Id });
        assignResp.StatusCode.Should().Be(HttpStatusCode.OK);
        (await assignResp.Content.ReadFromJsonAsync<TodoItemDto>())!.AssignedFamilyMemberId.Should().Be(member.Id);

        var compResp = await client.PostAsJsonAsync($"/api/v1/todo/items/{item.Id}/completed", new SetTodoItemCompletedRequest { IsCompleted = true });
        compResp.StatusCode.Should().Be(HttpStatusCode.OK);

        var dupResp = await client.PostAsJsonAsync($"/api/v1/todo/lists/{list.Id}/duplicate", new DuplicateTodoListRequest { Name = "API-Testlista – kopia", ClientOperationId = $"dup_{Guid.NewGuid():N}" });
        dupResp.StatusCode.Should().Be(HttpStatusCode.OK);
        var copy = (await dupResp.Content.ReadFromJsonAsync<TodoListDto>())!;
        copy.Id.Should().NotBe(list.Id);
        copy.Items.Should().ContainSingle(i => i.Title == "Uppgift A" && !i.IsCompleted && i.AssignedFamilyMemberId == member.Id && i.Id != item.Id);

        var resetResp = await client.PostAsJsonAsync($"/api/v1/todo/lists/{list.Id}/reset-tasks", new TodoRestoreGenRequest());
        resetResp.StatusCode.Should().Be(HttpStatusCode.OK);

        var snap = (await client.GetFromJsonAsync<TodoSnapshotDto>("/api/v1/todo/snapshot"))!;
        snap.Lists.Single(l => l.Id == list.Id).Items.Should().ContainSingle(i => i.Id == item.Id && !i.IsCompleted && i.AssignedFamilyMemberId == member.Id);
    }

    [Fact]
    public async Task TodoApi_BatchSyncOperations_AppliesMixedOpsIdempotently_AndReturnsSnapshot()
    {
        using var client = _factory.CreateClient();
        var listResp = await client.PostAsJsonAsync("/api/v1/todo/lists", new CreateTodoListRequest { Name = "BatchSync-Lista" });
        var list = (await listResp.Content.ReadFromJsonAsync<TodoListDto>())!;

        var addOp1 = $"op_add1_{Guid.NewGuid():N}";
        var addOp2 = $"op_add2_{Guid.NewGuid():N}";
        var batch = new TodoSyncBatchRequest
        {
            Operations =
            [
                new TodoSyncOperationDto { OpId = addOp1, Type = "add_item", TodoListId = list.Id, LocalItemId = "loc_1", Title = "Uppgift 1" },
                new TodoSyncOperationDto { OpId = addOp2, Type = "add_item", TodoListId = list.Id, LocalItemId = "loc_2", Title = "Uppgift 2" },
                new TodoSyncOperationDto { OpId = $"op_upd_{Guid.NewGuid():N}", Type = "update_item", TodoListId = list.Id, LocalItemId = "loc_1", Title = "Uppgift 1 redigerad", Notes = "Not" },
                new TodoSyncOperationDto { OpId = $"op_cmp_{Guid.NewGuid():N}", Type = "set_completed", TodoListId = list.Id, LocalItemId = "loc_1", IsCompleted = true },
                new TodoSyncOperationDto { OpId = $"op_del_{Guid.NewGuid():N}", Type = "delete_item", TodoListId = list.Id, LocalItemId = "loc_2" }
            ]
        };

        var resp = await client.PostAsJsonAsync("/api/v1/todo/sync/operations", batch);
        resp.StatusCode.Should().Be(HttpStatusCode.OK);
        var result = (await resp.Content.ReadFromJsonAsync<TodoSyncBatchResponse>())!;
        result.Results.Should().HaveCount(5);
        result.Results.Should().OnlyContain(r => r.Status == "applied");
        var syncedList = result.Snapshot.Lists.Single(l => l.Id == list.Id);
        syncedList.Items.Should().ContainSingle(i => i.Title == "Uppgift 1 redigerad" && i.Notes == "Not" && i.IsCompleted);

        // Idempotent replay of addOp1 must not create a duplicate
        var replay = await client.PostAsJsonAsync("/api/v1/todo/sync/operations", new TodoSyncBatchRequest
        {
            Operations = [new TodoSyncOperationDto { OpId = addOp1, Type = "add_item", TodoListId = list.Id, LocalItemId = "loc_1", Title = "Uppgift 1" }]
        });
        replay.StatusCode.Should().Be(HttpStatusCode.OK);
        var replayRes = (await replay.Content.ReadFromJsonAsync<TodoSyncBatchResponse>())!;
        replayRes.Snapshot.Lists.Single(l => l.Id == list.Id).Items.Should().HaveCount(1);
    }

    [Fact]
    public async Task CalendarApi_CreateEvent_IsIdempotent_ByHeaderKey()
    {
        using var client = _factory.CreateClient();
        var key = $"cal_{Guid.NewGuid():N}";
        var input = new CalendarEventInput
        {
            Title = "Fotbollsträning",
            StartDate = new DateOnly(2026, 12, 10),
            IsAllDay = true
        };

        using var req1 = new HttpRequestMessage(HttpMethod.Post, "/api/v1/calendar/events")
        {
            Content = JsonContent.Create(input)
        };
        req1.Headers.Add("X-Idempotency-Key", key);
        var resp1 = await client.SendAsync(req1);
        resp1.StatusCode.Should().Be(HttpStatusCode.OK);

        using var req2 = new HttpRequestMessage(HttpMethod.Post, "/api/v1/calendar/events")
        {
            Content = JsonContent.Create(input)
        };
        req2.Headers.Add("X-Idempotency-Key", key);
        var resp2 = await client.SendAsync(req2);
        resp2.StatusCode.Should().Be(HttpStatusCode.OK);

        var week = (await client.GetFromJsonAsync<CalendarWeekResponseDto>("/api/v1/calendar/week?weekDate=2026-12-10"))!;
        week.Occurrences.Where(o => o.Title == "Fotbollsträning").Should().HaveCount(1);
    }

    [Fact]
    public async Task TodoAndCalendarApi_Idempotency_SurvivesFullServerRestart_ViaSqliteReceipts()
    {
        var restartDataPath = Path.Combine(Path.GetTempPath(), $"phew-restart-idem-{Guid.NewGuid():N}");
        Directory.CreateDirectory(restartDataPath);

        try
        {
            int todoListId;
            int firstTodoItemId;
            int firstCalendarEventId;
            var todoOpId = $"todo_restart_{Guid.NewGuid():N}";
            var calOpId = $"cal_restart_{Guid.NewGuid():N}";

            var calendarInput = new CalendarEventInput
            {
                Title = "Tandläkare (restart-test)",
                StartDate = new DateOnly(2026, 12, 12),
                IsAllDay = true
            };

            // Instance 1: persist mutations and receipts, then shut down completely
            using (var factory1 = new WebApplicationFactory<Program>()
                .WithWebHostBuilder(builder =>
                {
                    builder.UseEnvironment("Development");
                    builder.UseSetting("Storage:DataPath", restartDataPath);
                }))
            {
                using var client1 = factory1.CreateClient();

                var listResp = await client1.PostAsJsonAsync("/api/v1/todo/lists", new CreateTodoListRequest { Name = "Restart-Lista" });
                listResp.StatusCode.Should().Be(HttpStatusCode.OK);
                todoListId = (await listResp.Content.ReadFromJsonAsync<TodoListDto>())!.Id;

                var todoResp1 = await client1.PostAsJsonAsync("/api/v1/todo/items", new AddTodoItemRequest
                {
                    TodoListId = todoListId,
                    Title = "Köp glödlampor",
                    ClientOperationId = todoOpId
                });
                todoResp1.StatusCode.Should().Be(HttpStatusCode.OK);
                firstTodoItemId = (await todoResp1.Content.ReadFromJsonAsync<TodoItemDto>())!.Id;

                using var calReq1 = new HttpRequestMessage(HttpMethod.Post, "/api/v1/calendar/events")
                {
                    Content = JsonContent.Create(calendarInput)
                };
                calReq1.Headers.Add("X-Idempotency-Key", calOpId);
                var calResp1 = await client1.SendAsync(calReq1);
                calResp1.StatusCode.Should().Be(HttpStatusCode.OK);
                firstCalendarEventId = (await calResp1.Content.ReadFromJsonAsync<IdDto>())!.Id;
            }

            // Instance 2: brand-new WebApplicationFactory against the same SQLite database (zero in-memory state)
            using (var factory2 = new WebApplicationFactory<Program>()
                .WithWebHostBuilder(builder =>
                {
                    builder.UseEnvironment("Development");
                    builder.UseSetting("Storage:DataPath", restartDataPath);
                }))
            {
                using var client2 = factory2.CreateClient();

                var todoResp2 = await client2.PostAsJsonAsync("/api/v1/todo/items", new AddTodoItemRequest
                {
                    TodoListId = todoListId,
                    Title = "Köp glödlampor",
                    ClientOperationId = todoOpId
                });
                todoResp2.StatusCode.Should().Be(HttpStatusCode.OK);
                var replayedTodo = (await todoResp2.Content.ReadFromJsonAsync<TodoItemDto>())!;
                replayedTodo.Id.Should().Be(firstTodoItemId);

                using var calReq2 = new HttpRequestMessage(HttpMethod.Post, "/api/v1/calendar/events")
                {
                    Content = JsonContent.Create(calendarInput)
                };
                calReq2.Headers.Add("X-Idempotency-Key", calOpId);
                var calResp2 = await client2.SendAsync(calReq2);
                calResp2.StatusCode.Should().Be(HttpStatusCode.OK);
                var replayedCal = (await calResp2.Content.ReadFromJsonAsync<IdDto>())!;
                replayedCal.Id.Should().Be(firstCalendarEventId);

                var snapshot = (await client2.GetFromJsonAsync<TodoSnapshotDto>("/api/v1/todo/snapshot"))!;
                snapshot.Lists.Single(l => l.Id == todoListId).Items.Should().HaveCount(1);

                var week = (await client2.GetFromJsonAsync<CalendarWeekResponseDto>("/api/v1/calendar/week?weekDate=2026-12-12"))!;
                week.Occurrences.Where(o => o.Title == "Tandläkare (restart-test)").Should().HaveCount(1);
            }
        }
        finally
        {
            try
            {
                if (Directory.Exists(restartDataPath))
                    Directory.Delete(restartDataPath, recursive: true);
            }
            catch { }
        }
    }

    [Fact]
    public async Task OfflineMutationReceiptsTable_IsPurelyAdditive_WithNoForeignKeys()
    {
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var conn = db.Database.GetDbConnection();
        await conn.OpenAsync();

        var columns = new List<string>();
        await using (var cmd = conn.CreateCommand())
        {
            cmd.CommandText = "PRAGMA table_info('OfflineMutationReceipts');";
            await using var reader = await cmd.ExecuteReaderAsync();
            while (await reader.ReadAsync())
            {
                columns.Add(reader.GetString(1));
            }
        }

        columns.Should().BeEquivalentTo(new[] { "Module", "OperationId", "EntityId", "RestoreGeneration", "CreatedAt" });

        var fkCount = 0;
        await using (var fkCmd = conn.CreateCommand())
        {
            fkCmd.CommandText = "PRAGMA foreign_key_list('OfflineMutationReceipts');";
            await using var reader = await fkCmd.ExecuteReaderAsync();
            while (await reader.ReadAsync()) fkCount++;
        }

        fkCount.Should().Be(0, "OfflineMutationReceipts must remain standalone so rolling back to HEAD is safe");
    }

    [Fact]
    public async Task RecipesAndAdminApis_RoundTripNotes_GroupHeaders_AndKnownIngredients()
    {
        using var client = _factory.CreateClient();

        var createResp = await client.PostAsJsonAsync("/api/v1/recipes", new SaveRecipeRequest
        {
            Title = "Paj med sektioner",
            Description = "God paj",
            Notes = "Servera med sallad",
            Servings = 4,
            ServingsUnit = "port",
            Ingredients = new()
            {
                new IngredientDto { Name = "Vetemjöl", Quantity = 3, Unit = "dl", GroupHeader = "Pajdeg", RawText = "3 dl Vetemjöl" }
            },
            Instructions = new()
            {
                new InstructionStepDto { StepNumber = 1, Text = "Knåda degen." }
            }
        });
        createResp.StatusCode.Should().Be(HttpStatusCode.OK);
        var created = (await createResp.Content.ReadFromJsonAsync<IdDto>())!;

        var detail = (await client.GetFromJsonAsync<RecipeDetailDto>($"/api/v1/recipes/{created.Id}"))!;
        detail.Title.Should().Be("Paj med sektioner");
        detail.Notes.Should().Be("Servera med sallad");
        detail.Ingredients.Should().ContainSingle(i => i.GroupHeader == "Pajdeg" && i.Name == "Vetemjöl");

        var knownResp = await client.GetAsync("/api/v1/weekly-menu/known-ingredients");
        knownResp.StatusCode.Should().Be(HttpStatusCode.OK);
        var known = (await knownResp.Content.ReadFromJsonAsync<List<string>>())!;
        known.Should().Contain(i => string.Equals(i, "Vetemjöl", StringComparison.OrdinalIgnoreCase));

        var homeResp = await client.GetAsync("/api/v1/home/dashboard");
        homeResp.StatusCode.Should().Be(HttpStatusCode.OK);
    }

    [Fact]
    public async Task EventsStreamEndpoint_ReturnsSseConnectedEvent()
    {
        using var client = _factory.CreateClient();
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        using var req = new HttpRequestMessage(HttpMethod.Get, "/api/v1/events/stream");
        using var resp = await client.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, cts.Token);

        resp.StatusCode.Should().Be(HttpStatusCode.OK);
        resp.Content.Headers.ContentType?.MediaType.Should().Be("text/event-stream");

        await using var stream = await resp.Content.ReadAsStreamAsync(cts.Token);
        using var reader = new StreamReader(stream);
        var firstLine = await reader.ReadLineAsync(cts.Token);
        var secondLine = await reader.ReadLineAsync(cts.Token);

        firstLine.Should().Be("event: connected");
        secondLine.Should().StartWith("data: ");
        secondLine.Should().Contain("\"shopping\":");
        secondLine.Should().Contain("\"todo\":");
    }

    [Fact]
    public async Task ServiceWorkerEndpoint_ServesNoStoreVersionedCacheHash_AndPrecachesBlazorWasm()
    {
        using var client = _factory.CreateClient();
        var resp = await client.GetAsync("/sw.js");
        resp.StatusCode.Should().Be(HttpStatusCode.OK);
        resp.Headers.CacheControl?.NoCache.Should().BeTrue();
        resp.Headers.CacheControl?.NoStore.Should().BeTrue();

        var body = await resp.Content.ReadAsStringAsync();
        body.Should().NotContain("__OFFLINE_CACHE_HASH__");
        body.Should().Contain("'/_framework/blazor.webassembly.js'");
        body.Should().MatchRegex("phew-offline-shell-[0-9a-f]{16}");
    }

    public void Dispose()
    {
        _factory.Dispose();
        try
        {
            if (Directory.Exists(_tempDataPath))
                Directory.Delete(_tempDataPath, recursive: true);
        }
        catch { }
    }

    private sealed class IdDto { public int Id { get; set; } }
}
