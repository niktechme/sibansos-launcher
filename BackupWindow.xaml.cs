using System.Globalization;
using System.IO;
using System.Windows;
using SibansosLauncher.Services;

namespace SibansosLauncher;

/// <summary>Jendela backup/restore: buat backup terverifikasi, pulihkan dengan konfirmasi.</summary>
public partial class BackupWindow : Window
{
    private readonly XamppInfo _xampp;
    private readonly LauncherSettings _settings;
    private readonly Func<Task> _ensureServerStopped;
    private IReadOnlyList<BackupInfo> _backups = [];
    private bool _busy;

    public BackupWindow(XamppInfo xampp, LauncherSettings settings, Func<Task> ensureServerStopped)
    {
        InitializeComponent();
        _xampp = xampp;
        _settings = settings;
        _ensureServerStopped = ensureServerStopped;
        Loaded += (_, _) => RefreshList();
    }

    private string BackupRoot =>
        Path.Combine(Path.GetDirectoryName(_settings.AppPath) ?? _settings.AppPath, "backups");

    private BackupOptions Options(string? databaseOverride = null) =>
        new(_xampp, _settings.AppPath, BackupRoot, databaseOverride);

    private void RefreshList()
    {
        _backups = BackupService.ListBackups(BackupRoot);
        BackupList.Items.Clear();
        foreach (var backup in _backups)
        {
            var date = backup.CreatedAt.ToString("dd MMM yyyy HH:mm", new CultureInfo("id-ID"));
            var size = FormatSize(backup.TotalBytes);
            var state = backup.Verified ? "Terverifikasi" : "PERLU DIPERIKSA";
            BackupList.Items.Add($"{date}  —  {backup.Database}  —  {size}  —  {state}");
        }

        if (_backups.Count == 0)
        {
            StatusText.Text = "Belum ada backup. Klik “BUAT BACKUP SEKARANG” untuk membuat backup pertama.";
        }

        RestoreButton.IsEnabled = false;
    }

    private static string FormatSize(long bytes)
    {
        return bytes switch
        {
            >= 1024L * 1024 * 1024 => $"{bytes / (1024d * 1024 * 1024):0.0} GB",
            >= 1024L * 1024 => $"{bytes / (1024d * 1024):0.0} MB",
            >= 1024 => $"{bytes / 1024d:0.0} KB",
            _ => $"{bytes} B",
        };
    }

    private void OnBackupSelectionChanged(object sender, System.Windows.Controls.SelectionChangedEventArgs e)
    {
        RestoreButton.IsEnabled = BackupList.SelectedIndex >= 0 && !_busy;
    }

    private void SetBusy(bool busy, string message)
    {
        _busy = busy;
        BusyProgress.Visibility = busy ? Visibility.Visible : Visibility.Collapsed;
        CreateButton.IsEnabled = !busy;
        RestoreButton.IsEnabled = !busy && BackupList.SelectedIndex >= 0;
        StatusText.Text = message;
    }

    private async void OnCreateClick(object sender, RoutedEventArgs e)
    {
        if (_busy)
        {
            return;
        }

        SetBusy(true, "Membuat backup… mohon tunggu.");
        try
        {
            var progress = new Progress<string>(line => StatusText.Text = line);
            var info = await BackupService.CreateBackupAsync(Options(), progress);
            StatusText.Text = info.Verified
                ? $"Backup berhasil dibuat dan terverifikasi ({FormatSize(info.TotalBytes)})."
                : "Backup dibuat, tetapi verifikasi gagal. Jangan andalkan backup ini — buat ulang.";
            RefreshList();
        }
        catch (Exception)
        {
            StatusText.Text = "Pembuatan backup gagal. Pastikan MySQL aktif, lalu coba lagi.";
        }
        finally
        {
            SetBusy(false, StatusText.Text);
        }
    }

    private async void OnRestoreClick(object sender, RoutedEventArgs e)
    {
        if (_busy || BackupList.SelectedIndex < 0)
        {
            return;
        }

        var selected = _backups[BackupList.SelectedIndex];
        var answer = MessageBox.Show(
            "Pulihkan backup ini?\n\nSeluruh data database dan dokumen saat ini akan diganti dengan isi backup. " +
            "Launcher akan membuat backup kondisi saat ini terlebih dahulu sebagai pengaman.\n\n" +
            $"Tanggal backup: {selected.CreatedAt:dd MMM yyyy HH:mm}",
            "Konfirmasi Pemulihan",
            MessageBoxButton.YesNo,
            MessageBoxImage.Warning);
        if (answer != MessageBoxResult.Yes)
        {
            return;
        }

        SetBusy(true, "Menyiapkan pemulihan…");
        try
        {
            await _ensureServerStopped();

            var progress = new Progress<string>(line => StatusText.Text = line);
            StatusText.Text = "Membuat backup pengaman kondisi saat ini…";
            await BackupService.CreateBackupAsync(Options(), progress);

            StatusText.Text = "Memulihkan dari backup terpilih…";
            await BackupService.RestoreAsync(selected.FolderPath, Options(), progress);

            MessageBox.Show(
                "Pemulihan selesai. Aplikasi siap dijalankan kembali dengan tombol START APLIKASI.",
                "Berhasil Dipulihkan", MessageBoxButton.OK, MessageBoxImage.Information);
            DialogResult = true;
            Close();
        }
        catch (Exception)
        {
            StatusText.Text = "Pemulihan gagal. Backup pengaman kondisi sebelum pemulihan tetap tersimpan di daftar — hubungi pengembang bila perlu bantuan.";
        }
        finally
        {
            SetBusy(false, StatusText.Text);
        }
    }

    private void OnCloseClick(object sender, RoutedEventArgs e)
    {
        if (!_busy)
        {
            Close();
        }
    }
}
