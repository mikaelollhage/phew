using System.Diagnostics;
using Microsoft.Extensions.Logging;
using Phew.Core.Interfaces;
using Phew.Core.Models;
using Phew.Core.Services;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.Formats.Png;
using SixLabors.ImageSharp.Processing;

namespace Phew.Infrastructure.Ocr;

/// <summary>
/// Isolated local Tesseract OCR service with ImageSharp preprocessing, bounded concurrency,
/// strict image validation, and deterministic temporary file cleanup outside /app/data.
/// </summary>
public sealed class TesseractReceiptOcrService : IReceiptOcrService, IDisposable
{
    private static readonly HashSet<string> AllowedExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".jpg", ".jpeg", ".png", ".webp"
    };

    private readonly ReceiptOcrConfiguration _config;
    private readonly ITesseractProcessRunner _processRunner;
    private readonly ReceiptTextParser _parser;
    private readonly ILogger<TesseractReceiptOcrService> _logger;
    private readonly SemaphoreSlim _concurrencySemaphore;

    public TesseractReceiptOcrService(
        ReceiptOcrConfiguration config,
        ITesseractProcessRunner processRunner,
        ReceiptTextParser parser,
        ILogger<TesseractReceiptOcrService> logger)
    {
        _config = config;
        _processRunner = processRunner;
        _parser = parser;
        _logger = logger;
        _concurrencySemaphore = new SemaphoreSlim(
            Math.Max(1, config.MaxConcurrentRequests),
            Math.Max(1, config.MaxConcurrentRequests));
    }

    public async Task<ReceiptOcrResult> RecognizeReceiptAsync(
        Stream imageStream,
        string fileName,
        ReceiptOcrOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        var effectiveOptions = options ?? new ReceiptOcrOptions();
        var stopwatch = Stopwatch.StartNew();

        if (!IsAllowedExtension(fileName))
        {
            return ReceiptOcrResult.Failure(
                "Ogiltigt bildformat. Endast JPG, PNG och WebP stöds.",
                effectiveOptions,
                stopwatch.Elapsed);
        }

        if (imageStream is null)
        {
            return ReceiptOcrResult.Failure("Ingen bildström angavs.", effectiveOptions, stopwatch.Elapsed);
        }

        byte[] imageBytes;
        try
        {
            imageBytes = await ReadBoundedBytesAsync(imageStream, _config.MaxFileSizeBytes, cancellationToken);
        }
        catch (InvalidOperationException ex)
        {
            return ReceiptOcrResult.Failure(ex.Message, effectiveOptions, stopwatch.Elapsed);
        }

        if (imageBytes.Length < 12 || !ValidateImageMagicBytes(imageBytes))
        {
            return ReceiptOcrResult.Failure(
                "Filens innehåll matchar inte ett giltigt bildformat (JPG, PNG eller WebP).",
                effectiveOptions,
                stopwatch.Elapsed);
        }

        var diagnostics = new List<string>();
        ImageInfo? imageInfo;
        try
        {
            using var identifyStream = new MemoryStream(imageBytes, writable: false);
            imageInfo = await Image.IdentifyAsync(identifyStream, cancellationToken);
        }
        catch (Exception)
        {
            return ReceiptOcrResult.Failure(
                "Bilden kunde inte läsas eller är skadad.",
                effectiveOptions,
                stopwatch.Elapsed);
        }

        if (imageInfo is null || imageInfo.Width <= 0 || imageInfo.Height <= 0)
        {
            return ReceiptOcrResult.Failure(
                "Bildens dimensioner är ogiltiga.",
                effectiveOptions,
                stopwatch.Elapsed);
        }

        var pixelCount = (long)imageInfo.Width * imageInfo.Height;
        if (imageInfo.Width > _config.MaxInputDimension ||
            imageInfo.Height > _config.MaxInputDimension ||
            pixelCount > _config.MaxPixelCount)
        {
            return ReceiptOcrResult.Failure(
                $"Bilden överskrider tillåtna dimensions- eller pixelgränser ({imageInfo.Width}×{imageInfo.Height}).",
                effectiveOptions,
                stopwatch.Elapsed);
        }

        diagnostics.Add($"Original: {imageInfo.Width}×{imageInfo.Height} px");

        bool acquired = false;
        string? tempFilePath = null;

        try
        {
            acquired = await _concurrencySemaphore.WaitAsync(_config.ConcurrencyWaitTimeout, cancellationToken);
            if (!acquired)
            {
                return ReceiptOcrResult.Failure(
                    "OCR-tjänsten är upptagen med andra förfrågningar. Försök igen om en stund.",
                    effectiveOptions,
                    stopwatch.Elapsed);
            }

            Directory.CreateDirectory(_config.TempDirectoryPath);
            tempFilePath = Path.Combine(_config.TempDirectoryPath, $"{Guid.NewGuid():N}.png");

            var (processedWidth, processedHeight) = await PreprocessAndSaveTempPngAsync(
                imageBytes,
                tempFilePath,
                effectiveOptions.PreprocessingMode,
                cancellationToken);

            diagnostics.Add($"Förbehandlad: {processedWidth}×{processedHeight} px ({effectiveOptions.PreprocessingMode}, PSM {(int)effectiveOptions.PsmMode})");

            _logger.LogInformation(
                "Startar lokal kvitto-OCR (PSM {PsmMode}, förbehandling {PreprocessingMode}, {Width}x{Height}).",
                (int)effectiveOptions.PsmMode,
                effectiveOptions.PreprocessingMode,
                processedWidth,
                processedHeight);

            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeoutCts.CancelAfter(_config.ExecutionTimeout);

            var processResult = await _processRunner.RunAsync(
                tempFilePath,
                _config.Languages,
                effectiveOptions.PsmMode,
                timeoutCts.Token);

            if (processResult.ExitCode != 0)
            {
                _logger.LogWarning("Tesseract avslutades med felkod {ExitCode}.", processResult.ExitCode);
                return ReceiptOcrResult.Failure(
                    $"Tesseract returnerade felkod {processResult.ExitCode}.",
                    effectiveOptions,
                    stopwatch.Elapsed);
            }

            var parsed = _parser.Parse(processResult.StandardOutput);
            stopwatch.Stop();

            _logger.LogInformation(
                "Lokal kvitto-OCR slutförd på {DurationMs} ms (utdata längd: {CharCount} tecken).",
                stopwatch.ElapsedMilliseconds,
                processResult.StandardOutput.Length);

            return new ReceiptOcrResult
            {
                Success = true,
                RawText = processResult.StandardOutput,
                UsedOptions = effectiveOptions,
                Duration = stopwatch.Elapsed,
                Parsed = parsed,
                Diagnostics = diagnostics
            };
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            _logger.LogWarning("Lokal kvitto-OCR avbröts efter timeout ({TimeoutSeconds} s).", _config.ExecutionTimeout.TotalSeconds);
            return ReceiptOcrResult.Failure(
                $"OCR-körningen överskred tidsgränsen ({_config.ExecutionTimeout.TotalSeconds:0} s).",
                effectiveOptions,
                stopwatch.Elapsed);
        }
        catch (InvalidOperationException ex)
        {
            _logger.LogWarning(ex, "Lokal kvitto-OCR kunde inte köras.");
            return ReceiptOcrResult.Failure(ex.Message, effectiveOptions, stopwatch.Elapsed);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Oväntat fel vid lokal kvitto-OCR.");
            return ReceiptOcrResult.Failure(
                "Ett oväntat fel inträffade vid OCR-tolkning av bilden.",
                effectiveOptions,
                stopwatch.Elapsed);
        }
        finally
        {
            SafeDeleteFile(tempFilePath);
            if (acquired)
            {
                _concurrencySemaphore.Release();
            }
        }
    }

    public static bool IsAllowedExtension(string? fileName)
    {
        if (string.IsNullOrWhiteSpace(fileName))
        {
            return false;
        }

        return AllowedExtensions.Contains(Path.GetExtension(fileName));
    }

    public static bool ValidateImageMagicBytes(ReadOnlySpan<byte> headerBytes)
    {
        if (headerBytes.Length < 12)
        {
            return false;
        }

        // JPEG: FF D8 FF
        if (headerBytes[0] == 0xFF && headerBytes[1] == 0xD8 && headerBytes[2] == 0xFF)
        {
            return true;
        }

        // PNG: 89 50 4E 47 0D 0A 1A 0A
        if (headerBytes[0] == 0x89 && headerBytes[1] == 0x50 && headerBytes[2] == 0x4E && headerBytes[3] == 0x47 &&
            headerBytes[4] == 0x0D && headerBytes[5] == 0x0A && headerBytes[6] == 0x1A && headerBytes[7] == 0x0A)
        {
            return true;
        }

        // WEBP: RIFF .... WEBP
        if (headerBytes[0] == 0x52 && headerBytes[1] == 0x49 && headerBytes[2] == 0x46 && headerBytes[3] == 0x46 &&
            headerBytes[8] == 0x57 && headerBytes[9] == 0x45 && headerBytes[10] == 0x42 && headerBytes[11] == 0x50)
        {
            return true;
        }

        return false;
    }

    private async Task<(int Width, int Height)> PreprocessAndSaveTempPngAsync(
        byte[] imageBytes,
        string outputPngPath,
        ReceiptPreprocessingMode mode,
        CancellationToken cancellationToken)
    {
        using var inputStream = new MemoryStream(imageBytes, writable: false);
        using var image = await Image.LoadAsync(inputStream, cancellationToken);

        image.Mutate(ctx =>
        {
            ctx.AutoOrient();

            if (image.Width > _config.MaxWorkingDimension || image.Height > _config.MaxWorkingDimension)
            {
                ctx.Resize(new ResizeOptions
                {
                    Size = new Size(_config.MaxWorkingDimension, _config.MaxWorkingDimension),
                    Mode = ResizeMode.Max
                });
            }

            switch (mode)
            {
                case ReceiptPreprocessingMode.Standard:
                    ctx.Grayscale();
                    ctx.Contrast(1.25f);
                    ctx.GaussianSharpen(0.6f);
                    break;
                case ReceiptPreprocessingMode.HighContrast:
                    ctx.Grayscale();
                    ctx.AdaptiveThreshold();
                    break;
                case ReceiptPreprocessingMode.Minimal:
                    break;
            }
        });

        await image.SaveAsync(outputPngPath, new PngEncoder(), cancellationToken);
        return (image.Width, image.Height);
    }

    private static async Task<byte[]> ReadBoundedBytesAsync(Stream stream, int maxBytes, CancellationToken cancellationToken)
    {
        if (stream.CanSeek && stream.Length > maxBytes)
        {
            throw new InvalidOperationException($"Bildfilen överskred maxgränsen ({maxBytes / (1024 * 1024)} MB).");
        }

        using var ms = new MemoryStream();
        var buffer = new byte[16 * 1024];
        int totalRead = 0;
        int read;
        while ((read = await stream.ReadAsync(buffer, cancellationToken)) > 0)
        {
            totalRead += read;
            if (totalRead > maxBytes)
            {
                throw new InvalidOperationException($"Bildfilen överskred maxgränsen ({maxBytes / (1024 * 1024)} MB).");
            }

            ms.Write(buffer, 0, read);
        }

        return ms.ToArray();
    }

    private static void SafeDeleteFile(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return;
        }

        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch
        {
            // Best-effort cleanup
        }
    }

    public void Dispose()
    {
        _concurrencySemaphore.Dispose();
    }
}
