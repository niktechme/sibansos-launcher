using System.IO;
using System.Text.Json;

namespace SibansosLauncher.Services;

/// <summary>Pengaturan lokal launcher (disimpan di %LOCALAPPDATA%\SibansosLauncher).</summary>
public sealed class LauncherSettings
{
    public string? XamppPath { get; set; }

    public string AppPath { get; set; } = Path.Combine(AppContext.BaseDirectory, "app");

    public int Port { get; set; } = 8000;

    /// <summary>Versi aplikasi terpasang menurut launcher (diperbarui setelah update berhasil).</summary>
    public string? InstalledAppVersion { get; set; }

    private static string DirectoryPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "SibansosLauncher");

    public static string FilePath => Path.Combine(DirectoryPath, "settings.json");

    public static LauncherSettings Load()
    {
        try
        {
            if (File.Exists(FilePath))
            {
                var json = File.ReadAllText(FilePath);
                var loaded = JsonSerializer.Deserialize<LauncherSettings>(json, new JsonSerializerOptions
                {
                    PropertyNameCaseInsensitive = true,
                });
                if (loaded is not null)
                {
                    return loaded;
                }
            }
        }
        catch
        {
            // Pengaturan rusak -> pakai bawaan, jangan gagal total.
        }

        return new LauncherSettings();
    }

    public void Save()
    {
        Directory.CreateDirectory(DirectoryPath);
        var json = JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true });
        File.WriteAllText(FilePath, json);
    }
}
