using FluentAssertions;
using Phew.Core.Services;

namespace Phew.Tests.Core;

public class ReceiptTextParserTests
{
    private readonly ReceiptTextParser _parser = new();

    [Theory]
    [InlineData("2026-11-29", 2026, 11, 29)]
    [InlineData("Datum: 2026/11/29 14:32", 2026, 11, 29)]
    [InlineData("29.11.2026", 2026, 11, 29)]
    [InlineData("29/11/2026", 2026, 11, 29)]
    [InlineData("29-11-2026", 2026, 11, 29)]
    [InlineData("Köp 26-11-29 18:05", 2026, 11, 29)]
    [InlineData("29 nov 2026", 2026, 11, 29)]
    [InlineData("29 november 2026", 2026, 11, 29)]
    public void Parse_SwedishAndIsoDates_ShouldExtractPurchaseDate(string dateLine, int year, int month, int day)
    {
        var raw = $"""
            ICA Kvantum
            {dateLine}
            ATT BETALA 125,00
            """;

        var result = _parser.Parse(raw);

        result.PurchaseDate.Should().Be(new DateOnly(year, month, day));
    }

    [Fact]
    public void Parse_DateWithBestBeforeAndPurchaseDate_ShouldPreferPurchaseDate()
    {
        var raw = """
            Willys
            BÄST FÖRE 2026-12-15
            DATUM 2026-11-29 12:10
            ATT BETALA 89,90
            """;

        var result = _parser.Parse(raw);

        result.PurchaseDate.Should().Be(new DateOnly(2026, 11, 29));
    }

    [Theory]
    [InlineData("249,50", 249.50)]
    [InlineData("249.50", 249.50)]
    [InlineData("1 249,50 kr", 1249.50)]
    [InlineData("1.249,50 SEK", 1249.50)]
    [InlineData("249:-", 249.00)]
    [InlineData("SEK 99,00", 99.00)]
    [InlineData("-25,00", -25.00)]
    public void TryParseAmount_SwedishAndStandardFormats_ShouldParseCorrectly(string input, decimal expected)
    {
        var ok = ReceiptTextParser.TryParseAmount(input, out var actual);

        ok.Should().BeTrue();
        actual.Should().Be(expected);
    }

    [Theory]
    [InlineData("ATT BETALA                 342,50", 342.50)]
    [InlineData("TOTALT                     199,00 kr", 199.00)]
    [InlineData("SUMMA                      85,50", 85.50)]
    [InlineData("BETALAT                    410,00", 410.00)]
    [InlineData("KÖPESUMMA                  599,00 SEK", 599.00)]
    public void Parse_CommonPayableLabels_ShouldIdentifyTotalAmount(string totalLine, decimal expected)
    {
        var raw = $"""
            ICA Supermarket
            2026-11-29
            {totalLine}
            """;

        var result = _parser.Parse(raw);

        result.TotalAmount.Should().Be(expected);
        result.HasAmbiguousTotal.Should().BeFalse();
    }

    [Fact]
    public void Parse_SplitLabelAndAmountAcrossLines_ShouldIdentifyTotalAmount()
    {
        var raw = """
            Lidl
            2026-11-29
            ATT BETALA
            274,90
            """;

        var result = _parser.Parse(raw);

        result.TotalAmount.Should().Be(274.90m);
    }

    [Fact]
    public void Parse_VatSubtotalChangeAndCardNoise_ShouldSelectPayableTotalOnly()
    {
        var raw = """
            ICA Kvantum Solna
            2026-11-29 17:42
            Mjölk 1,5L                 18,90
            Kaffe                      54,90
            DELSUMMA                   73,80
            MOMS 12%                   7,91
            VARAV MOMS                 7,91
            NETTO                      65,89
            ATT BETALA                 74,00
            AVRUNDNING                 0,20
            KORTNR **** 1234
            VÄXEL                      0,00
            """;

        var result = _parser.Parse(raw);

        result.StoreName.Should().Be("ICA Kvantum Solna");
        result.SuggestedCategory.Should().Be("Mat och livsmedel");
        result.PurchaseDate.Should().Be(new DateOnly(2026, 11, 29));
        result.TotalAmount.Should().Be(74.00m);
        result.HasAmbiguousTotal.Should().BeFalse();
    }

