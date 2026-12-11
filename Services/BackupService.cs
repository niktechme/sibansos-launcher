using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;
using MySqlConnector;

namespace SibansosLauncher.Services;

public sealed record BackupInfo(string FolderPath, DateTime CreatedAt, string Database, long TotalBytes, bool Verified);

public sealed record BackupManifest(
    string CreatedAt,
    string Database,
    List<BackupFileEntry> Files);

public sealed record BackupFileEntry(string Name, long Size, string Sha256);

public sealed record BackupOptions(
    XamppInfo Xampp,
    string AppPath,
    string BackupRoot,
    string? DatabaseNameOverride = null);

/// <summary>
/// Backup pelanggan: dump MySQL (mysqldump XAMPP) + zip (.env + dokumen) + manifest SHA-256,
/// terverifikasi sebelum dinyatakan berhasil. Restore selalu didahului backup kondisi
/// saat ini oleh pemanggil. Kata sandi tidak pernah masuk argumen/log (memakai MYSQL_PWD).
/// </summary>
public static class BackupService
{
    private static readonly Regex SafeIdentifier = new("^[A-Za-z0-9_]+$", RegexOptions.Compiled);

    private sealed record DbCredentials(string Host, int Port, string Database, string User, string Password);

    private static DbCredentials ReadCredentials(string appPath, string? databaseOverride)
    {
        var env = EnvParser.Parse(Path.Combine(appPath, ".env"));
        string Get(string key, string fallback) =>
            env.TryGetValue(key, out var v) && !string.IsNullOrWhiteSpace(v) ? v : fallback;

        var database = databaseOverride ?? Get("DB_DATABASE", "sibansos_db");
        if (!SafeIdentifier.IsMatch(database))
        {
            throw new InvalidOperationException("Nama database tidak valid.");
        }

        return new DbCredentials(
            Get("DB_HOST", "127.0.0.1"),
            int.TryParse(Get("DB_PORT", "3306"), out var port) ? port : 3306,
            database,
            Get("DB_USERNAME", ""),
            Get("DB_PASSWORD", ""));
    }

    public static async Task<BackupInfo> CreateBackupAsync(
        BackupOptions options, IProgress<string>? progress, CancellationToken cancellationToken = default)
    {
        var creds = ReadCredentials(options.AppPath, options.DatabaseNameOverride);
        Directory.CreateDirectory(options.BackupRoot);

        var stamp = DateTime.Now.ToString("yyyyMMdd-HHmmss");
        var folder = Path.Combine(options.BackupRoot, stamp);
        Directory.CreateDirectory(folder);

        // 1) Dump database.
        progress?.Report("Membuat backup database…");
        var sqlPath = Path.Combine(folder, "database.sql");
        await DumpDatabaseAsync(options.Xampp, creds, sqlPath, cancellationToken);
        progress?.Report("Backup database selesai.");

        // 2) Zip data pelanggan (.env + storage).
        progress?.Report("Membuat backup dokumen dan pengaturan…");
        var zipPath = Path.Combine(folder, "data.zip");
        CreateDataZip(options.AppPath, zipPath);
        progress?.Report("Backup dokumen selesai.");

        // 3) Manifest + checksum, lalu verifikasi.
        var files = new List<BackupFileEntry>();
        foreach (var file in new[] { sqlPath, zipPath })
        {
            var info = new FileInfo(file);
            files.Add(new BackupFileEntry(Path.GetFileName(file), info.Length, HashFile(file)));
        }

        var manifest = new BackupManifest(
            CreatedAt: DateTime.Now.ToString("o"),
            Database: creds.Database,
            Files: files);
        await File.WriteAllTextAsync(
            Path.Combine(folder, "manifest.json"),
            JsonSerializer.Serialize(manifest, new JsonSerializerOptions { WriteIndented = true }),
            cancellationToken);

        var verified = VerifyBackupFolder(folder);
        progress?.Report(verified ? "Backup terverifikasi." : "Backup selesai tetapi verifikasi gagal.");
        return new BackupInfo(folder, DateTime.Parse(manifest.CreatedAt), creds.Database,
            files.Sum(f => f.Size), verified);
    }

    public static IReadOnlyList<BackupInfo> ListBackups(string backupRoot)
    {
        var result = new List<BackupInfo>();
        if (!Directory.Exists(backupRoot))
        {
            return result;
        }

        foreach (var dir in Directory.GetDirectories(backupRoot))
        {
            var manifestPath = Path.Combine(dir, "manifest.json");
            if (!File.Exists(manifestPath))
            {
                continue;
            }

            try
            {
                var manifest = JsonSerializer.Deserialize<BackupManifest>(File.ReadAllText(manifestPath));
                if (manifest is null)
                {
                    continue;
                }

                result.Add(new BackupInfo(
                    dir,
                    DateTime.Parse(manifest.CreatedAt),
                    manifest.Database,
                    manifest.Files.Sum(f => f.Size),
                    VerifyBackupFolder(dir)));
            }
            catch
            {
                // Folder backup rusak ditampilkan apa adanya bila manifest terbaca; lewati yang tidak.
            }
        }

        return result.OrderByDescending(b => b.CreatedAt).ToList();
    }

