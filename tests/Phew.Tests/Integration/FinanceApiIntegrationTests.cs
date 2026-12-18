using System.Net;
using System.Net.Http.Json;
using FluentAssertions;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Phew.Core.Models;

namespace Phew.Tests.Integration;

public class FinanceApiIntegrationTests : IDisposable
{
    private readonly string _tempDataPath;

    public FinanceApiIntegrationTests()
    {
        _tempDataPath = Path.Combine(Path.GetTempPath(), $"phew-finance-api-{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempDataPath);
    }

    private WebApplicationFactory<Program> CreateFactory()
    {
        return new WebApplicationFactory<Program>()
            .WithWebHostBuilder(builder =>
            {
                builder.UseEnvironment("Development");
                builder.UseSetting("Storage:DataPath", _tempDataPath);
            });
    }

    [Fact]
    public async Task FinanceApi_FullCrudFilteringAndRestartPersistence_ShouldWorkEndToEnd()
    {
        int createdId;
        int groceriesId;

        using (var factory1 = CreateFactory())
        using (var client = factory1.CreateClient())
        {
            var categories = await client.GetFromJsonAsync<List<ExpenseCategoryDto>>("/api/v1/finance/categories");
            categories.Should().NotBeNull();
            categories!.Should().HaveCount(12);
            groceriesId = categories!.Single(c => c.Key == "groceries").Id;

            // Invalid amount -> 400
            var invalidResp = await client.PostAsJsonAsync("/api/v1/finance/expenses", new SaveExpenseRequest
            {
                Amount = -50m,
                Date = new DateOnly(2026, 12, 18),
                CategoryId = groceriesId
            });
            invalidResp.StatusCode.Should().Be(HttpStatusCode.BadRequest);

            // Create valid expense -> 201
            var createResp = await client.PostAsJsonAsync("/api/v1/finance/expenses", new SaveExpenseRequest
            {
                Amount = 389.50m,
                Date = new DateOnly(2026, 12, 18),
                Merchant = "Lidl",
                CategoryId = groceriesId,
                Notes = "Middagsmat"
            });
            createResp.StatusCode.Should().Be(HttpStatusCode.Created);
            var created = (await createResp.Content.ReadFromJsonAsync<ExpenseDto>())!;
            createdId = created.Id;
            created.Amount.Should().Be(389.50m);
            created.Merchant.Should().Be("Lidl");

            // Update -> 200
            var updateResp = await client.PutAsJsonAsync($"/api/v1/finance/expenses/{createdId}", new SaveExpenseRequest
            {
                Amount = 412.25m,
                Date = new DateOnly(2026, 12, 18),
                Merchant = "Lidl",
                CategoryId = groceriesId,
                Notes = "Middagsmat + frukt"
            });
            updateResp.StatusCode.Should().Be(HttpStatusCode.OK);
            var updated = (await updateResp.Content.ReadFromJsonAsync<ExpenseDto>())!;
            updated.Amount.Should().Be(412.25m);
        }

        // Simulate full application restart against the same Storage:DataPath
        using (var factory2 = CreateFactory())
        using (var client2 = factory2.CreateClient())
        {
            var overview = await client2.GetFromJsonAsync<FinanceOverviewDto>(
                $"/api/v1/finance/overview?year=2026&month=12&categoryId={groceriesId}&merchant=lidl");
            overview.Should().NotBeNull();
            overview!.MonthTotalAmount.Should().Be(412.25m);
            overview.MonthExpenseCount.Should().Be(1);
            overview.Expenses.Should().ContainSingle(e => e.Id == createdId && e.Amount == 412.25m);
            overview.RecentMerchants.Should().Contain("Lidl");

            // Delete -> 200, then 404 on repeat
            var deleteResp = await client2.DeleteAsync($"/api/v1/finance/expenses/{createdId}");
            deleteResp.StatusCode.Should().Be(HttpStatusCode.OK);

            var deleteAgainResp = await client2.DeleteAsync($"/api/v1/finance/expenses/{createdId}");
            deleteAgainResp.StatusCode.Should().Be(HttpStatusCode.NotFound);
        }
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_tempDataPath))
            {
                Directory.Delete(_tempDataPath, recursive: true);
            }
        }
        catch { }
    }
}
