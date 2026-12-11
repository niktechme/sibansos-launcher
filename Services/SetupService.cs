using System.Diagnostics;
using System.IO;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using MySqlConnector;

namespace SibansosLauncher.Services;

public sealed record SetupOptions(
    XamppInfo Xampp,
    string AppPath,
    string DatabaseName,
    int DbPort,
    int AppPort,
    string AdminDbUser,
    string? AdminDbPassword,
    string? NewAdminName,
    string? NewAdminEmail,
    string? NewAdminPassword);

public sealed record SetupStepResult(string Name, bool Ok, string Detail);

/// <summary>
/// Penyiapan pertama kali: buat database + user aplikasi MySQL, tulis .env,
/// APP_KEY, migrasi awal, seed peran/pengaturan, junction storage, admin pertama.
/// Kata sandi tidak pernah ditulis ke log/hasil. Hanya dijalankan sekali oleh pengguna.
/// </summary>
public static class SetupService
{
    public const string AppDbUser = "sibansos";

    private static readonly Regex SafeIdentifier = new("^[A-Za-z0-9_]+$", RegexOptions.Compiled);

    public static async Task<List<SetupStepResult>> RunAsync(
        SetupOptions options, IProgress<string>? progress, CancellationToken cancellationToken = default)
    {
        var steps = new List<SetupStepResult>();

        void Report(string line)
        {
            steps.Add(new SetupStepResult(line, true, ""));
            progress?.Report(line);
        }

        var envPath = Path.Combine(options.AppPath, ".env");

        bool Fail(string name, string detail)
        {
            steps.Add(new SetupStepResult(name, false, detail));
            progress?.Report($"GAGAL: {name} — {detail}");
            return false;
        }

        if (!SafeIdentifier.IsMatch(options.DatabaseName) || !SafeIdentifier.IsMatch(AppDbUser))
        {
            Fail("Nama database", "Nama database tidak valid.");
            return steps;
        }

        // 1) Koneksi admin MySQL (root XAMPP; kata sandi dari pengguna, hanya di memori).
        MySqlConnection? adminConnection;
        try
        {
            var builder = new MySqlConnectionStringBuilder
            {
                Server = "127.0.0.1",
                Port = (uint)options.DbPort,
                UserID = options.AdminDbUser,
                Password = options.AdminDbPassword ?? "",
                ConnectionTimeout = 8,
            };
            adminConnection = new MySqlConnection(builder.ConnectionString);
            await adminConnection.OpenAsync(cancellationToken);
            Report("Terhubung ke MySQL sebagai administrator.");
        }
        catch (MySqlException)
        {
            Fail("Koneksi administrator MySQL", "Kata sandi administrator MySQL tidak cocok, atau MySQL belum aktif.");
            return steps;
        }

        await using (adminConnection)
        {
            // 2) Database + user aplikasi.
            var appPassword = GeneratePassword(24);
            try
            {
                await ExecuteAsync(adminConnection,
                    $"CREATE DATABASE IF NOT EXISTS `{options.DatabaseName}` CHARACTER SET utf8mb4 COLLATE utf8mb4_unicode_ci",
                    cancellationToken);
                foreach (var host in new[] { "localhost", "127.0.0.1" })
                {
                    await ExecuteAsync(adminConnection,
                        $"CREATE USER IF NOT EXISTS '{AppDbUser}'@'{host}' IDENTIFIED BY '{appPassword}'",
                        cancellationToken);
                    await ExecuteAsync(adminConnection,
                        $"ALTER USER '{AppDbUser}'@'{host}' IDENTIFIED BY '{appPassword}'",
                        cancellationToken);
                    await ExecuteAsync(adminConnection,
                        $"GRANT ALL PRIVILEGES ON `{options.DatabaseName}`.* TO '{AppDbUser}'@'{host}'",
                        cancellationToken);
                }

                await ExecuteAsync(adminConnection, "FLUSH PRIVILEGES", cancellationToken);
                Report($"Database {options.DatabaseName} dan pengguna aplikasi disiapkan.");
            }
            catch (MySqlException ex)
            {
                Fail("Pembuatan database", $"MySQL menolak pembuatan database (kode {ex.Number}).");
                return steps;
            }

            // 3) .env (APP_KEY yang sudah ada dipertahankan apa adanya).
            envPath = Path.Combine(options.AppPath, ".env");
            try
            {
                WriteOrUpdateEnv(envPath, options, appPassword);
                Report("Pengaturan aplikasi (.env) ditulis.");
            }
            catch (Exception ex)
            {
                Fail("Penulisan .env", ex.Message);
                return steps;
            }
        }

        // 4) APP_KEY bila belum ada.
        var env = EnvParser.Parse(envPath);
        if (!env.TryGetValue("APP_KEY", out var appKey) || !appKey.StartsWith("base64:"))
        {
            var keyResult = await RunPhpAsync(options, "key:generate --no-interaction", cancellationToken);
            if (keyResult.ExitCode != 0)
            {
                Fail("Kunci aplikasi (APP_KEY)", "Pembuatan kunci aplikasi gagal.");
                return steps;
            }

            Report("Kunci aplikasi (APP_KEY) dibuat.");
        }
        else
        {
            Report("APP_KEY yang sudah ada dipertahankan.");
        }

        // 5) Migrasi awal.
        var migrate = await RunPhpAsync(options, "migrate --force --no-interaction", cancellationToken);
        if (migrate.ExitCode != 0)
        {
            Fail("Migrasi database awal", "Migrasi gagal. Periksa log server untuk rincian.");
            return steps;
        }

        Report("Migrasi database awal selesai.");

        // 6) Seed peran + pengaturan saja (tanpa data demo).
        foreach (var seeder in new[] { "PeranSeeder", "PengaturanSeeder" })
        {
            var seed = await RunPhpAsync(options, $"db:seed --class={seeder} --force --no-interaction", cancellationToken);
            if (seed.ExitCode != 0)
            {
                Fail($"Pengisian awal {seeder}", "Pengisian data awal gagal.");
                return steps;
            }
        }

        Report("Peran dan pengaturan awal diisi.");

        // 7) Junction public/storage.
        var publicStorage = Path.Combine(options.AppPath, "public", "storage");
        var storagePublic = Path.Combine(options.AppPath, "storage", "app", "public");
        if (!Directory.Exists(publicStorage) && !File.Exists(publicStorage))
        {
            var link = await ProcessRunner.RunAsync(
                Path.Combine(Environment.SystemDirectory, "cmd.exe"),
                $"/c mklink /J \"{publicStorage}\" \"{storagePublic}\"",
                timeoutMs: 20000);
            if (!Directory.Exists(publicStorage))
            {
                Fail("Tautan penyimpanan", "Pembuatan tautan public/storage gagal.");
                return steps;
            }

            _ = link;
        }

        Report("Tautan penyimpanan dokumen siap.");

        // 8) Akun administrator pertama (bila formulir diisi).
        if (!string.IsNullOrWhiteSpace(options.NewAdminEmail))
        {
            var adminOk = await CreateAdminAsync(options, cancellationToken);
            if (!adminOk)
            {
                Fail("Akun administrator", "Pembuatan akun administrator gagal.");
                return steps;
            }

            Report("Akun administrator dibuat.");
        }

        // 9) Verifikasi akhir: koneksi sebagai user aplikasi + tabel users ada.
        var envAfter = EnvParser.Parse(envPath);
        var db = await DatabaseChecker.CheckAsync(envAfter);
        if (!db.CanConnect || !db.DatabaseExists)
        {
            Fail("Verifikasi akhir", db.FriendlyMessage);
            return steps;
        }

        Report("Verifikasi akhir berhasil: aplikasi siap digunakan.");
        return steps;
    }

