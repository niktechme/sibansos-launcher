using System.Diagnostics;
using System.IO;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace SibansosLauncher.Services;

public sealed record XamppInfo(string RootPath, string PhpExe, string HttpdExe, string MysqldExe, string Source);

/// <summary>
/// Mendeteksi instalasi XAMPP berlapis: pengaturan tersimpan -> proses berjalan ->
/// registry uninstall -> lokasi umum. Kandidat wajib berisi php/apache/mysql biner.
/// </summary>
public static class XamppDetector
{
    public static bool IsValidRoot(string? root)
    {
        if (string.IsNullOrWhiteSpace(root))
        {
            return false;
        }

        return File.Exists(Path.Combine(root, "php", "php.exe"))
            && File.Exists(Path.Combine(root, "apache", "bin", "httpd.exe"))
            && File.Exists(Path.Combine(root, "mysql", "bin", "mysqld.exe"));
    }

    private static XamppInfo? FromRoot(string root, string source)
    {
        return IsValidRoot(root)
            ? new XamppInfo(
                root,
                Path.Combine(root, "php", "php.exe"),
                Path.Combine(root, "apache", "bin", "httpd.exe"),
                Path.Combine(root, "mysql", "bin", "mysqld.exe"),
                source)
            : null;
    }

    public static XamppInfo? Detect(string? preferredPath)
    {
        if (FromRoot(preferredPath ?? "", "pengaturan tersimpan") is { } saved)
        {
            return saved;
        }

        foreach (var fromProcess in FromRunningProcesses())
        {
            return fromProcess;
        }

        foreach (var fromRegistry in FromRegistry())
        {
            return fromRegistry;
        }

        foreach (var known in KnownPaths())
        {
            if (FromRoot(known, "lokasi umum") is { } found)
            {
                return found;
            }
        }

        return null;
    }

    private static IEnumerable<XamppInfo> FromRunningProcesses()
    {
        foreach (var name in new[] { "httpd", "mysqld" })
        {
            Process[] processes;
            try { processes = Process.GetProcessesByName(name); }
            catch { continue; }

            foreach (var process in processes)
            {
                string? exe = null;
                try { exe = process.MainModule?.FileName; }
                catch { /* akses ditolak: lewati */ }

                if (string.IsNullOrWhiteSpace(exe))
                {
                    continue;
                }

                // <root>\apache\bin\httpd.exe atau <root>\mysql\bin\mysqld.exe -> root = dua tingkat di atas bin
                var binDir = Path.GetDirectoryName(exe);
                var sectionDir = binDir is null ? null : Path.GetDirectoryName(binDir);
                var root = sectionDir is null ? null : Path.GetDirectoryName(sectionDir);
                if (root is not null && FromRoot(root, "proses berjalan") is { } info)
                {
                    yield return info;
                }
            }
        }
    }

    private static IEnumerable<XamppInfo> FromRegistry()
    {
        var roots = new[]
        {
            RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64),
            RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry32),
            RegistryKey.OpenBaseKey(RegistryHive.CurrentUser, RegistryView.Default),
        };
        var subKey = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall";

        foreach (var hive in roots)
        {
            using var uninstall = hive.OpenSubKey(subKey);
            if (uninstall is null)
            {
                continue;
            }

            foreach (var name in uninstall.GetSubKeyNames())
            {
                using var entry = uninstall.OpenSubKey(name);
                var display = entry?.GetValue("DisplayName") as string;
                var location = entry?.GetValue("InstallLocation") as string;
                if (display is not null && display.Contains("XAMPP", StringComparison.OrdinalIgnoreCase)
                    && location is not null && FromRoot(location.TrimEnd('\\'), "registry") is { } info)
                {
                    yield return info;
                }
            }
        }
    }

    private static IEnumerable<string> KnownPaths()
    {
        yield return @"C:\xampp";
        yield return @"D:\xampp";
        var programFiles = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        if (!string.IsNullOrWhiteSpace(programFiles))
        {
            yield return Path.Combine(programFiles, "xampp");
        }

        var programFilesX86 = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);
        if (!string.IsNullOrWhiteSpace(programFilesX86))
        {
            yield return Path.Combine(programFilesX86, "xampp");
        }
    }

    /// <summary>Port Listen pertama pada httpd.conf (Apache), bawaan 80.</summary>
    public static int ParseHttpdPort(string httpdConfPath)
    {
        try
        {
            if (!File.Exists(httpdConfPath))
            {
                return 80;
            }

            foreach (var line in File.ReadLines(httpdConfPath))
            {
                var trimmed = line.Trim();
                if (trimmed.StartsWith('#'))
                {
                    continue;
                }

                var match = Regex.Match(trimmed, @"^Listen\s+(?:[\d.:]*:)?(\d+)\s*$", RegexOptions.IgnoreCase);
                if (match.Success && int.TryParse(match.Groups[1].Value, out var port))
                {
                    return port;
                }
            }
        }
        catch { /* pakai bawaan */ }

        return 80;
    }

    /// <summary>Port MySQL dari my.ini (bagian [mysqld]), bawaan 3306.</summary>
    public static int ParseMySqlPort(XamppInfo xampp)
    {
        var candidates = new[]
        {
            Path.Combine(xampp.RootPath, "mysql", "bin", "my.ini"),
            Path.Combine(xampp.RootPath, "mysql", "data", "my.ini"),
        };

        foreach (var path in candidates)
        {
            try
            {
                if (!File.Exists(path))
                {
                    continue;
                }

                var inMySqlSection = false;
                foreach (var raw in File.ReadLines(path))
                {
                    var line = raw.Trim();
                    if (line.StartsWith('['))
                    {
                        inMySqlSection = line.Equals("[mysqld]", StringComparison.OrdinalIgnoreCase);
                        continue;
                    }

                    if (inMySqlSection && Regex.Match(line, @"^port\s*=\s*(\d+)", RegexOptions.IgnoreCase) is { Success: true } m
                        && int.TryParse(m.Groups[1].Value, out var port))
                    {
                        return port;
                    }
                }
            }
            catch { /* lanjut kandidat berikutnya */ }
        }

        return 3306;
    }
}
