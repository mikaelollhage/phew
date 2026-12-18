using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace Phew.Core.Services;

/// <summary>
/// Deterministic merchant and alias normalization supporting Swedish characters (Å, Ä, Ö),
/// Unicode Form C canonicalization, and whitespace collapsing.
/// </summary>
public static partial class MerchantNameNormalizer
{
    private static readonly CultureInfo SwedishCulture = CultureInfo.GetCultureInfo("sv-SE");

    [GeneratedRegex(@"\s+")]
    private static partial Regex MultiWhitespaceRegex();

    public static string NormalizeDisplayName(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return string.Empty;
        }

        var formC = value.Trim().Normalize(NormalizationForm.FormC);
        return MultiWhitespaceRegex().Replace(formC, " ");
    }

    public static string Normalize(string? value)
    {
        var display = NormalizeDisplayName(value);
        if (string.IsNullOrEmpty(display))
        {
            return string.Empty;
        }

        return display.ToLower(SwedishCulture);
    }
}

/// <summary>
/// Deterministic fuzzy suggestion matcher for unknown merchant names in Jarvis quick registration.
/// Advisory only — never used for automatic expense registration.
/// </summary>
public static class MerchantSuggestionMatcher
{
    public sealed record Candidate(int Id, string Name, string NormalizedName, IReadOnlyList<string> NormalizedAliases);
    public sealed record Suggestion(int Id, string Name, int Score);

    public static List<Suggestion> FindSuggestions(
        string? rawInput,
        IEnumerable<Candidate> candidates,
        int maxResults = 3)
    {
        var normalizedInput = MerchantNameNormalizer.Normalize(rawInput);
        if (string.IsNullOrEmpty(normalizedInput))
        {
            return new List<Suggestion>();
        }

        var scored = new List<Suggestion>();
        foreach (var candidate in candidates)
        {
            var bestScore = ScoreAgainst(normalizedInput, candidate.NormalizedName);
            foreach (var alias in candidate.NormalizedAliases)
            {
                var aliasScore = ScoreAgainst(normalizedInput, alias);
                if (aliasScore > bestScore)
                {
                    bestScore = aliasScore;
                }
            }

            if (bestScore >= 55)
            {
                scored.Add(new Suggestion(candidate.Id, candidate.Name, bestScore));
            }
        }

        return scored
            .OrderByDescending(s => s.Score)
            .ThenBy(s => s.Name, StringComparer.Create(CultureInfo.GetCultureInfo("sv-SE"), ignoreCase: true))
            .Take(Math.Clamp(maxResults, 1, 5))
            .ToList();
    }

    private static int ScoreAgainst(string input, string target)
    {
        if (string.IsNullOrEmpty(target))
        {
            return 0;
        }

        if (string.Equals(input, target, StringComparison.Ordinal))
        {
            return 100;
        }

        if (target.StartsWith(input, StringComparison.Ordinal))
        {
            if (input.Length >= 2)
            {
                return 86 + (int)Math.Round(9.0 * input.Length / target.Length);
            }
        }

        if (input.Length >= 3 && input.StartsWith(target, StringComparison.Ordinal))
        {
            return 84;
        }

        if (input.Length >= 2)
        {
            var words = target.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (words.Any(w => w.StartsWith(input, StringComparison.Ordinal)))
            {
                return 82;
            }

            if (input.Length >= 3 && target.Contains(input, StringComparison.Ordinal))
            {
                return 76;
            }
        }

        var dist = DamerauLevenshteinDistance(input, target);
        var longest = Math.Max(input.Length, target.Length);
        if (longest == 0)
        {
            return 0;
        }

        var ratio = 1.0 - ((double)dist / longest);
        var score = (int)Math.Round(ratio * 74.0);

        // Require at least 55% similarity and max 2 edits for short words
        if (longest <= 5 && dist > 2)
        {
            return 0;
        }

        return score >= 45 && ratio >= 0.55 ? Math.Max(score, 55) : 0;
    }

    private static int DamerauLevenshteinDistance(string s, string t)
    {
        var n = s.Length;
        var m = t.Length;
        var d = new int[n + 1, m + 1];

        for (int i = 0; i <= n; i++) d[i, 0] = i;
        for (int j = 0; j <= m; j++) d[0, j] = j;

        for (int i = 1; i <= n; i++)
        {
            for (int j = 1; j <= m; j++)
            {
                var cost = s[i - 1] == t[j - 1] ? 0 : 1;
                var val = Math.Min(
                    Math.Min(d[i - 1, j] + 1, d[i, j - 1] + 1),
                    d[i - 1, j - 1] + cost);

                if (i > 1 && j > 1 && s[i - 1] == t[j - 2] && s[i - 2] == t[j - 1])
                {
                    val = Math.Min(val, d[i - 2, j - 2] + cost);
                }

                d[i, j] = val;
            }
        }

        return d[n, m];
    }
}
