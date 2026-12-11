using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text.Json;

namespace SibansosLauncher.Services;

public sealed record ReleaseManifest(
    string Version,
    string ReleasedAt,
    string Zip,
    string Sha256,
    long SizeBytes,
    string MinLauncherVersion)
{
    public string? ZipUrl { get; init; }
    public string? NotesUrl { get; init; }
}

public sealed class UpdateFailedException(string message, bool rolledBack, Exception? inner = null)
    : Exception(message, inner)
{
    public bool RolledBack { get; } = rolledBack;
}

/// <summary>
/// Pembaruan aplikasi dari GitHub Release: backup terverifikasi -> verifikasi SHA-256 ->
/// pasang ke folder staging -> tukar folder (`.env` + `storage` dipertahankan) ->
/// migrasi + health-check. Gagal di tengah = rollback kode + restore database.
/// </summary>
public static class UpdateService
{
    public const string Repo = "niktechme/SIBANSOS-SBD-";

    public static string? ReadInstalledVersion(string appPath, LauncherSettings settings)
    {
        var versionFile = Path.Combine(appPath, "version.json");
        try
        {
            if (File.Exists(versionFile))
            {
                using var doc = JsonDocument.Parse(File.ReadAllText(versionFile));
                if (doc.RootElement.TryGetProperty("version", out var v))
                {
                    return v.GetString();
                }
            }
        }
        catch { /* abaikan */ }

        return settings.InstalledAppVersion;
    }

    public static bool IsNewer(string? current, string latest)
    {
        var cur = ParseVersion(current);
        var lat = ParseVersion(latest);
        return lat is not null && (cur is null || lat > cur);
    }

    private static Version? ParseVersion(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return null;
        }

