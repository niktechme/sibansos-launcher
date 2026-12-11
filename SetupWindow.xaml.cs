using System.Windows;
using SibansosLauncher.Services;

namespace SibansosLauncher;

/// <summary>Layar penyiapan pertama kali: formulir singkat + proses otomatis dengan progress.</summary>
public partial class SetupWindow : Window
{
    private readonly XamppInfo _xampp;
    private readonly LauncherSettings _settings;
    private bool _running;

    public SetupWindow(XamppInfo xampp, LauncherSettings settings)
    {
        InitializeComponent();
        _xampp = xampp;
        _settings = settings;
    }

    private async void OnStartClick(object sender, RoutedEventArgs e)
    {
        if (_running)
        {
            return;
        }

        var email = AdminEmailBox.Text.Trim();
        var password = AdminPasswordBox.Password;
        if (!email.Contains('@') || password.Length < 8)
        {
            MessageBox.Show(
                "Isi alamat email yang benar dan kata sandi minimal 8 karakter untuk akun administrator.",
                "Akun Administrator", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        if (password != AdminPasswordConfirmBox.Password)
        {
            MessageBox.Show("Kedua isian kata sandi harus sama.", "Akun Administrator",
                MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        _running = true;
        StartButton.IsEnabled = false;
        CancelButton.IsEnabled = false;
        SetupProgress.Visibility = Visibility.Visible;
        StepsList.Items.Clear();

        var mySqlPort = XamppDetector.ParseMySqlPort(_xampp);
        var options = new SetupOptions(
            Xampp: _xampp,
            AppPath: _settings.AppPath,
            DatabaseName: "sibansos_db",
            DbPort: mySqlPort,
            AppPort: _settings.Port,
            AdminDbUser: "root",
            AdminDbPassword: RootPasswordBox.Password.Length == 0 ? null : RootPasswordBox.Password,
            NewAdminName: AdminNameBox.Text.Trim(),
            NewAdminEmail: email,
            NewAdminPassword: password);

        var progress = new Progress<string>(line =>
        {
            StepsList.Items.Add(line);
            StepsList.ScrollIntoView(StepsList.Items[^1]);
        });

        try
        {
            var results = await SetupService.RunAsync(options, progress);
            var failed = results.FirstOrDefault(r => !r.Ok);
            if (failed is null)
            {
                MessageBox.Show(
                    "Aplikasi berhasil disiapkan dan siap digunakan.\nKlik START APLIKASI pada dashboard untuk menjalankan.",
                    "Berhasil", MessageBoxButton.OK, MessageBoxImage.Information);
                DialogResult = true;
                Close();
            }
            else
            {
                MessageBox.Show(
                    $"Penyiapan berhenti pada tahap: {failed.Name}.\n{failed.Detail}\nPerbaiki penyebabnya (mis. kata sandi root MySQL), lalu coba lagi.",
                    "Penyiapan Belum Selesai", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }
        catch (Exception)
        {
            MessageBox.Show(
                "Penyiapan mengalami kendala tak terduga. Silakan tutup pesan ini dan coba lagi.",
                "Penyiapan Belum Selesai", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        finally
        {
            _running = false;
            StartButton.IsEnabled = true;
            CancelButton.IsEnabled = true;
            SetupProgress.Visibility = Visibility.Collapsed;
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