    /// <summary>
    /// Memulihkan database + data dari folder backup. Pemanggil wajib:
    /// (a) konfirmasi pengguna, (b) membuat backup kondisi saat ini terlebih dahulu,
    /// (c) menghentikan server aplikasi.
    /// </summary>
    public static async Task RestoreAsync(
        string backupFolder, BackupOptions options, IProgress<string>? progress, CancellationToken cancellationToken = default)
    {
        var manifestPath = Path.Combine(backupFolder, "manifest.json");
        var manifest = JsonSerializer.Deserialize<BackupManifest>(File.ReadAllText(manifestPath))
            ?? throw new InvalidOperationException("Manifest backup tidak terbaca.");
        if (!VerifyBackupFolder(backupFolder))
        {
            throw new InvalidOperationException("Backup gagal diverifikasi. Restore dibatalkan demi keamanan data.");
        }

        var creds = ReadCredentials(options.AppPath, options.DatabaseNameOverride);
        var targetDb = creds.Database;

        progress?.Report("Mengosongkan database tujuan…");
        await DropAllObjectsAsync(creds, cancellationToken);

        progress?.Report("Memulihkan database…");
        await ImportDumpAsync(options.Xampp, creds, Path.Combine(backupFolder, "database.sql"), cancellationToken);
        progress?.Report("Database dipulihkan.");

        progress?.Report("Memulihkan dokumen dan pengaturan…");
        RestoreDataZip(options.AppPath, Path.Combine(backupFolder, "data.zip"));
        progress?.Report("Dokumen dan pengaturan dipulihkan.");
    }

    private static async Task DumpDatabaseAsync(
        XamppInfo xampp, DbCredentials creds, string sqlPath, CancellationToken cancellationToken)
    {
        var mysqldump = Path.Combine(xampp.RootPath, "mysql", "bin", "mysqldump.exe");
        var psi = new ProcessStartInfo
        {
            FileName = mysqldump,
            Arguments = $"--host={creds.Host} --port={creds.Port} --user={creds.User} " +
                        $"--single-transaction --routines --triggers --events --add-drop-table {creds.Database}",
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
        };
        psi.Environment["MYSQL_PWD"] = creds.Password;

        using var process = Process.Start(psi)
            ?? throw new InvalidOperationException("mysqldump gagal dimulai.");
        await using (var fileStream = File.Create(sqlPath))
        {
            var copyTask = process.StandardOutput.BaseStream.CopyToAsync(fileStream, cancellationToken);
            var errorTask = process.StandardError.ReadToEndAsync(cancellationToken);
            await process.WaitForExitAsync(cancellationToken);
            await copyTask;
            var errors = await errorTask;
            if (process.ExitCode != 0)
            {
                throw new InvalidOperationException($"mysqldump gagal (kode {process.ExitCode}). {errors.Trim()}");
            }
        }
    }

    private static async Task ImportDumpAsync(
        XamppInfo xampp, DbCredentials creds, string sqlPath, CancellationToken cancellationToken)
    {
        var mysql = Path.Combine(xampp.RootPath, "mysql", "bin", "mysql.exe");
        var psi = new ProcessStartInfo
        {
            FileName = mysql,
            Arguments = $"--host={creds.Host} --port={creds.Port} --user={creds.User} {creds.Database}",
            UseShellExecute = false,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
        };
        psi.Environment["MYSQL_PWD"] = creds.Password;

        using var process = Process.Start(psi)
            ?? throw new InvalidOperationException("mysql gagal dimulai.");
        var errorTask = process.StandardError.ReadToEndAsync(cancellationToken);
        var outputTask = process.StandardOutput.ReadToEndAsync(cancellationToken);
        await using (var fileStream = File.OpenRead(sqlPath))
        {
            await fileStream.CopyToAsync(process.StandardInput.BaseStream, cancellationToken);
        }

        process.StandardInput.Close();

        await process.WaitForExitAsync(cancellationToken);
        var errors = await errorTask;
        _ = await outputTask;
        if (process.ExitCode != 0)
        {
            throw new InvalidOperationException($"Impor database gagal (kode {process.ExitCode}). {errors.Trim()}");
        }
    }

