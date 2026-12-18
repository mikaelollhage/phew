using System.Net;
using System.Net.Http.Json;
using FluentAssertions;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Phew.Core.Models;

namespace Phew.Tests.Integration;

public class JarvisFinanceApiIntegrationTests : IDisposable
{
    private readonly string _tempDataPath;

    public JarvisFinanceApiIntegrationTests()
    {
        _tempDataPath = Path.Combine(Path.GetTempPath(), $"phew-jarvis-api-{Guid.NewGuid():N}");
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
    public async Task VoiceAndFinanceEndpoints_ShouldSupportDiscoveryQuickAddStrictMatchingAndIdempotency()
    {
        int merchantId;
        int expenseId;

        using (var factory = CreateFactory())
        using (var client = factory.CreateClient())
        {
            var categories = await client.GetFromJsonAsync<List<ExpenseCategoryDto>>("/api/v1/finance/categories");
            var groceries = categories!.Single(c => c.Key == "groceries");

            // Create merchant via management API
            var createMerchantResp = await client.PostAsJsonAsync("/api/v1/finance/merchants", new SaveMerchantRequest
            {
                Name = "Willys",
                DefaultCategoryId = groceries.Id
            });
            createMerchantResp.StatusCode.Should().Be(HttpStatusCode.Created);
            var createdMerchant = (await createMerchantResp.Content.ReadFromJsonAsync<MerchantDto>())!;
            merchantId = createdMerchant.Id;

            // Voice discovery lists active merchant
            var discovered = await client.GetFromJsonAsync<List<MerchantSuggestionDto>>("/api/voice/finance/merchants");
            discovered.Should().ContainSingle(m => m.Id == merchantId && m.Name == "Willys");

            // Misspelled merchant -> 422 with suggestions, no merchant created
            var unknownResp = await client.PostAsJsonAsync("/api/voice/finance/add", new QuickExpenseRequest
            {
                Amount = 250m,
                Merchant = "Willis"
            });
            unknownResp.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);
            var err = (await unknownResp.Content.ReadFromJsonAsync<QuickExpenseErrorResponse>())!;
            err.Error.Should().Be("merchant_not_found");
            err.Suggestions.Should().ContainSingle(s => s.Id == merchantId && s.Name == "Willys");

            // Valid quick registration via /api/voice/finance/add
            var addResp = await client.PostAsJsonAsync("/api/voice/finance/add", new QuickExpenseRequest
            {
                Amount = 649.50m,
                Merchant = "willys",
                IdempotencyKey = "ha-voice-1"
            });
            addResp.StatusCode.Should().Be(HttpStatusCode.Created);
            var added = (await addResp.Content.ReadFromJsonAsync<QuickExpenseResponse>())!;
            expenseId = added.ExpenseId;
            added.MerchantId.Should().Be(merchantId);
            added.Merchant.Should().Be("Willys");
            added.Category.Id.Should().Be(groceries.Id);
            added.Source.Should().Be("Jarvis");
            added.CurrencyCode.Should().Be("SEK");

            // Conflicting idempotency key -> 409
            var conflictResp = await client.PostAsJsonAsync("/api/v1/finance/expenses/quick", new QuickExpenseRequest
            {
                Amount = 999m,
                MerchantId = merchantId,
                IdempotencyKey = "ha-voice-1"
            });
            conflictResp.StatusCode.Should().Be(HttpStatusCode.Conflict);
        }

        // Restart persistence check
        using (var factory2 = CreateFactory())
        using (var client2 = factory2.CreateClient())
        {
            var retryResp = await client2.PostAsJsonAsync("/api/voice/finance/add", new QuickExpenseRequest
            {
                Amount = 649.50m,
                Merchant = "Willys",
                IdempotencyKey = "ha-voice-1"
            });
            retryResp.StatusCode.Should().Be(HttpStatusCode.Created);
            var replayed = (await retryResp.Content.ReadFromJsonAsync<QuickExpenseResponse>())!;
            replayed.ExpenseId.Should().Be(expenseId);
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
