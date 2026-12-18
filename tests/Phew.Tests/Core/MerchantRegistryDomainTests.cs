using FluentAssertions;
using Phew.Core.Services;

namespace Phew.Tests.Core;

public class MerchantRegistryDomainTests
{
    [Theory]
    [InlineData("Willys", "willys")]
    [InlineData("willys", "willys")]
    [InlineData("  WILLYS  ", "willys")]
    [InlineData("ICA   Maxi\tStormarknad", "ica maxi stormarknad")]
    [InlineData("ICA Nära Åkersberga Ö", "ica nära åkersberga ö")]
    public void MerchantNameNormalizer_ShouldNormalizeWhitespaceCaseAndSwedishCharacters(string input, string expected)
    {
        MerchantNameNormalizer.Normalize(input).Should().Be(expected);
    }

    [Fact]
    public void MerchantNameNormalizer_ShouldNormalizeUnicodeFormCAndPreserveDisplayName()
    {
        // "Nära" with decomposed 'ä' (a + combining diaeresis) vs precomposed 'ä'
        var decomposed = "ICA Na\u0308ra";
        var precomposed = "ICA Nära";

        MerchantNameNormalizer.Normalize(decomposed)
            .Should().Be(MerchantNameNormalizer.Normalize(precomposed));

        MerchantNameNormalizer.NormalizeDisplayName("  ICA   Maxi  ")
            .Should().Be("ICA Maxi");
    }

    [Fact]
    public void MerchantSuggestionMatcher_ShouldReturnCloseMatchesAndExcludeUnrelated()
    {
        var candidates = new[]
        {
            new MerchantSuggestionMatcher.Candidate(1, "Willys", "willys", Array.Empty<string>()),
            new MerchantSuggestionMatcher.Candidate(2, "ICA Maxi", "ica maxi", ["maxi"]),
            new MerchantSuggestionMatcher.Candidate(3, "Apoteket", "apoteket", Array.Empty<string>())
        };

        var willysSuggestions = MerchantSuggestionMatcher.FindSuggestions("Willis", candidates);
        willysSuggestions.Should().ContainSingle(s => s.Id == 1 && s.Name == "Willys");

        var unrelated = MerchantSuggestionMatcher.FindSuggestions("Xyzzy", candidates);
        unrelated.Should().BeEmpty();
    }

    [Fact]
    public void MerchantSuggestionMatcher_ShouldRankExactAbovePrefixWordSubstringAndFuzzy()
    {
        var candidates = new[]
        {
            new MerchantSuggestionMatcher.Candidate(1, "ICA Maxi", "ica maxi", Array.Empty<string>()),
            new MerchantSuggestionMatcher.Candidate(2, "ICA Kvantum", "ica kvantum", Array.Empty<string>()),
            new MerchantSuggestionMatcher.Candidate(3, "ICA", "ica", Array.Empty<string>()),
            new MerchantSuggestionMatcher.Candidate(4, "Clas Ohlson", "clas ohlson", Array.Empty<string>()),
            new MerchantSuggestionMatcher.Candidate(5, "Systembolaget", "systembolaget", Array.Empty<string>())
        };

        var icaMatches = MerchantSuggestionMatcher.FindSuggestions("ica", candidates);
        icaMatches.First().Name.Should().Be("ICA");
        icaMatches.Select(m => m.Name).Should().Contain(["ICA Maxi", "ICA Kvantum"]);

        var maxiMatches = MerchantSuggestionMatcher.FindSuggestions("maxi", candidates);
        maxiMatches.Should().ContainSingle(m => m.Name == "ICA Maxi");

        var clasMatches = MerchantSuggestionMatcher.FindSuggestions("clas olson", candidates);
        clasMatches.Should().ContainSingle(m => m.Name == "Clas Ohlson");

        var systemMatches = MerchantSuggestionMatcher.FindSuggestions("system", candidates);
        systemMatches.Should().ContainSingle(m => m.Name == "Systembolaget");
    }
}
