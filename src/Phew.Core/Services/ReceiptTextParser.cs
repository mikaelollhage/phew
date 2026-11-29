using System.Globalization;
using System.Text.RegularExpressions;
using Phew.Core.Models;

namespace Phew.Core.Services;

/// <summary>
/// Deterministic C# parser for extracting store, date, total amount, and category from raw receipt OCR text.
/// </summary>
public sealed partial class ReceiptTextParser
{
    private sealed record StoreRule(string CanonicalName, string Category, Regex Pattern);

    private static readonly CultureInfo SwedishCulture = CultureInfo.GetCultureInfo("sv-SE");

    private static readonly IReadOnlyList<StoreRule> StoreRules =
    [
        new("Maxi ICA Stormarknad", "Mat och livsmedel", new Regex(@"\bMAXI\s+ICA\b", RegexOptions.IgnoreCase | RegexOptions.Compiled)),
        new("ICA Kvantum", "Mat och livsmedel", new Regex(@"\bICA\s+KVANTUM\b", RegexOptions.IgnoreCase | RegexOptions.Compiled)),
        new("ICA Supermarket", "Mat och livsmedel", new Regex(@"\bICA\s+SUPERMARKET\b", RegexOptions.IgnoreCase | RegexOptions.Compiled)),
        new("ICA Nära", "Mat och livsmedel", new Regex(@"\bICA\s+NÄRA\b", RegexOptions.IgnoreCase | RegexOptions.Compiled)),
        new("ICA", "Mat och livsmedel", new Regex(@"\bICA\b", RegexOptions.IgnoreCase | RegexOptions.Compiled)),
        new("Willys", "Mat och livsmedel", new Regex(@"\bWILLYS\b", RegexOptions.IgnoreCase | RegexOptions.Compiled)),
        new("Lidl", "Mat och livsmedel", new Regex(@"\bLIDL\b", RegexOptions.IgnoreCase | RegexOptions.Compiled)),
        new("Coop", "Mat och livsmedel", new Regex(@"\b(?:STORA\s+)?COOP\b", RegexOptions.IgnoreCase | RegexOptions.Compiled)),
        new("Hemköp", "Mat och livsmedel", new Regex(@"\bHEMKÖP\b", RegexOptions.IgnoreCase | RegexOptions.Compiled)),
        new("City Gross", "Mat och livsmedel", new Regex(@"\bCITY\s+GROSS\b", RegexOptions.IgnoreCase | RegexOptions.Compiled)),
        new("Systembolaget", "Mat och livsmedel", new Regex(@"\bSYSTEMBOLAGET\b", RegexOptions.IgnoreCase | RegexOptions.Compiled)),

        new("Apotek Hjärtat", "Hälsa", new Regex(@"\bAPOTEK\s+HJÄRTAT\b", RegexOptions.IgnoreCase | RegexOptions.Compiled)),
        new("Kronans Apotek", "Hälsa", new Regex(@"\bKRONANS\s+APOTEK\b", RegexOptions.IgnoreCase | RegexOptions.Compiled)),
        new("Apoteket", "Hälsa", new Regex(@"\bAPOTEKET\b", RegexOptions.IgnoreCase | RegexOptions.Compiled)),

        new("Circle K", "Transport", new Regex(@"\bCIRCLE\s*K\b", RegexOptions.IgnoreCase | RegexOptions.Compiled)),
        new("OKQ8", "Transport", new Regex(@"\bOKQ8\b", RegexOptions.IgnoreCase | RegexOptions.Compiled)),
        new("Preem", "Transport", new Regex(@"\bPREEM\b", RegexOptions.IgnoreCase | RegexOptions.Compiled)),
        new("Shell", "Transport", new Regex(@"\bSHELL\b", RegexOptions.IgnoreCase | RegexOptions.Compiled)),
        new("St1", "Transport", new Regex(@"\bST1\b", RegexOptions.IgnoreCase | RegexOptions.Compiled)),

        new("IKEA", "Hem och inredning", new Regex(@"\bIKEA\b", RegexOptions.IgnoreCase | RegexOptions.Compiled)),
        new("Clas Ohlson", "Hem och inredning", new Regex(@"\bCLAS\s+OHLSON\b", RegexOptions.IgnoreCase | RegexOptions.Compiled)),
        new("Rusta", "Hem och inredning", new Regex(@"\bRUSTA\b", RegexOptions.IgnoreCase | RegexOptions.Compiled)),
        new("Jula", "Hem och inredning", new Regex(@"\bJULA\b", RegexOptions.IgnoreCase | RegexOptions.Compiled)),
        new("Biltema", "Hem och inredning", new Regex(@"\bBILTEMA\b", RegexOptions.IgnoreCase | RegexOptions.Compiled)),

        new("McDonald's", "Restaurang och café", new Regex(@"\bMCDONALD['’]?S\b", RegexOptions.IgnoreCase | RegexOptions.Compiled)),
        new("Espresso House", "Restaurang och café", new Regex(@"\bESPRESSO\s+HOUSE\b", RegexOptions.IgnoreCase | RegexOptions.Compiled)),
        new("Max", "Restaurang och café", new Regex(@"\bMAX\s+BURGERS?\b|\bMAX\b", RegexOptions.IgnoreCase | RegexOptions.Compiled)),
    ];

