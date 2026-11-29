using Phew.Core.Models;

namespace Phew.Core.Interfaces;

/// <summary>
/// Isolated POC service for local receipt OCR using Tesseract and deterministic parsing.
/// </summary>
public interface IReceiptOcrService
{
    Task<ReceiptOcrResult> RecognizeReceiptAsync(
        Stream imageStream,
        string fileName,
        ReceiptOcrOptions? options = null,
        CancellationToken cancellationToken = default);
}
