using System.IO;
using System.Net.Http;
using System.Text.Json;

namespace SibansosLauncher.Services;

/// <summary>
/// Mode uji internal (--selftest): menjalankan seluruh pemeriksaan Fase 1 dan,
/// bila prasyarat terpenuhi, mencoba START -> health-check -> STOP sungguhan.
/// Hasil ditulis sebagai JSON ke berkas tujuan. Tidak membuka browser.
/// </summary>
public static class SelfTestRunner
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
            ? Path.Combine(Path.GetTempPath(), "sibansos-launcher-selftest.json")
            : outArg["--selftest-out=".Length..];

        var steps = new List<Step>();
        object? serverResult = null;

        void Add(string name, bool ok, string detail) => steps.Add(new Step { Name = name, Ok = ok, Detail = detail });

        try
        {
            // --- Uji parser murni ---
            var parsedVersion = PhpChecker.ParseVersion("PHP 8.4.28 (cli) (built: Nov 18 2026) (NTS)");
            Add("parser-versi-php", parsedVersion == new Version(8, 4, 28), $"hasil: {parsedVersion}");

            var modules = PhpChecker.ParseExtensions("[PHP Modules]\ngd\nzip\nmbstring\n\n[Zend Modules]\nZend OPcache\n");
            Add("parser-ekstensi-php", modules.Contains("gd") && modules.Contains("zip") && !modules.Contains("zend opcache"),
                $"terbaca: {string.Join(",", modules.OrderBy(m => m))}");

            var confPath = Path.Combine(Path.GetTempPath(), $"sibansos-httpd-test-{Guid.NewGuid():N}.conf");
            File.WriteAllText(confPath, "# contoh\nListen 8080\n");
            try
            {
                Add("parser-port-apache", XamppDetector.ParseHttpdPort(confPath) == 8080, "Listen 8080 terbaca");
            }
            finally
            {
                File.Delete(confPath);
            }

            // --- Deteksi & pemeriksaan nyata ---
            var settings = LauncherSettings.Load();
            var xampp = XamppDetector.Detect(settings.XamppPath);
            Add("deteksi-xampp", xampp is not null, xampp is null
                ? "XAMPP tidak ditemukan di lokasi mana pun."
                : $"{xampp.RootPath} (sumber: {xampp.Source})");

            PhpInfo? php = null;
            ServiceStatus? apache = null;
            ServiceStatus? mySql = null;
            DatabaseStatus? db = null;
            var portFree = false;

            using (var probe = new LaravelServerManager())
            {
                portFree = probe.IsPortFree(settings.Port);
            }

            Add("port-aplikasi-bebas", portFree, $"port {settings.Port} {(portFree ? "bebas" : "sedang dipakai")}");

            if (xampp is not null)
            {
                php = await PhpChecker.CheckAsync(xampp.PhpExe);
                Add("versi-php", php.VersionOk, php.VersionText);
                Add("ekstensi-php", php.MissingExtensions.Count == 0,
                    php.MissingExtensions.Count == 0 ? "semua ekstensi wajib aktif" : $"kurang: {string.Join(", ", php.MissingExtensions)}");

                apache = await ServiceStatusChecker.CheckApacheAsync(xampp);
                Add("status-apache", true, apache.Detail + $" (port {apache.Port}, wajib: tidak)");

                mySql = await ServiceStatusChecker.CheckMySqlAsync(xampp);
                Add("status-mysql", mySql.IsRunning, mySql.Detail + $" (port {mySql.Port})");

                var envPath = Path.Combine(settings.AppPath, ".env");
                var artisanExists = File.Exists(Path.Combine(settings.AppPath, "artisan"));
                Add("folder-aplikasi", artisanExists && File.Exists(envPath),
                    artisanExists ? settings.AppPath : $"artisan tidak ada di {settings.AppPath}");

                if (File.Exists(envPath))
                {
                    var env = EnvParser.Parse(envPath);
                    db = await DatabaseChecker.CheckAsync(env);
                    Add("koneksi-database", db.CanConnect && db.DatabaseExists && db.EnvReady,
                        db.FriendlyMessage + $" (APP_KEY terdeteksi: {db.EnvReady})");
                }

                var ready = php.VersionOk && php.MissingExtensions.Count == 0
                    && mySql.IsRunning
                    && db is { CanConnect: true, DatabaseExists: true, EnvReady: true }
                    && artisanExists && portFree;

                if (ready)
                {
                    using var manager = new LaravelServerManager();
                    var lines = new List<string>();
                    manager.OutputReceived += line =>
                    {
                        lock (lines) { lines.Add(line); }
                    };

                    string? url = null;
                    string? startError = null;
                    try
                    {
                        url = await manager.StartAsync(settings.AppPath, xampp.PhpExe, settings.Port);
                    }
                    catch (Exception ex)
                    {
                        startError = ex.Message;
                    }

                    var httpStatus = 0;
                    if (url is not null)
                    {
                        try
                        {
                            using var client = new HttpClient { Timeout = TimeSpan.FromSeconds(5) };
                            using var response = await client.GetAsync(url);
                            httpStatus = (int)response.StatusCode;
                        }
                        catch (Exception ex)
                        {
                            startError ??= $"GET gagal: {ex.GetType().Name}";
                        }
                    }

                    var wasRunning = manager.IsRunning;
                    manager.Stop();
                    await Task.Delay(800);
                    var portFreeAfter = manager.IsPortFree(settings.Port);
                    var stopped = !manager.IsRunning;

                    serverResult = new
                    {
                        attempted = true,
                        started = url is not null,
                        healthyHttpStatus = httpStatus,
                        wasRunning,
                        stopped,
                        portFreeAfterStop = portFreeAfter,
                        url,
                        error = startError,
                        lastLines = lines.TakeLast(5).ToArray(),
                    };

                    Add("server-start-health-stop", url is not null && httpStatus < 500 && stopped && portFreeAfter,
                        $"url={url} http={httpStatus} stopped={stopped} portBebasSesudah={portFreeAfter} err={startError}");
                }
                else
                {
                    serverResult = new { attempted = false, reason = "prasyarat belum lengkap (lihat langkah di atas)" };
                    Add("server-start-health-stop", false, "dilewati — prasyarat belum lengkap");
                }
            }
        }
        catch (Exception ex)
        {
            Add("selftest-error", false, $"{ex.GetType().Name}: {ex.Message}");
        }

        var payload = new
        {
            generatedAt = DateTimeOffset.Now.ToString("o"),
            steps,
            server = serverResult,
        };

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
            // Gagal tulis hasil: tetap keluar dengan kode berbeda agar terlihat.
            return 2;
        }

        return 0;
    }
}
