using FluentAssertions;
using Phew.Core.Models;
using Phew.Core.Services;

namespace Phew.Tests.Core;

public class FinanceDomainTests
{
    [Theory]
    [InlineData(0, "0\u00A0kr")]
    [InlineData(179, "179\u00A0kr")]
    [InlineData(1250, "1\u00A0250\u00A0kr")]
    [InlineData(24850, "24\u00A0850\u00A0kr")]
    [InlineData(249.50, "249,50\u00A0kr")]
    [InlineData(1250.05, "1\u00A0250,05\u00A0kr")]
    public void SwedishCurrencyFormatter_FormatSek_ShouldFormatWholeAndFractionalAmounts(double raw, string expected)
    {
        var amount = Convert.ToDecimal(raw);
        SwedishCurrencyFormatter.FormatSek(amount).Should().Be(expected);
    }

    [Fact]
    public void SwedishCurrencyFormatter_FormatSek_AlwaysShowDecimals_ShouldIncludeTwoDecimals()
    {
        SwedishCurrencyFormatter.FormatSek(1250m, alwaysShowDecimals: true)
            .Should().Be("1\u00A0250,00\u00A0kr");
    }

    [Theory]
    [InlineData("842", 842)]
    [InlineData("249,50", 249.50)]
    [InlineData("249.50", 249.50)]
    [InlineData("1 250,75", 1250.75)]
    [InlineData("1\u00A0250,75 kr", 1250.75)]
    [InlineData("500 SEK", 500)]
    [InlineData("199:-", 199)]
    public void SwedishCurrencyFormatter_TryParseAmount_ValidInputs_ShouldParseExactDecimal(string input, double expected)
    {
        var ok = SwedishCurrencyFormatter.TryParseAmount(input, out var parsed);
        ok.Should().BeTrue();
        parsed.Should().Be(Convert.ToDecimal(expected));
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("abc")]
    [InlineData("12,34,56")]
    [InlineData("12.34,56")]
    public void SwedishCurrencyFormatter_TryParseAmount_InvalidInputs_ShouldReturnFalse(string input)
    {
        SwedishCurrencyFormatter.TryParseAmount(input, out _).Should().BeFalse();
    }

    [Fact]
    public void ExpenseValidator_ValidDraft_ShouldPass()
    {
        var draft = new ExpenseDraft
        {
            Amount = 499.95m,
            Date = new DateOnly(2026, 12, 18),
            CategoryId = 2,
            Merchant = "ICA Maxi",
            Notes = "Veckohandling"
        };

        var result = ExpenseValidator.Validate(draft);
        result.IsValid.Should().BeTrue();
        result.Errors.Should().BeEmpty();
    }

    [Theory]
    [InlineData(null)]
    [InlineData(0.0)]
    [InlineData(-10.50)]
    [InlineData(12.345)]
    [InlineData(100000000.0)]
    public void ExpenseValidator_InvalidAmount_ShouldFail(double? rawAmount)
    {
        var draft = new ExpenseDraft
        {
            Amount = rawAmount.HasValue ? Convert.ToDecimal(rawAmount.Value) : null,
            Date = new DateOnly(2026, 12, 18),
            CategoryId = 1
        };

        var result = ExpenseValidator.Validate(draft);
        result.IsValid.Should().BeFalse();
        result.GetError(ExpenseFormField.Amount).Should().NotBeNullOrWhiteSpace();
    }

    [Fact]
    public void ExpenseValidator_MissingOrOutOfRangeDate_ShouldFail()
    {
        var missingDate = ExpenseValidator.Validate(new ExpenseDraft
        {
            Amount = 100m,
            Date = null,
            CategoryId = 1
        });
        missingDate.IsValid.Should().BeFalse();
        missingDate.GetError(ExpenseFormField.Date).Should().NotBeNullOrWhiteSpace();

        var tooEarly = ExpenseValidator.Validate(new ExpenseDraft
        {
            Amount = 100m,
            Date = new DateOnly(1999, 12, 31),
            CategoryId = 1
        });
        tooEarly.IsValid.Should().BeFalse();
        tooEarly.GetError(ExpenseFormField.Date).Should().NotBeNullOrWhiteSpace();
    }

    [Fact]
    public void ExpenseValidator_MissingCategory_ShouldFail()
    {
        var result = ExpenseValidator.Validate(new ExpenseDraft
        {
            Amount = 100m,
            Date = new DateOnly(2026, 12, 18),
            CategoryId = null
        });

        result.IsValid.Should().BeFalse();
        result.GetError(ExpenseFormField.CategoryId).Should().NotBeNullOrWhiteSpace();
    }
}
