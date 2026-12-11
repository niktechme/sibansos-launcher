using MySqlConnector;

namespace SibansosLauncher.Services;

public sealed record DatabaseStatus(bool CanConnect, bool DatabaseExists, bool EnvReady, string FriendlyMessage);

/// <summary>
/// Menguji koneksi MySQL memakai kredensial dari .env aplikasi.
/// Kata sandi hanya di memori — tidak pernah ditulis ke log atau pesan.
/// </summary>
public static class DatabaseChecker
{
    public static async Task<DatabaseStatus> CheckAsync(IReadOnlyDictionary<string, string> env)
    {
        string Get(string key, string fallback) =>
            env.TryGetValue(key, out var value) && !string.IsNullOrWhiteSpace(value) ? value : fallback;

        var host = Get("DB_HOST", "127.0.0.1");
        var portText = Get("DB_PORT", "3306");
        var database = Get("DB_DATABASE", "sibansos_db");
        var user = Get("DB_USERNAME", "");
        var password = Get("DB_PASSWORD", "");
        var appKey = Get("APP_KEY", "");
        var envReady = appKey.StartsWith("base64:") && appKey.Length > 20 && user.Length > 0;

        var builder = new MySqlConnectionStringBuilder
        {
            Server = host,
            Port = uint.TryParse(portText, out var port) ? port : 3306,
            UserID = user,
            Password = password,
            ConnectionTimeout = 6,
        };

        try
        {
            await using var connection = new MySqlConnection(builder.ConnectionString);
            await connection.OpenAsync();

            await using var command = new MySqlCommand(
                "SELECT SCHEMA_NAME FROM INFORMATION_SCHEMA.SCHEMATA WHERE SCHEMA_NAME = @db", connection);
            command.Parameters.AddWithValue("@db", database);
            var found = await command.ExecuteScalarAsync();
            var exists = found is not null;

            return new DatabaseStatus(
                CanConnect: true,
                DatabaseExists: exists,
                EnvReady: envReady,
                FriendlyMessage: exists
                    ? "Terhubung ke database."
                    : "Database belum tersedia. Gunakan Siapkan Aplikasi untuk membuat otomatis.");
        }
        catch (MySqlException ex) when (ex.Number == 1045)
        {
            return new DatabaseStatus(false, false, envReady,
                "Nama pengguna atau kata sandi database tidak cocok. Periksa kembali pengaturan aplikasi.");
        }
        catch (MySqlException)
        {
            return new DatabaseStatus(false, false, envReady,
                "Tidak dapat terhubung ke MySQL. Pastikan MySQL sudah di-Start di XAMPP Control Panel.");
        }
        catch (Exception)
        {
            return new DatabaseStatus(false, false, envReady,
                "Tidak dapat terhubung ke MySQL. Pastikan MySQL sudah di-Start di XAMPP Control Panel.");
        }
    }
}
