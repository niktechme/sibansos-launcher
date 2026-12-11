using System.IO;
using System.Text.Json;

namespace SibansosLauncher.Services;

/// <summary>
/// Mode uji internal Fase 4 (--selftest-update): tolak zip rusak (SHA), update berhasil
/// (file & data lama utuh), lalu update gagal-migrasi yang memicu rollback penuh.
/// Parameter lewat variabel lingkungan (path zip lokal + manifest JSON lokal).
/// </summary>
public static class SelfTestUpdateRunner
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
            ? Path.Combine(Path.GetTempPath(), "sibansos-launcher-selftest-update.json")
            : outArg["--selftest-out=".Length..];

        var steps = new List<Step>();
        void Add(string name, bool ok, string detail) => steps.Add(new Step { Name = name, Ok = ok, Detail = detail });

        string Required(string name) =>
            Environment.GetEnvironmentVariable(name)
            ?? throw new InvalidOperationException($"Variabel lingkungan {name} belum diatur.");

        ReleaseManifest ReadManifest(string path) =>
            JsonSerializer.Deserialize<ReleaseManifest>(File.ReadAllText(path),
                new JsonSerializerOptions { PropertyNameCaseInsensitive = true })
            ?? throw new InvalidOperationException($"Manifest tidak terbaca: {path}");

        try
        {
            var xampp = XamppDetector.Detect(Required("SIBANSOS_TEST_XAMPP"))
                ?? throw new InvalidOperationException("XAMPP uji tidak ditemukan.");
            var appPath = Required("SIBANSOS_TEST_APP");
            var backupRoot = Required("SIBANSOS_TEST_BACKUP_ROOT");
            var port = int.TryParse(Environment.GetEnvironmentVariable("SIBANSOS_TEST_PORT"), out var p) ? p : 8001;

            using var manager = new LaravelServerManager();
            Func<Task> stopServer = () =>
            {
                if (manager.IsRunning)
                {
                    manager.Stop();
                }

                return Task.CompletedTask;
            };
            Func<Task<string>> startServer = () => manager.StartAsync(appPath, xampp.PhpExe, port);

            string ReadVersion() =>
                UpdateService.ReadInstalledVersion(appPath, new LauncherSettings()) ?? "(tidak ada)";

            // --- 1) Zip rusak (SHA tidak cocok) harus ditolak sebelum menyentuh aplikasi ---
            var badManifest = ReadManifest(Required("SIBANSOS_TEST_MANIFEST_BAD"));
            var preVersion = ReadVersion();
            var rejected = false;
            try
            {
                await UpdateService.ApplyAsync(badManifest, Required("SIBANSOS_TEST_ZIP_BAD"),
                    xampp, appPath, backupRoot, port, stopServer, startServer, null);
            }
            catch (UpdateFailedException)
            {
                rejected = true;
            }

            Add("checksum-rusak-ditolak",
                rejected && ReadVersion() == preVersion,
                $"versi sebelum={preVersion} sesudah={ReadVersion()}");

            // --- 2) Update berhasil ---
            var goodManifest = ReadManifest(Required("SIBANSOS_TEST_MANIFEST_GOOD"));
            await UpdateService.ApplyAsync(goodManifest, Required("SIBANSOS_TEST_ZIP_GOOD"),
                xampp, appPath, backupRoot, port, stopServer, startServer, null);

            var envNow = EnvParser.Parse(Path.Combine(appPath, ".env"));
            var preserved = envNow.GetValueOrDefault("DB_DATABASE") == Required("SIBANSOS_TEST_DB")
                && File.Exists(Path.Combine(appPath, "rilis-baru.txt"))
                && File.Exists(Path.Combine(appPath, "storage", "app", "private", "berkas", "penanda.txt"));
            Add("update-berhasil-data-utuh",
                ReadVersion() == goodManifest.Version && preserved,
                $"versi={ReadVersion()} envDb={envNow.GetValueOrDefault("DB_DATABASE")} running={manager.IsRunning}");
            await stopServer();

            // --- 3) Migrasi gagal -> rollback kode + database ---
            var badMigManifest = ReadManifest(Required("SIBANSOS_TEST_MANIFEST_BADMIG"));
            var rolledBack = false;
            try
            {
                await UpdateService.ApplyAsync(badMigManifest, Required("SIBANSOS_TEST_ZIP_BADMIG"),
                    xampp, appPath, backupRoot, port, stopServer, startServer, null);
            }
            catch (UpdateFailedException ex)
            {
                rolledBack = ex.RolledBack;
            }

            var versionAfterRollback = ReadVersion();
            var markerStillThere = File.Exists(Path.Combine(appPath, "rilis-baru.txt"));
            Add("rollback-saat-migrasi-gagal",
                rolledBack && versionAfterRollback == goodManifest.Version && markerStillThere,
                $"rolledBack={rolledBack} versiSesudah={versionAfterRollback} penandaMasihAda={markerStillThere} running={manager.IsRunning}");
            await stopServer();
        }
        catch (Exception ex)
        {
            steps.Add(new Step { Name = "selftest-update-error", Ok = false, Detail = $"{ex.GetType().Name}: {ex.Message}" });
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

        return steps.All(s => s.Ok) ? 0 : 1;
    }
}
