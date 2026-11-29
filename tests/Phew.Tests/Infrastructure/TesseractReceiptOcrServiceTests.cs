using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Phew.Core.Models;
using Phew.Core.Services;
using Phew.Infrastructure.Ocr;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;

namespace Phew.Tests.Infrastructure;

public sealed class TesseractReceiptOcrServiceTests : IDisposable
{
    private readonly string _tempDir;

    public TesseractReceiptOcrServiceTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"phew-ocr-tests-{Guid.NewGuid():N}");
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempDir))
        {
            Directory.Delete(_tempDir, recursive: true);
        }
    }

    private sealed class StubTesseractRunner : ITesseractProcessRunner
    {
        private readonly Func<string, string, ReceiptPsmMode, CancellationToken, Task<TesseractProcessResult>> _handler;

        public string? LastImagePath { get; private set; }
        public string? LastLanguages { get; private set; }
        public ReceiptPsmMode? LastPsmMode { get; private set; }
        public bool FileExistedDuringRun { get; private set; }

        public StubTesseractRunner(Func<string, string, ReceiptPsmMode, CancellationToken, Task<TesseractProcessResult>> handler)
        {
            _handler = handler;
        }

        public Task<TesseractProcessResult> RunAsync(
            string imageFilePath,
            string languages,
            ReceiptPsmMode psmMode,
            CancellationToken cancellationToken)
        {
            LastImagePath = imageFilePath;
            LastLanguages = languages;
            LastPsmMode = psmMode;
            FileExistedDuringRun = File.Exists(imageFilePath);
            return _handler(imageFilePath, languages, psmMode, cancellationToken);
        }
    }

    private static MemoryStream CreateDisposablePngStream(int width = 200, int height = 300)
    {
        using var image = new Image<Rgba32>(width, height, Color.White);
        var ms = new MemoryStream();
        image.SaveAsPng(ms);
        ms.Position = 0;
        return ms;
    }

    private TesseractReceiptOcrService CreateService(
        ITesseractProcessRunner runner,
        Action<ReceiptOcrConfiguration>? configure = null)
    {
        var config = new ReceiptOcrConfiguration
        {
            TempDirectoryPath = _tempDir,
            MaxFileSizeBytes = 10 * 1024 * 1024,
            MaxInputDimension = 4000,
            MaxPixelCount = 10_000_000,
            ExecutionTimeout = TimeSpan.FromSeconds(5),
            MaxConcurrentRequests = 2,
            ConcurrencyWaitTimeout = TimeSpan.FromMilliseconds(100)
        };
        configure?.Invoke(config);

        return new TesseractReceiptOcrService(
            config,
            runner,
            new ReceiptTextParser(),
            NullLogger<TesseractReceiptOcrService>.Instance);
    }

    [Theory]
    [InlineData("receipt.pdf")]
    [InlineData("receipt.txt")]
    [InlineData("receipt.svg")]
    [InlineData("receipt")]
    [InlineData("")]
    public async Task RecognizeReceiptAsync_UnsupportedExtension_ShouldRejectBeforeRunningOcr(string fileName)
    {
        var runnerCalled = false;
        var runner = new StubTesseractRunner((_, _, _, _) =>
        {
            runnerCalled = true;
            return Task.FromResult(new TesseractProcessResult(0, string.Empty, string.Empty));
        });
        using var service = CreateService(runner);
        using var stream = CreateDisposablePngStream();

        var result = await service.RecognizeReceiptAsync(stream, fileName);

        result.Success.Should().BeFalse();
        runnerCalled.Should().BeFalse();
    }

    [Fact]
    public async Task RecognizeReceiptAsync_SpoofedExtensionWithInvalidMagicBytes_ShouldReject()
    {
        var runnerCalled = false;
        var runner = new StubTesseractRunner((_, _, _, _) =>
        {
            runnerCalled = true;
            return Task.FromResult(new TesseractProcessResult(0, string.Empty, string.Empty));
        });
        using var service = CreateService(runner);
        using var fakeStream = new MemoryStream("not an image at all"u8.ToArray());

        var result = await service.RecognizeReceiptAsync(fakeStream, "spoofed.png");

        result.Success.Should().BeFalse();
        result.ErrorMessage.Should().Contain("bildformat");
        runnerCalled.Should().BeFalse();
    }

    [Fact]
    public async Task RecognizeReceiptAsync_ExceedingMaxUploadSize_ShouldReject()
    {
        var runner = new StubTesseractRunner((_, _, _, _) => Task.FromResult(new TesseractProcessResult(0, "", "")));
        using var service = CreateService(runner, cfg => cfg.MaxFileSizeBytes = 1024);
        using var oversized = new MemoryStream(new byte[2048]);

        var result = await service.RecognizeReceiptAsync(oversized, "big.png");

        result.Success.Should().BeFalse();
        result.ErrorMessage.Should().Contain("maxgränsen");
    }

    [Fact]
    public async Task RecognizeReceiptAsync_ExceedingDimensionLimits_ShouldReject()
    {
        var runner = new StubTesseractRunner((_, _, _, _) => Task.FromResult(new TesseractProcessResult(0, "", "")));
        using var service = CreateService(runner, cfg => cfg.MaxInputDimension = 100);
        using var largeImage = CreateDisposablePngStream(width: 150, height: 80);

        var result = await service.RecognizeReceiptAsync(largeImage, "wide.png");

        result.Success.Should().BeFalse();
        result.ErrorMessage.Should().Contain("dimensions");
    }

    [Fact]
    public async Task RecognizeReceiptAsync_Success_ShouldPreprocessUseGeneratedTempFileOutsideAppDataAndDeleteIt()
    {
        var runner = new StubTesseractRunner((_, _, psm, _) =>
        {
            var text = psm == ReceiptPsmMode.SingleBlock
                ? "ICA Kvantum\n2026-11-29\nATT BETALA 149,50"
                : "ICA Kvantum\n2026-11-29\nATT BETALA";
            return Task.FromResult(new TesseractProcessResult(0, text, string.Empty));
        });
        using var service = CreateService(runner);
        using var stream = CreateDisposablePngStream();

        var result = await service.RecognizeReceiptAsync(
            stream,
            "../../etc/passwd/../../../receipt.png",
            new ReceiptOcrOptions(ReceiptPsmMode.SingleBlock, ReceiptPreprocessingMode.HighContrast));

        result.Success.Should().BeTrue();
        result.Parsed.StoreName.Should().Be("ICA Kvantum");
        result.Parsed.TotalAmount.Should().Be(149.50m);
        runner.FileExistedDuringRun.Should().BeTrue();
        runner.LastLanguages.Should().Be("swe+eng");
        runner.LastPsmMode.Should().Be(ReceiptPsmMode.SingleBlock);
        runner.LastImagePath.Should().StartWith(_tempDir);
        runner.LastImagePath.Should().NotContain("passwd");
        File.Exists(runner.LastImagePath).Should().BeFalse("temp file must be deleted deterministically");
        Directory.GetFiles(_tempDir).Should().BeEmpty();
        string.Join(" ", result.Diagnostics).Should().NotContain(_tempDir);
    }

    [Fact]
    public async Task RecognizeReceiptAsync_ProcessFailure_ShouldDeleteTempFileAndNotExposePath()
    {
        var runner = new StubTesseractRunner((_, _, _, _) =>
            Task.FromResult(new TesseractProcessResult(1, string.Empty, "tesseract internal error")));
        using var service = CreateService(runner);
        using var stream = CreateDisposablePngStream();

        var result = await service.RecognizeReceiptAsync(stream, "receipt.png");

        result.Success.Should().BeFalse();
        result.ErrorMessage.Should().NotContain(_tempDir);
        File.Exists(runner.LastImagePath).Should().BeFalse();
    }

    [Fact]
    public async Task RecognizeReceiptAsync_Timeout_ShouldCancelAndDeleteTempFile()
    {
        var runner = new StubTesseractRunner(async (_, _, _, ct) =>
        {
            await Task.Delay(TimeSpan.FromSeconds(5), ct);
            return new TesseractProcessResult(0, string.Empty, string.Empty);
        });
        using var service = CreateService(runner, cfg => cfg.ExecutionTimeout = TimeSpan.FromMilliseconds(80));
        using var stream = CreateDisposablePngStream();

        var result = await service.RecognizeReceiptAsync(stream, "slow.png");

        result.Success.Should().BeFalse();
        result.ErrorMessage.Should().Contain("tidsgränsen");
        File.Exists(runner.LastImagePath).Should().BeFalse();
    }

    [Fact]
    public async Task RecognizeReceiptAsync_ConcurrentLimitExceeded_ShouldRejectExtraRequest()
    {
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        var runner = new StubTesseractRunner(async (_, _, _, ct) =>
        {
            entered.TrySetResult();
            await gate.Task.WaitAsync(ct);
            return new TesseractProcessResult(0, "ICA\n2026-11-29\nATT BETALA 10,00", string.Empty);
        });

        using var service = CreateService(runner, cfg =>
        {
            cfg.MaxConcurrentRequests = 1;
            cfg.ConcurrencyWaitTimeout = TimeSpan.FromMilliseconds(20);
        });

        using var stream1 = CreateDisposablePngStream();
        using var stream2 = CreateDisposablePngStream();

        var firstTask = service.RecognizeReceiptAsync(stream1, "r1.png");
        await entered.Task;

        var secondResult = await service.RecognizeReceiptAsync(stream2, "r2.png");
        secondResult.Success.Should().BeFalse();
        secondResult.ErrorMessage.Should().Contain("upptagen");

        gate.SetResult();
        var firstResult = await firstTask;
        firstResult.Success.Should().BeTrue();
    }
}