        var cleaned = text.Trim().TrimStart('v', 'V');
        return Version.TryParse(cleaned, out var version) ? version : null;
    }

    /// <summary>Mengambil manifest rilis terbaru dari GitHub (repo publik, tanpa token).</summary>
    public static async Task<ReleaseManifest?> CheckLatestAsync(CancellationToken cancellationToken = default)
    {
        using var client = new HttpClient { Timeout = TimeSpan.FromSeconds(30) };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("SibansosLauncher/0.1.0");

        using var response = await client.GetAsync(
            $"https://api.github.com/repos/{Repo}/releases/latest", cancellationToken);
        if (!response.IsSuccessStatusCode)
        {
            return null;
        }

        await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
        using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken);
        var root = doc.RootElement;

        string? manifestUrl = null;
        string? zipUrl = null;
        long zipSize = 0;
        if (root.TryGetProperty("assets", out var assets))
        {
            foreach (var asset in assets.EnumerateArray())
            {
                var name = asset.GetProperty("name").GetString() ?? "";
                var url = asset.GetProperty("browser_download_url").GetString();
                if (name.Equals("manifest.json", StringComparison.OrdinalIgnoreCase))
                {
                    manifestUrl = url;
                }
                else if (name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
                {
                    zipUrl = url;
                    zipSize = asset.TryGetProperty("size", out var s) ? s.GetInt64() : 0;
                }
            }
        }

        if (manifestUrl is null || zipUrl is null)
        {
            return null;
        }

        var manifestJson = await client.GetStringAsync(manifestUrl, cancellationToken);
        var manifest = JsonSerializer.Deserialize<ReleaseManifest>(manifestJson,
            new JsonSerializerOptions { PropertyNameCaseInsensitive = true });
        if (manifest is null)
        {
            return null;
        }

        string? notesUrl = manifest.NotesUrl;
        if (notesUrl is null && root.TryGetProperty("html_url", out var html))
        {
            notesUrl = html.GetString();
        }

        return manifest with
        {
            ZipUrl = zipUrl,
            NotesUrl = notesUrl,
            SizeBytes = manifest.SizeBytes > 0 ? manifest.SizeBytes : zipSize,
        };
    }

    public static async Task DownloadZipAsync(
        string url, string destinationPath, IProgress<(long Done, long Total)>? progress, CancellationToken cancellationToken = default)
    {
        using var client = new HttpClient { Timeout = TimeSpan.FromMinutes(30) };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("SibansosLauncher/0.1.0");
        using var response = await client.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
        response.EnsureSuccessStatusCode();

        var total = response.Content.Headers.ContentLength ?? 0;
        Directory.CreateDirectory(Path.GetDirectoryName(destinationPath)!);
        await using var fileStream = File.Create(destinationPath);
        await using var httpStream = await response.Content.ReadAsStreamAsync(cancellationToken);
        var buffer = new byte[81920];
        long done = 0;
        int read;
        while ((read = await httpStream.ReadAsync(buffer, cancellationToken)) > 0)
        {
            await fileStream.WriteAsync(buffer.AsMemory(0, read), cancellationToken);
            done += read;
            progress?.Report((done, total));
        }
    }

    public static string Sha256OfFile(string path)
    {
        using var stream = File.OpenRead(path);
        return Convert.ToHexString(SHA256.HashData(stream));
    }

    /// <summary>
    /// Menerapkan zip rilis lokal yang SUDAH terverifikasi sebagian (unduhan selesai).
    /// stop/start server disuplai pemanggil (launcher/UI atau self-test).
    /// </summary>
    public static async Task ApplyAsync(
        ReleaseManifest manifest,
        string zipPath,
        XamppInfo xampp,
        string appPath,
        string backupRoot,
        int port,
        Func<Task> stopServerAsync,
        Func<Task<string>> startServerAsync,
        IProgress<string>? progress,
        CancellationToken cancellationToken = default)
    {
        void Report(string line) => progress?.Report(line);

        // 1) Verifikasi SHA-256 paket SEBELUM menyentuh aplikasi (gagal cepat & bersih).
        var actualSha = Sha256OfFile(zipPath);
        if (!string.Equals(actualSha, manifest.Sha256, StringComparison.OrdinalIgnoreCase))
        {
            throw new UpdateFailedException(
                "Checksum paket update tidak cocok. Unduhan mungkin rusak atau diubah. Update dibatalkan — aplikasi tidak berubah.",
                rolledBack: false);
        }

        Report("Checksum paket cocok.");

        // 2) Backup penuh (database + data) — wajib berhasil & terverifikasi.
        Report("Membuat backup sebelum update…");
        var backupOptions = new BackupOptions(xampp, appPath, backupRoot);
        var backup = await BackupService.CreateBackupAsync(backupOptions, progress, cancellationToken);
        if (!backup.Verified)
        {
            throw new UpdateFailedException("Backup sebelum update gagal diverifikasi. Update dibatalkan.", rolledBack: false);
        }

        Report("Backup selesai dan terverifikasi.");

        // 3) Hentikan server, ekstrak ke staging, pasang data lama.
        await stopServerAsync();
        Report("Server dihentikan sementara untuk pemasangan update.");

        var parent = Path.GetDirectoryName(appPath)
            ?? throw new InvalidOperationException("Folder aplikasi tidak valid.");
        var stamp = DateTime.Now.ToString("yyyyMMddHHmmss");
        var stagingRoot = Path.Combine(parent, $".update-staging-{stamp}");
        var stagedApp = Path.Combine(stagingRoot, "app");
        var previousApp = Path.Combine(parent, $"app.sebelumnya-{stamp}");

        try
        {
            Directory.CreateDirectory(stagingRoot);
            Report("Memasang file aplikasi baru…");
            ExtractZipSafely(zipPath, stagedApp);
            PreserveCustomerData(appPath, stagedApp);
            EnsureSkeletonDirs(stagedApp);
            EnsureStorageJunction(stagedApp);

            // 4) Tukar folder: lama disimpan utuh untuk rollback.
            Directory.Move(appPath, previousApp);
            try
            {
                Directory.Move(stagedApp, appPath);
            }
            catch
            {
                Directory.Move(previousApp, appPath);
                throw;
            }

            Report("File aplikasi baru terpasang. Menjalankan migrasi database…");
            var migrate = await ProcessRunner.RunAsync(
                xampp.PhpExe, "artisan migrate --force --no-interaction",
                timeoutMs: 300000, workingDirectory: appPath);
            if (migrate.ExitCode != 0)
            {
                throw new InvalidOperationException("Migrasi database gagal dijalankan.");
            }

            var clear = await ProcessRunner.RunAsync(
                xampp.PhpExe, "artisan optimize:clear --no-interaction",
                timeoutMs: 120000, workingDirectory: appPath);
            if (clear.ExitCode != 0)
            {
                throw new InvalidOperationException("Pembersihan cache gagal.");
            }

            Report("Migrasi selesai. Menguji kesehatan aplikasi…");
            _ = await startServerAsync();
            Report("Aplikasi baru sehat dan berjalan.");
        }
        catch (Exception ex)
        {
            Report("Update gagal — memulai pemulihan (rollback)…");
            var rolledBack = false;
            try
            {
                await stopServerAsync();

                // Kembalikan kode lama.
                if (Directory.Exists(previousApp))
                {
                    if (Directory.Exists(appPath))
                    {
                        Directory.Delete(appPath, recursive: true);
                    }

                    Directory.Move(previousApp, appPath);
                }

                // Pulihkan database dari backup pra-update.
                await BackupService.RestoreAsync(backup.FolderPath, backupOptions, progress, cancellationToken);

                // Jalankan kembali versi lama (upaya terbaik).
                try { _ = await startServerAsync(); } catch { /* dilaporkan apa adanya */ }
                rolledBack = true;
            }
            catch
            {
                rolledBack = false;
            }
            finally
            {
                try { if (Directory.Exists(stagingRoot)) Directory.Delete(stagingRoot, recursive: true); } catch { /* abaikan */ }
            }

            throw new UpdateFailedException(
                rolledBack
                    ? $"Update gagal ({ex.Message}). Aplikasi telah dikembalikan ke versi sebelumnya dan database dipulihkan dari backup."
                    : $"Update gagal ({ex.Message}) dan rollback otomatis tidak sepenuhnya berhasil. Backup pra-update tersedia di folder backups — hubungi pengembang dengan laporan diagnostik.",
                rolledBack,
                ex);
        }
        finally
        {
            try { if (Directory.Exists(stagingRoot)) Directory.Delete(stagingRoot, recursive: true); } catch { /* abaikan */ }
        }

        Report($"Update selesai. Versi sebelumnya disimpan di {Path.GetFileName(previousApp)}.");
    }

    private static void PreserveCustomerData(string currentApp, string stagedApp)
    {
        var envSource = Path.Combine(currentApp, ".env");
        if (File.Exists(envSource))
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Path.Combine(stagedApp, ".env"))!);
            File.Copy(envSource, Path.Combine(stagedApp, ".env"), overwrite: true);
        }

        foreach (var sub in new[] { "private", "public" })
        {
            var sourceRoot = Path.Combine(currentApp, "storage", "app", sub);
            if (!Directory.Exists(sourceRoot))
            {
                continue;
            }

            foreach (var file in Directory.EnumerateFiles(sourceRoot, "*", SearchOption.AllDirectories))
            {
                var relative = Path.GetRelativePath(sourceRoot, file);
                var destination = Path.Combine(stagedApp, "storage", "app", sub, relative);
                Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
                File.Copy(file, destination, overwrite: true);
            }
        }
    }

    private static void EnsureSkeletonDirs(string appPath)
    {
        // Zip rilis hanya berisi file; folder kosong wajib dibuat ulang agar
        // cache/view/session Laravel bisa ditulis.
        foreach (var dir in new[]
        {
            "storage/logs",
            "storage/framework/cache/data",
            "storage/framework/sessions",
            "storage/framework/views",
            "storage/app/private/berkas",
            "storage/app/public",
            "bootstrap/cache",
        })
        {
            Directory.CreateDirectory(Path.Combine(appPath, dir.Replace('/', Path.DirectorySeparatorChar)));
        }
    }

    private static void EnsureStorageJunction(string appPath)
    {
        var link = Path.Combine(appPath, "public", "storage");
        var target = Path.Combine(appPath, "storage", "app", "public");
        if (Directory.Exists(link) || File.Exists(link))
        {
            return;
        }

        Directory.CreateDirectory(target);
        var psi = new ProcessStartInfo
        {
            FileName = Path.Combine(Environment.SystemDirectory, "cmd.exe"),
            Arguments = $"/c mklink /J \"{link}\" \"{target}\"",
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
        };
        using var process = Process.Start(psi);
        process?.WaitForExit(15000);
    }

    private static void ExtractZipSafely(string zipPath, string destinationDir)
    {
        var destinationFull = Path.GetFullPath(destinationDir);
        Directory.CreateDirectory(destinationFull);

        using var archive = ZipFile.OpenRead(zipPath);
        foreach (var entry in archive.Entries)
        {
            var destination = Path.GetFullPath(Path.Combine(destinationFull, entry.FullName.Replace('/', Path.DirectorySeparatorChar)));
            if (!destination.StartsWith(destinationFull, StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidOperationException("Paket update berisi jalur file tidak valid. Update dibatalkan.");
            }

            if (string.IsNullOrEmpty(entry.Name))
            {
                Directory.CreateDirectory(destination);
                continue;
            }

            Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
            entry.ExtractToFile(destination, overwrite: true);
        }
    }
}
