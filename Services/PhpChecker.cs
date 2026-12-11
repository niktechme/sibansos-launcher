using System.Text.RegularExpressions;

namespace SibansosLauncher.Services;

public sealed record PhpInfo(string VersionText, Version? Version, IReadOnlyList<string> MissingExtensions)
{
    public bool VersionOk => Version is not null && Version >= new Version(8, 3, 0);
}

/// <summary>Memeriksa versi dan ekstensi PHP milik XAMPP.</summary>
public static class PhpChecker
{
    /// <summary>Ekstensi yang wajib ada agar Laravel SIBANSOS berjalan (dari composer.lock).</summary>
    public static readonly string[] RequiredExtensions =
    [
        "ctype", "curl", "dom", "fileinfo", "filter", "gd", "hash", "iconv", "json",
        "libxml", "mbstring", "openssl", "pcre", "pdo", "pdo_mysql", "session",
        "tokenizer", "xml", "zip",
    ];

    public static Version? ParseVersion(string phpVersionOutput)
    {
        var match = Regex.Match(phpVersionOutput, @"PHP (\d+\.\d+\.\d+)");
        return match.Success && Version.TryParse(match.Groups[1].Value, out var version) ? version : null;
    }

    public static HashSet<string> ParseExtensions(string phpModuleOutput)
    {
        // Format `php -m`: baris pertama "[PHP Modules]", daftar modul,
        // baris kosong, lalu "[Zend Modules]". Header pertama dilewati,
        // daftar berhenti di baris kosong / header berikutnya.
        var result = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var raw in phpModuleOutput.Split('\n'))
        {
            var line = raw.Trim();
            if (line.StartsWith('['))
            {
                if (result.Count > 0)
                {
                    break;
                }

                continue;
            }

            if (line.Length == 0)
            {
                if (result.Count > 0)
                {
                    break;
                }

                continue;
            }

            result.Add(line.ToLowerInvariant());
        }

        return result;
    }

    public static async Task<PhpInfo> CheckAsync(string phpExe)
    {
        var versionResult = await ProcessRunner.RunAsync(phpExe, "-v", timeoutMs: 15000);
        var moduleResult = await ProcessRunner.RunAsync(phpExe, "-m", timeoutMs: 15000);

        var version = ParseVersion(versionResult.StandardOutput);
        var present = ParseExtensions(moduleResult.StandardOutput);
        var missing = RequiredExtensions
            .Where(e => !present.Contains(e))
            .ToList();

        return new PhpInfo(versionResult.StandardOutput.Split('\n')[0].Trim(), version, missing);
    }
}