    [Fact]
    public void Parse_OnlyVatAndItemPricesWithoutPayableLabel_ShouldNotGuessTotal()
    {
        var raw = """
            Willys
            2026-11-29
            Bröd 29,90
            MOMS 12% 3,20
            """;

        var result = _parser.Parse(raw);

        result.TotalAmount.Should().BeNull();
        result.Warnings.Should().Contain(w => w.Contains("Totalbelopp", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void Parse_ConflictingTotalsAtSamePriority_ShouldMarkAmbiguousAndNotSelectSilently()
    {
        var raw = """
            Coop
            2026-11-29
            TOTALT 150,00
            TOTALT 180,00
            """;

        var result = _parser.Parse(raw);

        result.TotalAmount.Should().BeNull();
        result.HasAmbiguousTotal.Should().BeTrue();
        result.CandidateTotals.Should().BeEquivalentTo([150.00m, 180.00m]);
    }

    [Theory]
    [InlineData("ICA Nära", "Mat och livsmedel")]
    [InlineData("Willys Hemma", "Mat och livsmedel")]
    [InlineData("LIDL Sverige", "Mat och livsmedel")]
    [InlineData("Apoteket AB", "Hälsa")]
    [InlineData("Circle K Kungens Kurva", "Transport")]
    [InlineData("IKEA Barkarby", "Hem och inredning")]
    public void Parse_KnownSwedishStores_ShouldIdentifyStoreAndCategory(string headerLine, string expectedCategory)
    {
        var raw = $"""
            VÄLKOMMEN
            {headerLine}
            2026-11-29
            ATT BETALA 100,00
            """;

        var result = _parser.Parse(raw);

        result.StoreName.Should().Be(headerLine);
        result.SuggestedCategory.Should().Be(expectedCategory);
    }

    [Fact]
    public void Parse_UnknownStore_ShouldKeepCategoryNullAndReportWarning()
    {
        var raw = """
            Lokala Bageriet AB
            2026-11-29
            ATT BETALA 65,00
            """;

        var result = _parser.Parse(raw);

        result.StoreName.Should().Be("Lokala Bageriet AB");
        result.SuggestedCategory.Should().BeNull();
        result.Warnings.Should().Contain(w => w.Contains("Kategori", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void Parse_EmptyText_ShouldReportMissingFields()
    {
        var result = _parser.Parse("   ");

        result.StoreName.Should().BeNull();
        result.PurchaseDate.Should().BeNull();
        result.TotalAmount.Should().BeNull();
        result.SuggestedCategory.Should().BeNull();
        result.Warnings.Should().NotBeEmpty();
    }

    [Fact]
    public void Parse_CityGross_Psm6Standard_ItemCountAndSekTotal_ShouldSelect554_14()
    {
        var raw = """
            CITY GROSS
            2026-11-29 14:22
            Totalt 27 varor
            Totalt 554.14 SEK
            MOMS 12% 59,37
            """;

        var result = _parser.Parse(raw);

        result.StoreName.Should().Be("CITY GROSS");
        result.SuggestedCategory.Should().Be("Mat och livsmedel");
        result.PurchaseDate.Should().Be(new DateOnly(2026, 11, 29));
        result.TotalAmount.Should().Be(554.14m);
        result.HasAmbiguousTotal.Should().BeFalse();
        result.CandidateTotals.Should().Equal(554.14m);
    }

    [Fact]
    public void Parse_CityGross_Psm11Standard_OnlyItemCountWithoutPayableAmount_ShouldLeaveTotalNullAndWarn()
    {
        var raw = """
            CITY GROSS
            2026-11-29
            Totalt 27 varor
            MOMS 12% 59,37
            """;

        var result = _parser.Parse(raw);

        result.StoreName.Should().Be("CITY GROSS");
        result.TotalAmount.Should().BeNull();
        result.HasAmbiguousTotal.Should().BeFalse();
        result.Warnings.Should().Contain(w => w.Contains("Totalbelopp", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void Parse_CityGross_Psm11Minimal_ShouldIdentifyCityGrossAndParseGivenOcrAmount()
    {
        var raw = """
            CITY GROSS
            2026-11-29
            Totalt 554.00
            """;

        var result = _parser.Parse(raw);

        result.StoreName.Should().Be("CITY GROSS");
        result.SuggestedCategory.Should().Be("Mat och livsmedel");
        result.TotalAmount.Should().Be(554.00m);
    }

    [Fact]
    public void Parse_SyntheticSwedishReceipt_WithItemCountsDiscountsPantAndCardPayment_ShouldSelectPayableTotal()
    {
        var raw = """
            Willys Kungens Kurva
            2026-11-29 18:15
            Coca-Cola 1,5L             22,90
            Pant                        2,00
            Totalt 14 artiklar
            Totalt pant                 2,00
            Totalt rabatt              -10,00
            Du har sparat              10,00
            ATT BETALA                 319,50 kr
            MOMS 12%                   34,23
            Kortbetalning Mastercard   319,50
            """;

        var result = _parser.Parse(raw);

        result.StoreName.Should().Be("Willys Kungens Kurva");
        result.SuggestedCategory.Should().Be("Mat och livsmedel");
        result.TotalAmount.Should().Be(319.50m);
        result.HasAmbiguousTotal.Should().BeFalse();
    }

    [Fact]
    public void Parse_SyntheticSwedishReceipt_BareIntegerWithoutCurrencyOrDecimals_ShouldNotAutoSelect()
    {
        var raw = """
            ICA Nära
            2026-11-29
            Totalt 12
            """;

        var result = _parser.Parse(raw);

        result.TotalAmount.Should().BeNull();
        result.Warnings.Should().Contain(w => w.Contains("Totalbelopp", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void Parse_SyntheticSwedishReceipt_ItemCountAndAmountOnSameLine_ShouldIgnoreItemCountAndSelectAmount()
    {
        var raw = """
            Coop Forum
            2026-11-29
            Totalt 8 varor 245,80 kr
            """;

        var result = _parser.Parse(raw);

        result.StoreName.Should().Be("Coop Forum");
        result.TotalAmount.Should().Be(245.80m);
        result.HasAmbiguousTotal.Should().BeFalse();
    }
}
