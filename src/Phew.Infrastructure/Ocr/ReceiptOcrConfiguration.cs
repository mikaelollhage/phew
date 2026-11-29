namespace Phew.Infrastructure.Ocr;

/// <summary>
/// Configuration and resource-protection limits for the receipt OCR POC service.
/// </summary>
public sealed class ReceiptOcrConfiguration
{
    public string TesseractExecutablePath { get; set; } = "tesseract";
    public string Languages { get; set; } = "swe+eng";
    public string TempDirectoryPath { get; set; } = Path.Combine(Path.GetTempPath(), "phew-receipt-poc");
    public int MaxFileSizeBytes { get; set; } = 10 * 1024 * 1024; // 10 MB
    public int MaxInputDimension { get; set; } = 12000;
    public long MaxPixelCount { get; set; } = 50_000_000L; // 50 MP
    public int MaxWorkingDimension { get; set; } = 2400;
    public TimeSpan ExecutionTimeout { get; set; } = TimeSpan.FromSeconds(20);
    public int MaxConcurrentRequests { get; set; } = 2;
    public TimeSpan ConcurrencyWaitTimeout { get; set; } = TimeSpan.FromSeconds(5);
}
