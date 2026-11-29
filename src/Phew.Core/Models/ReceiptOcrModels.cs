namespace Phew.Core.Models;

/// <summary>
/// Tesseract Page Segmentation Modes (PSM) supported for receipt OCR experimentation.
/// </summary>
public enum ReceiptPsmMode
{
    /// <summary>PSM 6: Assume a single uniform block of text. Often best for preserving item-to-price rows.</summary>
    SingleBlock = 6,

    /// <summary>PSM 4: Assume a single column of text of variable sizes. Useful for narrow receipt strips.</summary>
    SingleColumn = 4,

    /// <summary>PSM 3: Fully automatic page segmentation without OSD (Tesseract default).</summary>
    Auto = 3,

    /// <summary>PSM 11: Sparse text. Finds as much text as possible in no particular order.</summary>
    SparseText = 11
}

/// <summary>
/// Image preprocessing profiles applied before invoking Tesseract.
/// </summary>
public enum ReceiptPreprocessingMode
{
    /// <summary>EXIF auto-orient, bounded resize, grayscale, mild contrast and sharpening.</summary>
    Standard = 0,

    /// <summary>EXIF auto-orient, bounded resize, grayscale, adaptive thresholding for faded thermal paper or shadows.</summary>
    HighContrast = 1,

    /// <summary>EXIF auto-orient and bounded resize only (baseline comparison).</summary>
    Minimal = 2
}

/// <summary>
/// Configuration for a single receipt OCR run.
/// </summary>
public sealed record ReceiptOcrOptions(
    ReceiptPsmMode PsmMode = ReceiptPsmMode.SingleBlock,
    ReceiptPreprocessingMode PreprocessingMode = ReceiptPreprocessingMode.Standard);

/// <summary>
/// Structured fields deterministically extracted from raw receipt OCR text.
/// </summary>
public sealed record ReceiptParsedData
{
    public string? StoreName { get; init; }
    public DateOnly? PurchaseDate { get; init; }
    public decimal? TotalAmount { get; init; }
    public string? SuggestedCategory { get; init; }
    public bool HasAmbiguousTotal { get; init; }
    public IReadOnlyList<decimal> CandidateTotals { get; init; } = [];
    public IReadOnlyList<string> Warnings { get; init; } = [];
}

/// <summary>
/// Result of a local receipt OCR and deterministic parsing operation.
/// </summary>
public sealed record ReceiptOcrResult
{
    public bool Success { get; init; }
    public string? ErrorMessage { get; init; }
    public string RawText { get; init; } = string.Empty;
    public ReceiptOcrOptions UsedOptions { get; init; } = new();
    public TimeSpan Duration { get; init; }
    public ReceiptParsedData Parsed { get; init; } = new();
    public IReadOnlyList<string> Diagnostics { get; init; } = [];

    public static ReceiptOcrResult Failure(string errorMessage, ReceiptOcrOptions? options = null, TimeSpan? duration = null) =>
        new()
        {
            Success = false,
            ErrorMessage = errorMessage,
            UsedOptions = options ?? new ReceiptOcrOptions(),
            Duration = duration ?? TimeSpan.Zero
        };
}
