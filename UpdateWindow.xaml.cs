using System.Diagnostics;
using System.IO;
using System.Windows;
using SibansosLauncher.Services;

namespace SibansosLauncher;

/// <summary>Dialog pembaruan: tampilkan versi & ukuran, konfirmasi, lalu proses dengan progress.</summary>
public partial class UpdateWindow : Window
{
    private readonly ReleaseManifest _manifest;
    private readonly XamppInfo _xampp;
    private readonly LauncherSettings _settings;
    private readonly Func<Task> _stopServer;
    private readonly Func<Task<string>> _startServer;
    private bool _running;

    public UpdateWindow(
        string currentVersion,
        ReleaseManifest manifest,
        XamppInfo xampp,
        LauncherSettings settings,
        Func<Task> stopServer,
        Func<Task<string>> startServer)
    {
        InitializeComponent();
        _manifest = manifest;
        _xampp = xampp;
        _settings = settings;
        _stopServer = stopServer;
        _startServer = startServer;

        VersionText.Text = $"Versi sekarang: {currentVersion}   →   Versi terbaru: {manifest.Version}";
        SizeText.Text = $"Ukuran unduhan: {FormatSize(manifest.SizeBytes)}";
        StatusText.Text = "Klik MULAI UPDATE bila Anda setuju. Aplikasi akan berhenti sebentar selama pemasangan.";
        UpdateProgress.IsIndeterminate = false;
        UpdateProgress.Value = 0;
    }

    private static string FormatSize(long bytes)
    {
        return bytes switch
        {
            >= 1024L * 1024 => $"{bytes / (1024d * 1024):0} MB",
            >= 1024 => $"{bytes / 1024d:0} KB",
            _ => $"{bytes} B",
        };
    }

    private void OnNotesClick(object sender, RoutedEventArgs e)
    {
        if (!string.IsNullOrWhiteSpace(_manifest.NotesUrl))
        {
            try { Process.Start(new ProcessStartInfo(_manifest.NotesUrl) { UseShellExecute = true }); }
            catch { /* abaikan */ }
        }
    }

    private async void OnStartClick(object sender, RoutedEventArgs e)
    {
        if (_running || string.IsNullOrWhiteSpace(_manifest.ZipUrl))
        {
            return;
        }

        _running = true;
        StartButton.IsEnabled = false;
        CancelButton.IsEnabled = false;
        StepsList.Items.Clear();
        UpdateProgress.IsIndeterminate = true;

        var progress = new Progress<string>(line =>
        {
            StepsList.Items.Add(line);
            StatusText.Text = line;
            StepsList.ScrollIntoView(StepsList.Items[^1]);
        });

        try
        {
            var zipPath = Path.Combine(Path.GetTempPath(), $"sibansos-update-{_manifest.Version}.zip");
            StatusText.Text = "Mengunduh paket pembaruan…";
            var downloadProgress = new Progress<(long Done, long Total)>(value =>
            {
                UpdateProgress.IsIndeterminate = value.Total <= 0;
                if (value.Total > 0)
                {
                    UpdateProgress.Maximum = value.Total;
                    UpdateProgress.Value = value.Done;
                    StatusText.Text = $"Mengunduh paket pembaruan… {value.Done * 100 / value.Total}%";
                }
            });
            await UpdateService.DownloadZipAsync(_manifest.ZipUrl, zipPath, downloadProgress);

            UpdateProgress.IsIndeterminate = true;
            var backupRoot = Path.Combine(Path.GetDirectoryName(_settings.AppPath) ?? _settings.AppPath, "backups");
            await UpdateService.ApplyAsync(
                _manifest, zipPath, _xampp, _settings.AppPath, backupRoot, _settings.Port,
                _stopServer, _startServer, progress);

            MessageBox.Show(
                $"Pembaruan ke versi {_manifest.Version} selesai.\nAplikasi sudah berjalan kembali.",
                "Pembaruan Berhasil", MessageBoxButton.OK, MessageBoxImage.Information);
            DialogResult = true;
            Close();
        }
        catch (UpdateFailedException ex)
        {
            MessageBox.Show(ex.Message, "Pembaruan Bermasalah",
                MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        catch (Exception)
        {
            MessageBox.Show(
                "Pembaruan gagal sebelum pemasangan dimulai. Periksa koneksi internet lalu coba lagi.",
                "Pembaruan Gagal", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        finally
        {
            _running = false;
            StartButton.IsEnabled = true;
            CancelButton.IsEnabled = true;
            UpdateProgress.IsIndeterminate = false;
        }
    }

    private void OnCancelClick(object sender, RoutedEventArgs e)
    {
        if (!_running)
        {
            Close();
        }
    }
}
