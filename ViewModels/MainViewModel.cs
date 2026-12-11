using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Input;
using SibansosLauncher.Services;

namespace SibansosLauncher.ViewModels;

public enum StatusKind
{
    Unknown,
    Checking,
    Ready,
    Warning,
    Error,
}

public sealed class RelayCommand(Action execute, Func<bool>? canExecute = null) : ICommand
{
    public event EventHandler? CanExecuteChanged
    {
        add => CommandManager.RequerySuggested += value;
        remove => CommandManager.RequerySuggested -= value;
    }

    public bool CanExecute(object? parameter) => canExecute?.Invoke() ?? true;

    public void Execute(object? parameter) => execute();
}

public sealed class MainViewModel : INotifyPropertyChanged, IDisposable
{
    private readonly LauncherSettings _settings;
    private readonly LaravelServerManager _server = new();
    private bool _stoppingIntentionally;
    private bool _canStart;

    public MainViewModel()
    {
        _settings = LauncherSettings.Load();
        _server.OutputReceived += OnServerOutput;
        _server.Exited += OnServerExited;
        RefreshAppVersionText();

        RefreshCommand = new RelayCommand(() => _ = RefreshAllAsync(), () => !IsBusy);
        StartCommand = new RelayCommand(() => _ = StartAsync(), () => CanStart && !IsServerRunning && !IsBusy);
        StopCommand = new RelayCommand(StopServer, () => IsServerRunning);
        OpenBrowserCommand = new RelayCommand(OpenBrowser, () => IsServerRunning);
        PickXamppCommand = new RelayCommand(PickXamppFolder);
        OpenSetupCommand = new RelayCommand(OpenSetup, () => _xampp is not null && !IsServerRunning);
        OpenBackupCommand = new RelayCommand(OpenBackup, () => _xampp is not null && !IsBusy);
        OpenUpdateCommand = new RelayCommand(() => _ = CheckUpdateAsync(), () => !IsBusy && !IsServerRunning);

        _ = RefreshAllAsync();
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    public void RaiseCanExecuteChanged() => CommandManager.InvalidateRequerySuggested();

    private void SetField<T>(ref T field, T value, [CallerMemberName] string propertyName = "")
    {
        if (EqualityComparer<T>.Default.Equals(field, value))
        {
            return;
        }

        field = value;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
    }

    private bool _isBusy;
    public bool IsBusy { get => _isBusy; private set { SetField(ref _isBusy, value); RaiseCanExecuteChanged(); } }

    private bool _isServerRunning;
    public bool IsServerRunning { get => _isServerRunning; private set { SetField(ref _isServerRunning, value); RaiseCanExecuteChanged(); } }

    public bool CanStart { get => _canStart; private set { SetField(ref _canStart, value); RaiseCanExecuteChanged(); } }

    private bool _showSetupButton;
    public bool ShowSetupButton { get => _showSetupButton; private set { SetField(ref _showSetupButton, value); RaiseCanExecuteChanged(); } }

    private string _message = "Memeriksa kesiapan aplikasi…";
    public string Message { get => _message; private set => SetField(ref _message, value); }

    private string _logText = "";
    public string LogText { get => _logText; private set => SetField(ref _logText, value); }

    public string AppPathText => $"Folder aplikasi: {_settings.AppPath}";

    public string PortText => $"Port: {_settings.Port}";

    public string LauncherVersionText => "Launcher v0.1.0 (Fase 1)";

    // Status kartu
    public StatusCard XamppCard { get; } = new("XAMPP");
    public StatusCard PhpCard { get; } = new("PHP (dari XAMPP)");
    public StatusCard ApacheCard { get; } = new("Apache");
    public StatusCard MySqlCard { get; } = new("MySQL");
    public StatusCard DatabaseCard { get; } = new("Database sibansos_db");
    public StatusCard ServerCard { get; } = new("Server Laravel");

    private XamppInfo? _xampp;
    private PhpInfo? _php;
    private bool _mySqlActive;
    private bool _databaseReady;

    public ICommand RefreshCommand { get; }
    public ICommand StartCommand { get; }
    public ICommand StopCommand { get; }
    public ICommand OpenBrowserCommand { get; }
    public ICommand PickXamppCommand { get; }
    public ICommand OpenSetupCommand { get; }
    public ICommand OpenBackupCommand { get; }
    public ICommand OpenUpdateCommand { get; }

    private string _appVersionText = "";
    public string AppVersionText { get => _appVersionText; private set => SetField(ref _appVersionText, value); }

    public void RefreshAppVersionText()
    {
        var version = UpdateService.ReadInstalledVersion(_settings.AppPath, _settings);
        AppVersionText = string.IsNullOrWhiteSpace(version) ? "Aplikasi: belum diketahui" : $"Aplikasi v{version}";
    }

    public async Task RefreshAllAsync()
    {
        if (IsBusy)
        {
            return;
        }

        IsBusy = true;
        try
        {
            SetAllChecking();
            ShowSetupButton = false;

            _xampp = XamppDetector.Detect(_settings.XamppPath);
            if (_xampp is null)
            {
                XamppCard.Set(StatusKind.Error, "Belum ditemukan", "Klik “Pilih Folder XAMPP” bila sudah terpasang di lokasi lain.");
                PhpCard.Set(StatusKind.Error, "Tidak dapat diperiksa", "XAMPP belum ditemukan.");
                MySqlCard.Set(StatusKind.Error, "Tidak dapat diperiksa", "XAMPP belum ditemukan.");
                DatabaseCard.Set(StatusKind.Error, "Tidak dapat diperiksa", "XAMPP belum ditemukan.");
                ServerCard.Set(StatusKind.Unknown, "Belum berjalan", "Menunggu pemeriksaan selesai.");
                CanStart = false;
                Message = "Komputer Anda belum memiliki XAMPP, atau lokasinya belum ditemukan. Aplikasi membutuhkan XAMPP agar dapat berjalan. Pasang XAMPP dari situs resmi Apache Friends (disarankan varian PHP 8.4), atau klik “Pilih Folder XAMPP”.";
                return;
            }

            _settings.XamppPath = _xampp.RootPath;
            _settings.Save();
            XamppCard.Set(StatusKind.Ready, $"Ditemukan — {_xampp.RootPath}", $"sumber: {_xampp.Source}");

            _php = await PhpChecker.CheckAsync(_xampp.PhpExe);
            if (!_php.VersionOk)
            {
                PhpCard.Set(StatusKind.Error, $"Versi {_php.VersionText} (terlalu lama)", "Aplikasi membutuhkan PHP 8.3 atau lebih baru. Perbarui XAMPP ke varian PHP 8.4.");
                CanStart = false;
                Message = "Versi PHP pada XAMPP terlalu lama untuk aplikasi ini. Perbarui XAMPP dari situs resmi Apache Friends (disarankan varian PHP 8.4), lalu klik “Periksa Kembali”.";
                return;
            }

            if (_php.MissingExtensions.Count > 0)
            {
                PhpCard.Set(StatusKind.Error, $"Ekstensi kurang: {string.Join(", ", _php.MissingExtensions)}", "Panduan: aktifkan ekstensi tersebut di file php.ini milik XAMPP, lalu restart Apache.");
                CanStart = false;
                Message = $"Beberapa bagian PHP belum aktif: {string.Join(", ", _php.MissingExtensions)}. Buka file php.ini XAMPP, hapus tanda titik koma (;) di depan nama ekstensi tersebut, simpan, lalu restart Apache di XAMPP Control Panel.";
                return;
            }

            PhpCard.Set(StatusKind.Ready, _php.VersionText, "Semua ekstensi wajib aktif.");

            var apache = await ServiceStatusChecker.CheckApacheAsync(_xampp);
            ApacheCard.Set(apache.IsRunning ? StatusKind.Ready : StatusKind.Warning, apache.Detail, apache.IsRunning ? "" : "Tidak wajib — aplikasi memakai server Laravel sendiri.");
            AppendLog($"Apache: {apache.Detail} (port {apache.Port})");

            var mySql = await ServiceStatusChecker.CheckMySqlAsync(_xampp);
            _mySqlActive = mySql.IsRunning;
            MySqlCard.Set(mySql.IsRunning ? StatusKind.Ready : StatusKind.Error, mySql.Detail, "");
            if (!mySql.IsRunning)
            {
                DatabaseCard.Set(StatusKind.Error, "Tidak dapat diperiksa", "MySQL belum aktif.");
                ServerCard.Set(StatusKind.Unknown, "Belum berjalan", "");
                CanStart = false;
                Message = "Database aplikasi belum aktif. Silakan aktifkan MySQL melalui XAMPP Control Panel (tombol Start pada baris MySQL), tunggu sampai tulisan berwarna hijau, lalu klik “Periksa Kembali”.";
                return;
            }

            var envPath = Path.Combine(_settings.AppPath, ".env");
            if (!File.Exists(envPath))
            {
                DatabaseCard.Set(StatusKind.Error, "Pengaturan aplikasi belum ada", "Klik Siapkan Aplikasi untuk membuat otomatis.");
                CanStart = false;
                ShowSetupButton = true;
                Message = "Pengaturan aplikasi (.env) belum ditemukan. Klik tombol “Siapkan Aplikasi (Pertama Kali)” — launcher akan membuat database dan pengaturan secara otomatis.";
                return;
            }

            var env = EnvParser.Parse(envPath);
            var db = await DatabaseChecker.CheckAsync(env);
            _databaseReady = db.CanConnect && db.DatabaseExists && db.EnvReady;
            if (!db.CanConnect)
            {
                DatabaseCard.Set(StatusKind.Error, "Tidak dapat terhubung", db.FriendlyMessage);
            }
            else if (!db.DatabaseExists)
            {
                DatabaseCard.Set(StatusKind.Warning, "Database belum tersedia", db.FriendlyMessage);
            }
            else if (!db.EnvReady)
            {
                DatabaseCard.Set(StatusKind.Warning, "Pengaturan belum lengkap", "Kunci aplikasi (APP_KEY) atau pengguna database belum diatur.");
            }
            else
            {
                DatabaseCard.Set(StatusKind.Ready, "Terhubung", db.FriendlyMessage);
            }

            if (_server.IsRunning)
            {
                ServerCard.Set(StatusKind.Ready, "Sedang berjalan", _server.Url ?? "");
            }
            else
            {
                ServerCard.Set(StatusKind.Unknown, "Belum berjalan", $"Akan berjalan di {_server.Url ?? $"http://127.0.0.1:{_settings.Port}"}");
            }

            CanStart = _databaseReady;
            ShowSetupButton = !_databaseReady;
            Message = _databaseReady
                ? "Semua siap. Klik START APLIKASI untuk menjalankan."
                : db.FriendlyMessage + " Klik “Siapkan Aplikasi (Pertama Kali)” untuk membuat otomatis.";
        }
        catch (Exception ex)
        {
            Message = $"Pemeriksaan mengalami kendala: {ex.Message}";
            AppendLog($"Galat pemeriksaan: {ex.GetType().Name}");
        }
        finally
        {
            IsBusy = false;
        }
    }

    private async Task StartAsync()
    {
        if (_xampp is null || _php is null)
        {
            Message = "XAMPP/PHP belum siap. Klik “Periksa Kembali” terlebih dulu.";
            return;
        }

        IsBusy = true;
        ServerCard.Set(StatusKind.Checking, "Memulai…", "Menunggu server siap.");
        Message = "Menjalankan aplikasi… mohon tunggu.";
        try
        {
            var url = await StartServerOnlyAsync();
            Message = "Aplikasi sedang berjalan. Browser akan dibuka.";
            AppendLog($"Server siap di {url}");
            OpenBrowser();
        }
        catch (InvalidOperationException ex)
        {
            ServerCard.Set(_server.IsRunning ? StatusKind.Ready : StatusKind.Error,
                _server.IsRunning ? "Sedang berjalan" : "Gagal berjalan", "");
            Message = ex.Message;
            AppendLog($"START gagal: {ex.Message}");
        }
        catch (Exception ex)
        {
            ServerCard.Set(StatusKind.Error, "Gagal berjalan", "");
            Message = $"Aplikasi gagal berjalan ({ex.GetType().Name}). Periksa kembali, atau lihat log server.";
            AppendLog($"START gagal: {ex.GetType().Name}: {ex.Message}");
        }
        finally
        {
            IsBusy = false;
        }
    }

    /// <summary>Menjalankan server tanpa membuka browser (dipakai juga oleh updater).</summary>
    public async Task<string> StartServerOnlyAsync()
    {
        if (_xampp is null)
        {
            throw new InvalidOperationException("XAMPP belum ditemukan.");
        }

        var url = await _server.StartAsync(_settings.AppPath, _xampp.PhpExe, _settings.Port);
        IsServerRunning = true;
        CanStart = false;
        ServerCard.Set(StatusKind.Ready, "Sedang berjalan", url);
        return url;
    }

    private async Task CheckUpdateAsync()
    {
        if (_xampp is null)
        {
            Message = "XAMPP belum ditemukan. Periksa kembali atau pilih folder XAMPP terlebih dulu.";
            return;
        }

        IsBusy = true;
        Message = "Memeriksa pembaruan terbaru di GitHub…";
        try
        {
            var current = UpdateService.ReadInstalledVersion(_settings.AppPath, _settings) ?? "0.0.0";
            var latest = await UpdateService.CheckLatestAsync();
            if (latest is null)
            {
                Message = "Tidak dapat memeriksa pembaruan. Periksa koneksi internet, lalu coba lagi.";
                return;
            }

            if (!UpdateService.IsNewer(current, latest.Version))
            {
                Message = $"Aplikasi sudah versi terbaru (v{latest.Version}).";
                return;
            }

            var window = new UpdateWindow(
                currentVersion: current,
                manifest: latest,
                xampp: _xampp,
                settings: _settings,
                stopServer: () =>
                {
                    if (_server.IsRunning)
                    {
                        StopServer();
                    }

                    return Task.CompletedTask;
                },
                startServer: StartServerOnlyAsync)
            { Owner = Application.Current?.MainWindow };

            if (window.ShowDialog() == true)
            {
                _settings.InstalledAppVersion = latest.Version;
                _settings.Save();
                RefreshAppVersionText();
                Message = $"Pembaruan ke v{latest.Version} selesai.";
            }
            else
            {
                Message = "Semua siap. Klik START APLIKASI untuk menjalankan.";
            }
        }
        catch (Exception)
        {
            Message = "Pemeriksaan pembaruan gagal. Periksa koneksi internet, lalu coba lagi.";
        }
        finally
        {
            IsBusy = false;
        }
    }

    public void StopServer()
    {
        _stoppingIntentionally = true;
        try
        {
            _server.Stop();
        }
        finally
        {
            _stoppingIntentionally = false;
        }

        IsServerRunning = false;
        CanStart = _databaseReady;
        ServerCard.Set(StatusKind.Unknown, "Belum berjalan", "");
        Message = "Aplikasi sudah berhenti. Klik START APLIKASI untuk menjalankan lagi.";
        AppendLog("Server dihentikan oleh pengguna.");
    }

    public void OpenBrowser()
    {
        var url = _server.Url ?? $"http://127.0.0.1:{_settings.Port}";
        try
        {
            Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
        }
        catch
        {
            Message = $"Browser gagal dibuka otomatis. Buka manual: {url}";
        }
    }

    private void OpenSetup()
    {
        if (_xampp is null)
        {
            Message = "XAMPP belum ditemukan. Periksa kembali atau pilih folder XAMPP terlebih dulu.";
            return;
        }

        var window = new SetupWindow(_xampp, _settings) { Owner = Application.Current?.MainWindow };
        if (window.ShowDialog() == true)
        {
            _ = RefreshAllAsync();
        }
    }

    private void OpenBackup()
    {
        if (_xampp is null)
        {
            Message = "XAMPP belum ditemukan. Periksa kembali atau pilih folder XAMPP terlebih dulu.";
            return;
        }

        var window = new BackupWindow(_xampp, _settings, () =>
        {
            if (_server.IsRunning)
            {
                StopServer();
            }

            return Task.CompletedTask;
        })
        { Owner = Application.Current?.MainWindow };
        if (window.ShowDialog() == true)
        {
            _ = RefreshAllAsync();
        }
    }

    private void PickXamppFolder()
    {
        var dialog = new Microsoft.Win32.OpenFolderDialog
        {
            Title = "Pilih folder instalasi XAMPP",
            Multiselect = false,
        };
        if (dialog.ShowDialog() != true)
        {
            return;
        }

        if (XamppDetector.IsValidRoot(dialog.FolderName))
        {
            _settings.XamppPath = dialog.FolderName;
            _settings.Save();
            AppendLog($"Folder XAMPP dipilih manual: {dialog.FolderName}");
            _ = RefreshAllAsync();
        }
        else
        {
            Message = "Folder yang dipilih belum berisi instalasi XAMPP yang lengkap (php, apache, mysql). Pilih folder induk XAMPP yang benar.";
        }
    }

    private void SetAllChecking()
    {
        XamppCard.Set(StatusKind.Checking, "Memeriksa…", "");
        PhpCard.Set(StatusKind.Checking, "Memeriksa…", "");
        ApacheCard.Set(StatusKind.Checking, "Memeriksa…", "");
        MySqlCard.Set(StatusKind.Checking, "Memeriksa…", "");
        DatabaseCard.Set(StatusKind.Checking, "Memeriksa…", "");
        if (!_server.IsRunning)
        {
            ServerCard.Set(StatusKind.Unknown, "Belum berjalan", "");
        }
    }

    private void OnServerOutput(string line)
    {
        AppendLog(line);
    }

    private void OnServerExited()
    {
        Application.Current?.Dispatcher.Invoke(() =>
        {
            if (!IsServerRunning)
            {
                return;
            }

            IsServerRunning = false;
            CanStart = _databaseReady;
            ServerCard.Set(StatusKind.Error, "Berhenti tiba-tiba", "Lihat baris log terakhir di bawah.");
            if (!_stoppingIntentionally)
            {
                Message = "Server aplikasi berhenti tiba-tiba. Periksa pesan terakhir pada log, perbaiki penyebabnya, lalu klik START APLIKASI lagi.";
            }

            AppendLog("Server berhenti.");
        });
    }

    private readonly object _logLock = new();

    private void AppendLog(string line)
    {
        var stamped = $"{DateTime.Now:HH:mm:ss}  {line}";
        var action = new Action(() =>
        {
            lock (_logLock)
            {
                var lines = LogText.Length == 0 ? stamped : LogText + Environment.NewLine + stamped;
                var split = lines.Split('\n');
                if (split.Length > 200)
                {
                    lines = string.Join("\n", split[^200..]);
                }

                LogText = lines;
            }
        });

        if (Application.Current?.Dispatcher.CheckAccess() == true)
        {
            action();
        }
        else
        {
            Application.Current?.Dispatcher.BeginInvoke(action);
        }
    }

    public void Dispose()
    {
        _server.Dispose();
    }
}

public sealed class StatusCard(string title) : INotifyPropertyChanged
{
    private StatusKind _kind = StatusKind.Unknown;
    private string _value = "Memeriksa…";
    private string _detail = "";

    public event PropertyChangedEventHandler? PropertyChanged;

    public string Title => title;

    public StatusKind Kind
    {
        get => _kind;
        private set
        {
            if (_kind != value)
            {
                _kind = value;
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Kind)));
            }
        }
    }

    public string Value
    {
        get => _value;
        private set
        {
            if (_value != value)
            {
                _value = value;
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Value)));
            }
        }
    }

    public string Detail
    {
        get => _detail;
        private set
        {
            if (_detail != value)
            {
                _detail = value;
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Detail)));
            }
        }
    }

    public void Set(StatusKind kind, string value, string detail)
    {
        Kind = kind;
        Value = value;
        Detail = detail;
    }
}