    private static async Task DropAllObjectsAsync(DbCredentials creds, CancellationToken cancellationToken)
    {
        var builder = new MySqlConnectionStringBuilder
        {
            Server = creds.Host,
            Port = (uint)creds.Port,
            UserID = creds.User,
            Password = creds.Password,
            Database = creds.Database,
        };

        await using var connection = new MySqlConnection(builder.ConnectionString);
        await connection.OpenAsync(cancellationToken);

        async Task<List<string>> QueryNames(string sql)
        {
            var names = new List<string>();
            await using var command = new MySqlCommand(sql, connection);
            command.Parameters.AddWithValue("@db", creds.Database);
            await using var reader = await command.ExecuteReaderAsync(cancellationToken);
            while (await reader.ReadAsync(cancellationToken))
            {
                names.Add(reader.GetString(0));
            }

            return names;
        }

        async Task Exec(string sql)
        {
            await using var command = new MySqlCommand(sql, connection);
            await command.ExecuteNonQueryAsync(cancellationToken);
        }

        var views = await QueryNames(
            "SELECT TABLE_NAME FROM INFORMATION_SCHEMA.VIEWS WHERE TABLE_SCHEMA = @db");
        var tables = await QueryNames(
            "SELECT TABLE_NAME FROM INFORMATION_SCHEMA.TABLES WHERE TABLE_SCHEMA = @db AND TABLE_TYPE = 'BASE TABLE'");
        var routines = await QueryNames(
            "SELECT CONCAT(ROUTINE_NAME, '|', ROUTINE_TYPE) FROM INFORMATION_SCHEMA.ROUTINES WHERE ROUTINE_SCHEMA = @db");
        var events = await QueryNames(
            "SELECT EVENT_NAME FROM INFORMATION_SCHEMA.EVENTS WHERE EVENT_SCHEMA = @db");

        await Exec("SET FOREIGN_KEY_CHECKS=0");
        foreach (var view in views)
        {
            await Exec($"DROP VIEW IF EXISTS `{view}`");
        }

        foreach (var table in tables)
        {
            await Exec($"DROP TABLE IF EXISTS `{table}`");
        }

        foreach (var routine in routines)
        {
            var parts = routine.Split('|');
            await Exec($"DROP {(parts[1] == "FUNCTION" ? "FUNCTION" : "PROCEDURE")} IF EXISTS `{parts[0]}`");
        }

        foreach (var ev in events)
        {
            await Exec($"DROP EVENT IF EXISTS `{ev}`");
        }

        await Exec("SET FOREIGN_KEY_CHECKS=1");
    }

    private static void CreateDataZip(string appPath, string zipPath)
    {
        using var archive = ZipFile.Open(zipPath, ZipArchiveMode.Create);

        var envFile = Path.Combine(appPath, ".env");
        if (File.Exists(envFile))
        {
            archive.CreateEntryFromFile(envFile, ".env");
        }

        foreach (var sub in new[] { "private", "public" })
        {
            var root = Path.Combine(appPath, "storage", "app", sub);
            if (!Directory.Exists(root))
            {
                continue;
            }

            foreach (var file in Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories))
            {
                var relative = Path.GetRelativePath(appPath, file).Replace('\\', '/');
                archive.CreateEntryFromFile(file, relative);
            }
        }
    }

    private static void RestoreDataZip(string appPath, string zipPath)
    {
        var appFull = Path.GetFullPath(appPath);
        using var archive = ZipFile.OpenRead(zipPath);
        foreach (var entry in archive.Entries)
        {
            if (string.IsNullOrEmpty(entry.Name))
            {
                continue;
            }

            if (!entry.FullName.StartsWith(".env", StringComparison.OrdinalIgnoreCase)
                && !entry.FullName.StartsWith("storage/", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var destination = Path.GetFullPath(Path.Combine(appFull, entry.FullName.Replace('/', Path.DirectorySeparatorChar)));
            if (!destination.StartsWith(appFull, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
            entry.ExtractToFile(destination, overwrite: true);
        }
    }

    public static bool VerifyBackupFolder(string folder)
    {
        try
        {
            var manifestPath = Path.Combine(folder, "manifest.json");
            var manifest = JsonSerializer.Deserialize<BackupManifest>(File.ReadAllText(manifestPath));
            if (manifest is null)
            {
                return false;
            }

            foreach (var file in manifest.Files)
            {
                var path = Path.Combine(folder, file.Name);
                if (!File.Exists(path))
                {
                    return false;
                }

                if (new FileInfo(path).Length != file.Size)
                {
                    return false;
                }

                if (!string.Equals(HashFile(path), file.Sha256, StringComparison.OrdinalIgnoreCase))
                {
                    return false;
                }
            }

            var sql = Path.Combine(folder, "database.sql");
            if (!File.Exists(sql) || new FileInfo(sql).Length == 0)
            {
                return false;
            }

            var tail = File.ReadAllText(sql);
            if (!tail.Contains("Dump completed"))
            {
                return false;
            }

            return true;
        }
        catch
        {
            return false;
        }
    }

    private static string HashFile(string path)
    {
        using var stream = File.OpenRead(path);
        var hash = SHA256.HashData(stream);
        return Convert.ToHexString(hash);
    }
}
