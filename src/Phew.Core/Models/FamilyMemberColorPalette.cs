namespace Phew.Core.Models;

public sealed record FamilyMemberColorOption(
    string Key,
    string SwedishName,
    string Hex);

/// <summary>
/// Centralized application-level palette and assignment policy for family member visual identity.
/// </summary>
public static class FamilyMemberColorPalette
{
    public const string DefaultKey = "sage";

    public static readonly IReadOnlyList<FamilyMemberColorOption> Options =
    [
        new("sage", "Salvia", "#7B9C85"),
        new("lavender", "Lavendel", "#A084BD"),
        new("dusty-blue", "Duvblå", "#6897BB"),
        new("terracotta", "Terrakotta", "#C38A65"),
        new("ochre", "Ockra", "#C3AA65"),
        new("rose", "Rosé", "#C58E9F"),
        new("teal", "Petrol", "#559C9A"),
        new("slate", "Skiffer", "#8591A5"),
        new("raspberry", "Hallon", "#C16C82"),
        new("olive", "Oliv", "#939B60"),
        new("indigo", "Indigo", "#777FB9"),
        new("turquoise", "Turkos", "#53B9C9")
    ];

    private static readonly Dictionary<string, FamilyMemberColorOption> OptionsByKey =
        Options.ToDictionary(o => o.Key, StringComparer.OrdinalIgnoreCase);

    public static bool TryNormalizeKey(string? colorKey, out string normalizedKey)
    {
        if (TryGetOption(colorKey, out var option))
        {
            normalizedKey = option.Key;
            return true;
        }

        normalizedKey = string.Empty;
        return false;
    }

    public static bool IsValidKey(string? colorKey) =>
        TryNormalizeKey(colorKey, out _);

    public static bool TryGetOption(string? colorKey, out FamilyMemberColorOption option)
    {
        var key = colorKey?.Trim();
        if (key != null && OptionsByKey.TryGetValue(key, out var found))
        {
            option = found;
            return true;
        }

        // Color keys flow into inline styles. Only accept opaque six-digit RGB values.
        if (key is { Length: 7 } && key[0] == '#' && key.AsSpan(1).IndexOfAnyExcept("0123456789abcdefABCDEF") < 0)
        {
            var hex = key.ToLowerInvariant();
            option = Options.FirstOrDefault(o => string.Equals(o.Hex, hex, StringComparison.OrdinalIgnoreCase))
                ?? new FamilyMemberColorOption(hex, $"Egen färg ({hex})", hex);
            return true;
        }

        option = Options[0];
        return false;
    }

    public static FamilyMemberColorOption ResolveOrDefault(string? colorKey) =>
        TryGetOption(colorKey, out var option) ? option : Options[0];

    /// <summary>
    /// Selects the next color key in predictable palette order, preferring colors not yet
    /// present in <paramref name="usedColorKeys"/>. When all palette colors are already used,
    /// deterministically wraps around using <paramref name="fallbackIndex"/>.
    /// </summary>
    public static string SelectNextColorKey(IEnumerable<string?> usedColorKeys, int fallbackIndex = 0)
    {
        var used = new HashSet<string>(StringComparer.Ordinal);
        foreach (var rawKey in usedColorKeys)
        {
            if (TryNormalizeKey(rawKey, out var normalized))
            {
                used.Add(normalized);
            }
        }

        foreach (var option in Options)
        {
            if (!used.Contains(option.Key))
            {
                return option.Key;
            }
        }

        var safeIndex = fallbackIndex < 0 ? 0 : fallbackIndex % Options.Count;
        return Options[safeIndex].Key;
    }
}
