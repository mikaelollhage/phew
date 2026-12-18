using System.Globalization;

namespace Phew.Core.Services;

/// <summary>
/// Swedish currency (SEK) formatting and parsing helpers using <see cref="decimal"/>.
/// </summary>
public static class SwedishCurrencyFormatter
{
    public static readonly CultureInfo SwedishCulture = CultureInfo.GetCultureInfo("sv-SE");
    private static readonly NumberFormatInfo SwedishNumberFormat = CreateNumberFormat();

    private static NumberFormatInfo CreateNumberFormat()
    {
        var nfi = (NumberFormatInfo)SwedishCulture.NumberFormat.Clone();
        nfi.NumberGroupSeparator = "\u00A0";
        nfi.NumberDecimalSeparator = ",";
        return nfi;
    }

    /// <summary>
    /// Formats a decimal amount in Swedish SEK notation.
    /// Whole kronor display without decimals (e.g. "1 250 kr"), while amounts with ören
    /// display two decimals (e.g. "1 250,50 kr"), unless <paramref name="alwaysShowDecimals"/> is true.
    /// </summary>
    public static string FormatSek(decimal amount, bool alwaysShowDecimals = false)
    {
        var rounded = decimal.Round(amount, 2, MidpointRounding.AwayFromZero);
        var hasFraction = rounded != decimal.Truncate(rounded);
        var format = alwaysShowDecimals || hasFraction ? "#,0.00" : "#,0";
        return $"{rounded.ToString(format, SwedishNumberFormat)}\u00A0kr";
    }

    /// <summary>
    /// Formats a decimal amount for editable text inputs in Swedish format (e.g. "249,50" or "842").
    /// </summary>
    public static string FormatForInput(decimal amount)
    {
        var rounded = decimal.Round(amount, 2, MidpointRounding.AwayFromZero);
        var hasFraction = rounded != decimal.Truncate(rounded);
        return rounded.ToString(hasFraction ? "0.00" : "0", SwedishNumberFormat);
    }

    /// <summary>
    /// Parses user-entered monetary input supporting Swedish comma decimals, dot decimals,
    /// spaces/non-breaking spaces as thousands separators, and optional "kr"/"SEK" suffix.
    /// </summary>
    public static bool TryParseAmount(string? input, out decimal amount)
    {
        amount = 0m;
        if (string.IsNullOrWhiteSpace(input))
        {
            return false;
        }

        var cleaned = input.Trim();
        if (cleaned.EndsWith("SEK", StringComparison.OrdinalIgnoreCase))
        {
            cleaned = cleaned[..^3].Trim();
        }
        else if (cleaned.EndsWith("kr", StringComparison.OrdinalIgnoreCase))
        {
            cleaned = cleaned[..^2].Trim();
        }

        if (cleaned.EndsWith(":-", StringComparison.Ordinal))
        {
            cleaned = cleaned[..^2].Trim();
        }

        // Remove spaces and non-breaking spaces used as thousands separators
        cleaned = cleaned
            .Replace("\u00A0", string.Empty, StringComparison.Ordinal)
            .Replace(" ", string.Empty, StringComparison.Ordinal);

        if (string.IsNullOrEmpty(cleaned))
        {
            return false;
        }

        var commaCount = cleaned.Count(c => c == ',');
        var dotCount = cleaned.Count(c => c == '.');

        if (commaCount > 1 || dotCount > 1 || (commaCount > 0 && dotCount > 0))
        {
            return false;
        }

        var normalized = cleaned.Replace(',', '.');
        return decimal.TryParse(
            normalized,
            NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint,
            CultureInfo.InvariantCulture,
            out amount);
    }
}