    private static async Task ExecuteAsync(MySqlConnection connection, string sql, CancellationToken cancellationToken)
    {
        await using var command = new MySqlCommand(sql, connection);
        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    private static string GeneratePassword(int length)
    {
        const string alphabet = "ABCDEFGHJKLMNPQRSTUVWXYZabcdefghijkmnpqrstuvwxyz23456789";
        Span<char> chars = stackalloc char[length];
        for (var i = 0; i < length; i++)
        {
            chars[i] = alphabet[RandomNumberGenerator.GetInt32(alphabet.Length)];
        }

        return new string(chars);
    }

    private static void WriteOrUpdateEnv(string envPath, SetupOptions options, string appPassword)
    {
        var values = new Dictionary<string, string>
        {
            ["DB_CONNECTION"] = "mysql",
            ["DB_HOST"] = "127.0.0.1",
            ["DB_PORT"] = options.DbPort.ToString(),
            ["DB_DATABASE"] = options.DatabaseName,
            ["DB_USERNAME"] = AppDbUser,
            ["DB_PASSWORD"] = appPassword,
        };

        if (!File.Exists(envPath))
        {
            var template = new List<string>
            {
                "APP_NAME=\"SIBANSOS SBD\"",
                "APP_ENV=production",
                "APP_KEY=",
                "APP_DEBUG=false",
                $"APP_URL=http://127.0.0.1:{options.AppPort}",
                "APP_LOCALE=id",
                "APP_FALLBACK_LOCALE=id",
                "APP_FAKER_LOCALE=id_ID",
                "BCRYPT_ROUNDS=12",
                "LOG_CHANNEL=stack",
                "LOG_STACK=single",
                "LOG_LEVEL=warning",
                $"DB_CONNECTION={values["DB_CONNECTION"]}",
                $"DB_HOST={values["DB_HOST"]}",
                $"DB_PORT={values["DB_PORT"]}",
                $"DB_DATABASE={values["DB_DATABASE"]}",
                $"DB_USERNAME={values["DB_USERNAME"]}",
                $"DB_PASSWORD={values["DB_PASSWORD"]}",
                "SESSION_DRIVER=database",
                "CACHE_STORE=database",
                "QUEUE_CONNECTION=database",
                "BROADCAST_CONNECTION=log",
                "MAIL_MAILER=log",
                "FILESYSTEM_DISK=local",
                "",
            };
            File.WriteAllLines(envPath, template);
            return;
        }

        // .env sudah ada: pertahankan semuanya (termasuk APP_KEY), hanya perbarui DB_*.
        var lines = File.ReadAllLines(envPath).ToList();
        var seen = new HashSet<string>();
        for (var i = 0; i < lines.Count; i++)
        {
            var line = lines[i].Trim();
            if (line.Length == 0 || line.StartsWith('#'))
            {
                continue;
            }

            var eq = line.IndexOf('=');
            if (eq <= 0)
            {
                continue;
            }

            var key = line[..eq].Trim();
            if (values.TryGetValue(key, out var value))
            {
                lines[i] = $"{key}={value}";
                seen.Add(key);
            }
        }

        foreach (var (key, value) in values)
        {
            if (!seen.Contains(key))
            {
                lines.Add($"{key}={value}");
            }
        }

        File.WriteAllLines(envPath, lines);
    }

    private static async Task<ProcessRunner.Result> RunPhpAsync(
        SetupOptions options, string arguments, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return await ProcessRunner.RunAsync(options.Xampp.PhpExe, $"artisan {arguments}", timeoutMs: 300000, workingDirectory: options.AppPath);
    }

    private static async Task<bool> CreateAdminAsync(SetupOptions options, CancellationToken cancellationToken)
    {
        var scriptPath = Path.Combine(Path.GetTempPath(), $"sibansos-setup-admin-{Guid.NewGuid():N}.php");
        try
        {
            await File.WriteAllTextAsync(scriptPath, """
                <?php
                $appPath = getenv('SIBANSOS_SETUP_APP');
                $name = getenv('SIBANSOS_ADMIN_NAME');
                $email = getenv('SIBANSOS_ADMIN_EMAIL');
                $password = getenv('SIBANSOS_ADMIN_PASSWORD');
                if (!$appPath || !$email || !$password) { fwrite(STDERR, "data kurang\n"); exit(2); }
                require $appPath . '/vendor/autoload.php';
                $app = require $appPath . '/bootstrap/app.php';
                $app->make(Illuminate\Contracts\Console\Kernel::class)->bootstrap();
                $user = App\Models\User::updateOrCreate(
                    ['email' => $email],
                    ['name' => $name ?: 'Administrator', 'password' => Illuminate\Support\Facades\Hash::make($password)]
                );
                $user->syncRoles(['Administrator']);
                echo "ADMIN_OK\n";
                """, cancellationToken);

            var psi = new ProcessStartInfo
            {
                FileName = options.Xampp.PhpExe,
                Arguments = $"\"{scriptPath}\"",
                WorkingDirectory = options.AppPath,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true,
            };
            psi.Environment["SIBANSOS_SETUP_APP"] = options.AppPath;
            psi.Environment["SIBANSOS_ADMIN_NAME"] = options.NewAdminName ?? "Administrator";
            psi.Environment["SIBANSOS_ADMIN_EMAIL"] = options.NewAdminEmail ?? "";
            psi.Environment["SIBANSOS_ADMIN_PASSWORD"] = options.NewAdminPassword ?? "";

            using var process = Process.Start(psi);
            if (process is null)
            {
                return false;
            }

            var stdout = process.StandardOutput.ReadToEndAsync(cancellationToken);
            var stderr = process.StandardError.ReadToEndAsync(cancellationToken);
            using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(2));
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, timeout.Token);
            await process.WaitForExitAsync(linked.Token);
            var output = await stdout;
            return process.ExitCode == 0 && output.Contains("ADMIN_OK");
        }
        catch
        {
            return false;
        }
        finally
        {
            try { File.Delete(scriptPath); } catch { /* abaikan */ }
        }
    }
}
