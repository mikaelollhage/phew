using Bunit;
using FluentAssertions;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Forms;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.FluentUI.AspNetCore.Components;
using Phew.Core.Interfaces;
using Phew.Core.Models;
using Phew.Web.Components.Layout;
using Phew.Web.Components.Pages;

namespace Phew.Tests.Components;

public class HemekonomiPocTests : TestContext
{
    private sealed class FakeReceiptOcrService : IReceiptOcrService
    {
        public List<ReceiptOcrOptions> Invocations { get; } = [];

        public Task<ReceiptOcrResult> RecognizeReceiptAsync(
            Stream imageStream,
            string fileName,
            ReceiptOcrOptions? options = null,
            CancellationToken cancellationToken = default)
        {
            var effective = options ?? new ReceiptOcrOptions();
            Invocations.Add(effective);

            var rawText = effective.PsmMode == ReceiptPsmMode.SingleBlock
                ? "ICA Kvantum\n2026-11-29\nATT BETALA 249,50"
                : "ICA Kvantum\n2026-11-29\nATT BETALA";

            return Task.FromResult(new ReceiptOcrResult
            {
                Success = true,
                RawText = rawText,
                UsedOptions = effective,
                Duration = TimeSpan.FromMilliseconds(42),
                Diagnostics = ["Original: 200×300 px"],
                Parsed = new ReceiptParsedData
                {
                    StoreName = "ICA Kvantum",
                    PurchaseDate = new DateOnly(2026, 11, 29),
                    TotalAmount = effective.PsmMode == ReceiptPsmMode.SingleBlock ? 249.50m : null,
                    SuggestedCategory = "Mat och livsmedel",
                    Warnings = effective.PsmMode == ReceiptPsmMode.SingleBlock
                        ? []
                        : ["Totalbelopp kunde inte identifieras säkert."]
                }
            });
        }
    }

    [Fact]
    public void HemekonomiPoc_RouteAndNavMenu_ShouldBeDirectOnlyAndExperimental()
    {
        var routeAttr = typeof(HemekonomiPoc).GetCustomAttributes(typeof(RouteAttribute), inherit: false)
            .Cast<RouteAttribute>()
            .Single();
        routeAttr.Template.Should().Be("/hemekonomi-poc");

        Services.AddFluentUIComponents();
        var navCut = RenderComponent<NavMenu>();
        navCut.Markup.Should().NotContain("hemekonomi-poc");
        navCut.Markup.Should().NotContain("Kvitto");
    }

    [Fact]
    public void HemekonomiPoc_UploadRetryEditAndDiscard_ShouldWorkEndToEnd()
    {
        var fakeOcr = new FakeReceiptOcrService();
        Services.AddFluentUIComponents();
        Services.AddSingleton<IReceiptOcrService>(fakeOcr);

        var cut = RenderComponent<HemekonomiPoc>();

        cut.Markup.Should().Contain("EXPERIMENTELL POC");
        cut.Find("#poc-store-input").Should().NotBeNull();
        cut.Find("#poc-date-input").Should().NotBeNull();
        cut.Find("#poc-total-input").Should().NotBeNull();
        cut.Find("#poc-category-select").Should().NotBeNull();

        // Upload a file via InputFile
        var inputFile = cut.FindComponent<InputFile>();
        var fileContent = InputFileContent.CreateFromBinary(
            [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0x00, 0x00, 0x00, 0x0D],
            "receipt.png",
            contentType: "image/png");
        inputFile.UploadFiles(fileContent);

        fakeOcr.Invocations.Should().HaveCount(1);
        fakeOcr.Invocations[0].PsmMode.Should().Be(ReceiptPsmMode.SingleBlock);

        cut.Find("#poc-store-input").GetAttribute("value").Should().Be("ICA Kvantum");
        cut.Find("#poc-date-input").GetAttribute("value").Should().Be("2026-11-29");
        cut.Find("#poc-total-input").GetAttribute("value").Should().Contain("249");
        cut.Find(".poc-raw-text").TextContent.Should().Contain("ATT BETALA 249,50");

        // Edit store name manually
        cut.Find("#poc-store-input").Change("Min Redigerade Butik");
        cut.Find("#poc-store-input").GetAttribute("value").Should().Be("Min Redigerade Butik");

        // Change PSM and retry OCR without re-uploading
        cut.Find("#poc-psm-select").Change(ReceiptPsmMode.Auto.ToString());
        cut.FindAll("button").Single(b => b.TextContent.Contains("Kör OCR igen")).Click();

        fakeOcr.Invocations.Should().HaveCount(2);
        fakeOcr.Invocations[1].PsmMode.Should().Be(ReceiptPsmMode.Auto);
        cut.Markup.Should().Contain("Totalbelopp kunde inte identifieras säkert.");

        // Discard result
        cut.FindAll("button").Single(b => b.TextContent.Contains("Kassera resultat")).Click();
        cut.Find("#poc-store-input").GetAttribute("value").Should().BeEmpty();
        cut.Find("#poc-date-input").GetAttribute("value").Should().BeEmpty();
        cut.Find("#poc-total-input").GetAttribute("value").Should().BeEmpty();
        cut.FindAll(".poc-raw-text").Should().BeEmpty();
    }
}
