using System.Diagnostics;
using System.IO;

namespace SibansosLauncher.Services;

/// <summary>Menjalankan proses anak dengan kurun waktu aman. Path divalidasi sebelum jalan.</summary>
public static class ProcessRunner
{
    public sealed record Result(int ExitCode, string StandardOutput, string StandardError);

    public static async Task<Result> RunAsync(string exePath, string arguments, int timeoutMs = 20000, string? workingDirectory = null)
    {
        if (!File.Exists(exePath))
        {
            throw new FileNotFoundException("File program tidak ditemukan.", exePath);
        }

        var psi = new ProcessStartInfo
        {
            FileName = exePath,
            Arguments = arguments,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
            WorkingDirectory = workingDirectory ?? Path.GetDirectoryName(exePath) ?? ".",
        };

        using var process = Process.Start(psi)
            ?? throw new InvalidOperationException("Proses gagal dimulai.");
        var stdout = process.StandardOutput.ReadToEndAsync();
        var stderr = process.StandardError.ReadToEndAsync();

        using var cts = new CancellationTokenSource(timeoutMs);
        try
        {
            await process.WaitForExitAsync(cts.Token);
        }
        catch (OperationCanceledException)
        {
            try { process.Kill(entireProcessTree: true); } catch { /* abaikan */ }
            throw new TimeoutException($"Proses terlalu lama berjalan: {Path.GetFileName(exePath)}");
        }

        return new Result(process.ExitCode, await stdout, await stderr);
    }
}
