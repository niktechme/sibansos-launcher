using System.IO;
using System.Text.Json;

namespace SibansosLauncher.Services;

/// <summary>
/// Mode uji internal Fase 2 (--selftest-setup): menjalankan SetupService sungguhan
/// terhadap salinan aplikasi + database uji (parameter lewat variabel lingkungan).
/// Hasil ditulis sebagai JSON. Pembersihan (drop database uji) dilakukan penguji.
/// </summary>
public static class SelfTestSetupRunner
{
    private static string RequiredEnv(string name) =>
        Environment.GetEnvironmentVariable(name)
        ?? throw new InvalidOperationException($"Variabel lingkungan {name} belum diatur.");

    public static async Task<int> RunSetupAsync(string[] args)
    {
        var outArg = args.FirstOrDefault(a => a.StartsWith("--selftest-out=", StringComparison.OrdinalIgnoreCase));
        var outPath = outArg is null
            ? Path.Combine(Path.GetTempPath(), "sibansos-launcher-selftest-setup.json")
            : outArg["--selftest-out=".Length..];

        var steps = new List<SetupStepResult>();
        var exitCode = 0;
        try
        {
            var xamppRoot = RequiredEnv("SIBANSOS_TEST_XAMPP");
            var appPath = RequiredEnv("SIBANSOS_TEST_APP");
            var database = RequiredEnv("SIBANSOS_TEST_DB");
            var adminUser = RequiredEnv("SIBANSOS_TEST_ADMIN_USER");
            var adminPassword = Environment.GetEnvironmentVariable("SIBANSOS_TEST_ADMIN_PASSWORD");
            var appPortText = Environment.GetEnvironmentVariable("SIBANSOS_TEST_PORT");
            var appPort = int.TryParse(appPortText, out var p) ? p : 8001;

            var xampp = XamppDetector.Detect(xamppRoot)
                ?? throw new InvalidOperationException("XAMPP uji tidak valid/tidak ditemukan.");

            var options = new SetupOptions(
                Xampp: xampp,
                AppPath: appPath,
                DatabaseName: database,
                DbPort: XamppDetector.ParseMySqlPort(xampp),
                AppPort: appPort,
                AdminDbUser: adminUser,
                AdminDbPassword: adminPassword,
                NewAdminName: "Admin Uji",
                NewAdminEmail: "admin.uji@sibansos.test",
                NewAdminPassword: "SenangHati123!");

            steps = await SetupService.RunAsync(options, new Progress<string>(_ => { }));
            if (steps.Any(s => !s.Ok))
            {
                exitCode = 1;
            }
        }
        catch (Exception ex)
        {
            steps.Add(new SetupStepResult("selftest-setup-error", false, $"{ex.GetType().Name}: {ex.Message}"));
            exitCode = 1;
        }

        var payload = new
        {
            generatedAt = DateTimeOffset.Now.ToString("o"),
            steps = steps.Select(s => new { s.Name, s.Ok, s.Detail }).ToArray(),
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
            return 2;
        }

        return exitCode;
    }
}
