using System.ComponentModel;
using System.Diagnostics;
using Phew.Core.Models;

namespace Phew.Infrastructure.Ocr;

public sealed record TesseractProcessResult(int ExitCode, string StandardOutput, string StandardError);

public interface ITesseractProcessRunner
{
    Task<TesseractProcessResult> RunAsync(
        string imageFilePath,
        string languages,
        ReceiptPsmMode psmMode,
        CancellationToken cancellationToken);
}

public sealed class TesseractProcessRunner : ITesseractProcessRunner
{
    private readonly ReceiptOcrConfiguration _config;

    public TesseractProcessRunner(ReceiptOcrConfiguration config)
    {
        _config = config;
    }

    public async Task<TesseractProcessResult> RunAsync(
        string imageFilePath,
        string languages,
        ReceiptPsmMode psmMode,
        CancellationToken cancellationToken)
    {
        var startInfo = new ProcessStartInfo
        {
            FileName = _config.TesseractExecutablePath,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true
        };

        startInfo.ArgumentList.Add(imageFilePath);
        startInfo.ArgumentList.Add("stdout");
        startInfo.ArgumentList.Add("-l");
        startInfo.ArgumentList.Add(languages);
        startInfo.ArgumentList.Add("--psm");
        startInfo.ArgumentList.Add(((int)psmMode).ToString());
        startInfo.ArgumentList.Add("-c");
        startInfo.ArgumentList.Add("preserve_interword_spaces=1");

        using var process = new Process { StartInfo = startInfo };

        try
        {
            if (!process.Start())
            {
                throw new InvalidOperationException("Kunde inte starta Tesseract-processen.");
            }
        }
        catch (Win32Exception ex)
        {
            throw new InvalidOperationException("Tesseract OCR är inte tillgängligt i den här miljön.", ex);
        }

        var stdoutTask = process.StandardOutput.ReadToEndAsync(CancellationToken.None);
        var stderrTask = process.StandardError.ReadToEndAsync(CancellationToken.None);

        try
        {
            await process.WaitForExitAsync(cancellationToken);
        }
        catch (OperationCanceledException)
        {
            TryKillProcess(process);
            throw;
        }

        var stdout = await stdoutTask;
        var stderr = await stderrTask;
        return new TesseractProcessResult(process.ExitCode, stdout, stderr);
    }

    private static void TryKillProcess(Process process)
    {
        try
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
            }
        }
        catch
        {
            // Best-effort cleanup on cancellation/timeout
        }
    }
}