    private static readonly Regex GenericHeaderIgnoreRegex = new(
        @"^(KVITTO|KASSAKVITTO|KUNDKVITTO|VÄLKOMMEN|TACK|DATUM|TID|ORG\.?\s*NR|TEL|TELEFON|WWW\.|HTTP|KORTKVITTO|KOPIA)\b",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly Regex OrgOrCardNoiseRegex = new(
        @"\b(ORG\.?\s*NR|TEL|TELEFON|KORTNR|KORTNUMMER|AUTH|REF|AID|TERMINAL|PAN|BATCH|KVITTONR|KASSA)\b|\*{3,}",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly Regex VatOrNonPayableLineRegex = new(
        @"\b(VARAV\s+MOMS|MOMS\s*\d*\s*%|MOMS\s+TOTALT|TOTALT\s+MOMS|MOMSBELOPP|NETTO|EXKL\.?\s*MOMS|BRUTTO|DELSUMMA|SUBTOTAL|SUMMA\s+VAROR|VÄXEL|ÅTER|ÅTERBETALT|RETUR|AVRUNDNING|ÖRESAVRUNDNING|RABATT|TOTALT\s+RABATT|TOTALT\s+SPARA(?:T)?|DU\s+HAR\s+SPARAT|DIN\s+BESPARING|TOTALT\s+PANT|ANTAL\s+VAROR|ANTAL\s+ARTIKLAR)\b",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly Regex NonMonetaryQuantityRegex = new(
        @"\b\d+(?:[.,]\d+)?\s*(?:VAROR|VARA|ARTIKLAR|ARTIKEL|ST|STYCKEN|POSTER|KOLLI|PÅSAR|KASSAR|KG|HG|G|L|DL|CL|ML|%)\b",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly Regex PureVatLineRegex = new(
        @"^\s*MOMS\b",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly (int Priority, Regex Pattern)[] PayableLabelPatterns =
    [
        (1, new Regex(@"\b(?:SUMMA\s+ATT\s+BETALA|TOTALT\s+ATT\s+BETALA|ATT\s+BETALA)\b", RegexOptions.IgnoreCase | RegexOptions.Compiled)),
        (2, new Regex(@"\bKÖPESUMMA\b", RegexOptions.IgnoreCase | RegexOptions.Compiled)),
        (3, new Regex(@"\bTOTALT?\b", RegexOptions.IgnoreCase | RegexOptions.Compiled)),
        (4, new Regex(@"\bSUMMA\b", RegexOptions.IgnoreCase | RegexOptions.Compiled)),
        (5, new Regex(@"\bBETALAT\b|\bBETALT\b", RegexOptions.IgnoreCase | RegexOptions.Compiled)),
    ];

    private static readonly Regex IsoOrNumericDateRegex = new(
        @"(?<!\d)(?:(?<y4>(?:19|20)\d{2})[-/.](?<m>\d{1,2})[-/.](?<d>\d{1,2})|(?<d2>\d{1,2})[./-](?<m2>\d{1,2})[./-](?<y4b>(?:19|20)\d{2})|(?<yy>\d{2})-(?<mm>\d{2})-(?<dd>\d{2})|(?<d2s>\d{1,2})[./](?<m2s>\d{1,2})[./](?<y2s>\d{2}))(?!\d)",
        RegexOptions.Compiled);

    private static readonly Regex SwedishTextDateRegex = new(
        @"\b(?<d>\d{1,2})\s+(?<month>jan(?:uari)?|feb(?:ruari)?|mar(?:s)?|apr(?:il)?|maj|jun(?:i)?|jul(?:i)?|aug(?:usti)?|sep(?:tember)?|okt(?:ober)?|nov(?:ember)?|dec(?:ember)?)\.?\s+(?<y>(?:19|20)\d{2})\b",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly Regex AmountTokenRegex = new(
        @"(?<![\d.,:-])(?<sign>[-−])?\s*(?<num>(?:\d{1,3}(?:[\s\u00A0.]\d{3})+|\d+)(?:[.,]\d{1,2})?|\d+:-)\s*(?:kr|SEK)?(?![\d%])",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly Regex DateExcludeContextRegex = new(
        @"\b(BÄST\s+FÖRE|UTGÅNGSDATUM|GILTIG|KAMPANJ|RETURRÄTT|ÖPPET\s+KÖP)\b",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly Regex DatePreferContextRegex = new(
        @"\b(DATUM|TID|KÖP|KVITTO)\b|\b\d{2}:\d{2}(?::\d{2})?\b",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    public ReceiptParsedData Parse(string? rawText)
    {
        if (string.IsNullOrWhiteSpace(rawText))
        {
            return new ReceiptParsedData
            {
                Warnings =
                [
                    "Ingen text kunde tolkas från bilden.",
                    "Butiksnamn saknas.",
                    "Inköpsdatum saknas.",
                    "Totalbelopp saknas.",
                    "Kategori är okänd."
                ]
            };
        }

        var lines = rawText
            .Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Where(l => !string.IsNullOrWhiteSpace(l))
            .ToArray();

        var warnings = new List<string>();

        var (storeName, category) = ExtractStoreAndCategory(lines);
        if (string.IsNullOrWhiteSpace(storeName))
        {
            warnings.Add("Butiksnamn kunde inte identifieras.");
        }

        if (string.IsNullOrWhiteSpace(category))
        {
            warnings.Add("Kategori kunde inte föreslås (okänd butik).");
        }

        var (purchaseDate, dateAmbiguous) = ExtractPurchaseDate(lines);
        if (dateAmbiguous)
        {
            warnings.Add("Flera olika möjliga inköpsdatum hittades (tvetydigt datum).");
        }
        else if (purchaseDate is null)
        {
            warnings.Add("Inköpsdatum kunde inte identifieras.");
        }

        var (totalAmount, hasAmbiguousTotal, candidateTotals) = ExtractTotalAmount(lines);
        if (hasAmbiguousTotal)
        {
            warnings.Add("Flera motstridiga totalbelopp hittades; inget belopp valdes automatiskt.");
        }
        else if (totalAmount is null)
        {
            warnings.Add("Totalbelopp kunde inte identifieras säkert.");
        }

        return new ReceiptParsedData
        {
            StoreName = storeName,
            PurchaseDate = purchaseDate,
            TotalAmount = totalAmount,
            SuggestedCategory = category,
            HasAmbiguousTotal = hasAmbiguousTotal,
            CandidateTotals = candidateTotals,
            Warnings = warnings
        };
    }

    public static string? SuggestCategoryForStore(string? storeName)
    {
        if (string.IsNullOrWhiteSpace(storeName))
        {
            return null;
        }

        foreach (var rule in StoreRules)
        {
            if (rule.Pattern.IsMatch(storeName))
            {
                return rule.Category;
            }
        }

        return null;
    }

    public static bool TryParseAmount(string? input, out decimal amount)
    {
        amount = 0m;
        if (string.IsNullOrWhiteSpace(input))
        {
            return false;
        }

        var cleaned = input.Trim();
        cleaned = Regex.Replace(cleaned, @"(?i)\b(?:kr|SEK)\b", string.Empty).Trim();

        bool isNegative = false;
        if (cleaned.StartsWith('-') || cleaned.StartsWith('−'))
        {
            isNegative = true;
            cleaned = cleaned[1..].Trim();
        }

        if (cleaned.EndsWith(":-", StringComparison.Ordinal))
        {
            cleaned = cleaned[..^2].Trim();
        }

        // Remove whitespace/non-breaking space thousand separators
        cleaned = Regex.Replace(cleaned, @"[\s\u00A0]+", string.Empty);

        if (string.IsNullOrEmpty(cleaned))
        {
            return false;
        }

        // Handle mixed thousand & decimal separators (e.g., 1.249,50 vs 1,249.50)
        int lastComma = cleaned.LastIndexOf(',');
        int lastDot = cleaned.LastIndexOf('.');

        if (lastComma >= 0 && lastDot >= 0)
        {
            if (lastComma > lastDot)
            {
                // Swedish/European: 1.249,50 -> remove dots, comma -> dot
                cleaned = cleaned.Replace(".", string.Empty).Replace(',', '.');
            }
            else
            {
                // English: 1,249.50 -> remove commas
                cleaned = cleaned.Replace(",", string.Empty);
            }
        }
        else if (lastComma >= 0)
        {
            var decimals = cleaned.Length - lastComma - 1;
            cleaned = decimals == 3 && cleaned.IndexOf(',') == lastComma && cleaned.Length > 4
                ? cleaned.Replace(",", string.Empty)
                : cleaned.Replace(',', '.');
        }
        else if (lastDot >= 0)
        {
            var decimals = cleaned.Length - lastDot - 1;
            if (decimals == 3 && cleaned.IndexOf('.') == lastDot && cleaned.Length > 4)
            {
                cleaned = cleaned.Replace(".", string.Empty);
            }
        }

        if (!decimal.TryParse(cleaned, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var parsed))
        {
            return false;
        }

        amount = isNegative ? -parsed : parsed;
        return true;
    }

    private static (string? StoreName, string? Category) ExtractStoreAndCategory(string[] lines)
    {
        var headerCount = Math.Min(lines.Length, 10);

        // 1. Check header lines against known Swedish stores
        for (int i = 0; i < headerCount; i++)
        {
            var line = lines[i];
            if (TryMatchKnownStore(line, out var store, out var category))
            {
                return (store, category);
            }
        }

        // 2. Check remaining lines against known stores (e.g. if header was noisy)
        for (int i = headerCount; i < lines.Length; i++)
        {
            var line = lines[i];
            if (TryMatchKnownStore(line, out var store, out var category))
            {
                return (store, category);
            }
        }

        // 3. Fallback to first plausible header line
        for (int i = 0; i < Math.Min(lines.Length, 5); i++)
        {
            var line = lines[i].Trim();
            if (line.Length is >= 2 and <= 60 &&
                line.Any(char.IsLetter) &&
                !GenericHeaderIgnoreRegex.IsMatch(line) &&
                !OrgOrCardNoiseRegex.IsMatch(line))
            {
                return (line, null);
            }
        }

        return (null, null);
    }

    private static bool TryMatchKnownStore(string line, out string storeName, out string category)
    {
        foreach (var rule in StoreRules)
        {
            if (rule.Pattern.IsMatch(line))
            {
                var trimmed = line.Trim();
                // Use the actual header line if it's clean and concise (e.g. "ICA Kvantum Solna"), otherwise canonical
                storeName = trimmed.Length <= 50 && !OrgOrCardNoiseRegex.IsMatch(trimmed) && !VatOrNonPayableLineRegex.IsMatch(trimmed)
                    ? trimmed
                    : rule.CanonicalName;
                category = rule.Category;
                return true;
            }
        }

        storeName = string.Empty;
        category = string.Empty;
        return false;
    }

    private static (DateOnly? Date, bool IsAmbiguous) ExtractPurchaseDate(string[] lines)
    {
        var candidates = new List<(DateOnly Date, int Score)>();

        foreach (var line in lines)
        {
            if (DateExcludeContextRegex.IsMatch(line))
            {
                continue;
            }

            int lineScore = DatePreferContextRegex.IsMatch(line) ? 2 : 1;

            foreach (Match match in IsoOrNumericDateRegex.Matches(line))
            {
                if (TryParseNumericDateMatch(match, out var date))
                {
                    candidates.Add((date, lineScore));
                }
            }

            foreach (Match match in SwedishTextDateRegex.Matches(line))
            {
                if (TryParseSwedishTextDateMatch(match, out var date))
                {
                    candidates.Add((date, lineScore));
                }
            }
        }

        if (candidates.Count == 0)
        {
            return (null, false);
        }

        var maxScore = candidates.Max(c => c.Score);
        var topDates = candidates
            .Where(c => c.Score == maxScore)
            .Select(c => c.Date)
            .Distinct()
            .ToList();

        if (topDates.Count == 1)
        {
            return (topDates[0], false);
        }

        return (null, true);
    }

    private static bool TryParseNumericDateMatch(Match match, out DateOnly date)
    {
        date = default;
        int year, month, day;

        if (match.Groups["y4"].Success)
        {
            year = int.Parse(match.Groups["y4"].Value, CultureInfo.InvariantCulture);
            month = int.Parse(match.Groups["m"].Value, CultureInfo.InvariantCulture);
            day = int.Parse(match.Groups["d"].Value, CultureInfo.InvariantCulture);
        }
        else if (match.Groups["d2"].Success)
        {
            day = int.Parse(match.Groups["d2"].Value, CultureInfo.InvariantCulture);
            month = int.Parse(match.Groups["m2"].Value, CultureInfo.InvariantCulture);
            year = int.Parse(match.Groups["y4b"].Value, CultureInfo.InvariantCulture);
        }
        else if (match.Groups["yy"].Success)
        {
            var rawYear = int.Parse(match.Groups["yy"].Value, CultureInfo.InvariantCulture);
            year = 2000 + rawYear;
            month = int.Parse(match.Groups["mm"].Value, CultureInfo.InvariantCulture);
            day = int.Parse(match.Groups["dd"].Value, CultureInfo.InvariantCulture);
        }
        else if (match.Groups["d2s"].Success)
        {
            day = int.Parse(match.Groups["d2s"].Value, CultureInfo.InvariantCulture);
            month = int.Parse(match.Groups["m2s"].Value, CultureInfo.InvariantCulture);
            year = 2000 + int.Parse(match.Groups["y2s"].Value, CultureInfo.InvariantCulture);
        }
        else
        {
            return false;
        }

        if (year is < 2000 or > 2099 || month is < 1 or > 12 || day is < 1 or > 31)
        {
            return false;
        }

        try
        {
            date = new DateOnly(year, month, day);
            return true;
        }
        catch (ArgumentOutOfRangeException)
        {
            return false;
        }
    }

    private static bool TryParseSwedishTextDateMatch(Match match, out DateOnly date)
    {
        date = default;
        var day = int.Parse(match.Groups["d"].Value, CultureInfo.InvariantCulture);
        var year = int.Parse(match.Groups["y"].Value, CultureInfo.InvariantCulture);
        var monthToken = match.Groups["month"].Value.ToLowerInvariant();

        int month = monthToken switch
        {
            "jan" or "januari" => 1,
            "feb" or "februari" => 2,
            "mar" or "mars" => 3,
            "apr" or "april" => 4,
            "maj" => 5,
            "jun" or "juni" => 6,
            "jul" or "juli" => 7,
            "aug" or "augusti" => 8,
            "sep" or "september" => 9,
            "okt" or "oktober" => 10,
            "nov" or "november" => 11,
            "dec" or "december" => 12,
            _ => 0
        };

        if (month == 0 || year is < 2000 or > 2099)
        {
            return false;
        }

        try
        {
            date = new DateOnly(year, month, day);
            return true;
        }
        catch (ArgumentOutOfRangeException)
        {
            return false;
        }
    }

    private static (decimal? Total, bool IsAmbiguous, IReadOnlyList<decimal> Candidates) ExtractTotalAmount(string[] lines)
    {
        var matches = new List<(int Priority, decimal Amount)>();

        for (int i = 0; i < lines.Length; i++)
        {
            var line = lines[i];

            if (VatOrNonPayableLineRegex.IsMatch(line) || PureVatLineRegex.IsMatch(line) || OrgOrCardNoiseRegex.IsMatch(line))
            {
                continue;
            }

            int? matchedPriority = null;
            foreach (var (priority, pattern) in PayableLabelPatterns)
            {
                if (pattern.IsMatch(line))
                {
                    matchedPriority = priority;
                    break;
                }
            }

            if (matchedPriority is null)
            {
                continue;
            }

            var lineAmounts = ExtractCurrencyAmountsFromLine(line);

            // If OCR split the label and right-aligned total onto the next line, check one line ahead
            if (lineAmounts.Count == 0 && i + 1 < lines.Length &&
                !VatOrNonPayableLineRegex.IsMatch(lines[i + 1]) &&
                !PureVatLineRegex.IsMatch(lines[i + 1]) &&
                !OrgOrCardNoiseRegex.IsMatch(lines[i + 1]))
            {
                lineAmounts = ExtractCurrencyAmountsFromLine(lines[i + 1]);
            }

            if (lineAmounts.Count == 1)
            {
                matches.Add((matchedPriority.Value, lineAmounts[0]));
            }
            else if (lineAmounts.Count > 1)
            {
                // Typically the rightmost/last amount on a total line is the payable figure,
                // unless they conflict wildly; record all distinct positive amounts as candidates
                foreach (var amt in lineAmounts.Distinct())
                {
                    matches.Add((matchedPriority.Value, amt));
                }
            }
        }

        if (matches.Count == 0)
        {
            return (null, false, []);
        }

        var bestPriority = matches.Min(m => m.Priority);
        var topAmounts = matches
            .Where(m => m.Priority == bestPriority && m.Amount > 0m)
            .Select(m => m.Amount)
            .Distinct()
            .ToList();

        if (topAmounts.Count == 1)
        {
            return (topAmounts[0], false, topAmounts);
        }

        if (topAmounts.Count > 1)
        {
            return (null, true, topAmounts);
        }

        return (null, false, []);
    }

    private static List<decimal> ExtractCurrencyAmountsFromLine(string line)
    {
        var results = new List<decimal>();

        // Strip dates, times, and non-monetary item counts/units so they aren't misread as amounts
        var sanitized = IsoOrNumericDateRegex.Replace(line, " ");
        sanitized = Regex.Replace(sanitized, @"\b\d{1,2}:\d{2}(?::\d{2})?\b", " ");
        sanitized = NonMonetaryQuantityRegex.Replace(sanitized, " ");

        foreach (Match match in AmountTokenRegex.Matches(sanitized))
        {
            var token = match.Value.Trim();

            // Require explicit decimal separator or currency marker (kr, SEK, :-) so bare integers
            // like item counts ("Totalt 27"), terminal IDs, or years are never selected as payable totals.
            var hasDecimalOrCurrency = token.Contains(',') || token.Contains('.') || token.Contains(":-", StringComparison.Ordinal) ||
                                       token.Contains("kr", StringComparison.OrdinalIgnoreCase) ||
                                       token.Contains("SEK", StringComparison.OrdinalIgnoreCase);

            if (!hasDecimalOrCurrency)
            {
                continue;
            }

            if (TryParseAmount(token, out var value))
            {
                results.Add(value);
            }
        }

        return results;
    }
}
