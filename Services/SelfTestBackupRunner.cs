using System.IO;
using System.Text.Json;
using MySqlConnector;

namespace SibansosLauncher.Services;

/// <summary>
/// Mode uji internal Fase 3 (--selftest-backup): backup database sumber (.env aplikasi uji)
/// lalu restore ke database uji terpisah. Hasil ditulis sebagai JSON. Pembersihan oleh penguji.
/// </summary>
public static class SelfTestBackupRunner
{
    private sealed class Step
    {
        public required string Name { get; init; }
        public required bool Ok { get; init; }
        public required string Detail { get; init; }
    }

    public static async Task<int> RunAsync(string[] args)
    {
        var outArg = args.FirstOrDefault(a => a.StartsWith("--selftest-out=", StringComparison.OrdinalIgnoreCase));
        var outPath = outArg is null
            ? Path.Combine(Path.GetTempPath(), "sibansos-launcher-selftest-backup.json")
            : outArg["--selftest-out=".Length..];

        var steps = new List<Step>();
        void Add(string name, bool ok, string detail) => steps.Add(new Step { Name = name, Ok = ok, Detail = detail });

        var exitCode = 0;
        try
        {
            string Required(string name) =>
                Environment.GetEnvironmentVariable(name)
                ?? throw new InvalidOperationException($"Variabel lingkungan {name} belum diatur.");

            var xamppRoot = Required("SIBANSOS_TEST_XAMPP");
            var appPath = Required("SIBANSOS_TEST_APP");
            var targetDb = Required("SIBANSOS_TEST_DB");
            var backupRoot = Required("SIBANSOS_TEST_BACKUP_ROOT");

            var xampp = XamppDetector.Detect(xamppRoot)
                ?? throw new InvalidOperationException("XAMPP uji tidak valid/tidak ditemukan.");

            var sourceOptions = new BackupOptions(xampp, appPath, backupRoot);
            BackupInfo info;
            try
            {
                info = await BackupService.CreateBackupAsync(sourceOptions, null);
                Add("buat-backup", info.Verified, $"{info.FolderPath} ukuran={info.TotalBytes} terverifikasi={info.Verified}");
            }
            catch (Exception ex)
            {
                Add("buat-backup", false, ex.Message);
                throw;
            }

            // Restore ke database uji kosong (dibuat di sini lewat koneksi .env).
            var restoreOptions = new BackupOptions(xampp, appPath, backupRoot, targetDb);
            var env = EnvParser.Parse(Path.Combine(appPath, ".env"));
            var builder = new MySqlConnectionStringBuilder
            {
                Server = env.GetValueOrDefault("DB_HOST", "127.0.0.1"),
                Port = uint.TryParse(env.GetValueOrDefault("DB_PORT", "3306"), out var p) ? p : 3306,
                UserID = env.GetValueOrDefault("DB_USERNAME", ""),
                Password = env.GetValueOrDefault("DB_PASSWORD", ""),
            };

            await using (var admin = new MySqlConnection(builder.ConnectionString))
            {
                await admin.OpenAsync();
                await using var cmd = new MySqlCommand(
                    $"CREATE DATABASE IF NOT EXISTS `{targetDb}` CHARACTER SET utf8mb4 COLLATE utf8mb4_unicode_ci", admin);
                await cmd.ExecuteNonQueryAsync();
            }

            try
            {
                await BackupService.RestoreAsync(info.FolderPath, restoreOptions, null);
                Add("restore-ke-database-uji", true, targetDb);
            }
            catch (Exception ex)
            {
                Add("restore-ke-database-uji", false, ex.Message);
                throw;
            }

            // Verifikasi isi: tabel users terpulihkan dan berisi baris.
            var verifyBuilder = new MySqlConnectionStringBuilder
            {
                Server = builder.Server,
                Port = builder.Port,
                UserID = builder.UserID,
                Password = builder.Password,
                Database = targetDb,
            };
            await using var verify = new MySqlConnection(verifyBuilder.ConnectionString);
            await verify.OpenAsync();
            await using var countCmd = new MySqlCommand("SELECT COUNT(*) FROM users", verify);
            var userCount = Convert.ToInt64(await countCmd.ExecuteScalarAsync());
            Add("isi-database-terpulihkan", userCount > 0, $"users={userCount}");
        }
        catch (Exception ex)
        {
            if (!steps.Any(s => !s.Ok))
            {
                Add("selftest-backup-error", false, $"{ex.GetType().Name}: {ex.Message}");
            }

            exitCode = 1;
        }

        var payload = new { generatedAt = DateTimeOffset.Now.ToString("o"), steps };
        try
        {
            var dir = Path.GetDirectoryName(outPath);
            if (!string.IsNullOrEmpty(dir))
            {
                Directory.CreateDirectory(dir);
            }

            await File.WriteAllTextAsync(outPath,
                JsonSerializer.Serialize(payload, new JsonSerializerOptions { WriteIndented = true }));
        }
        catch
        {
            return 2;
        }

        return exitCode;
    }
}
