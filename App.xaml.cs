using System.Threading;
using System.Windows;
using SibansosLauncher.Services;

namespace SibansosLauncher;

/// <summary>Entry aplikasi: mode uji tersembunyi (--selftest) atau GUI satu-instance.</summary>
public partial class App : Application
{
    private static Mutex? _mutex;

    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        if (e.Args.Any(a => a.Equals("--selftest-update", StringComparison.OrdinalIgnoreCase)))
        {
            var exitCode = await SelfTestUpdateRunner.RunAsync(e.Args);
            Shutdown(exitCode);
            return;
        }

        if (e.Args.Any(a => a.Equals("--selftest-backup", StringComparison.OrdinalIgnoreCase)))
        {
            var exitCode = await SelfTestBackupRunner.RunAsync(e.Args);
            Shutdown(exitCode);
            return;
        }

        if (e.Args.Any(a => a.Equals("--selftest-setup", StringComparison.OrdinalIgnoreCase)))
        {
            var exitCode = await SelfTestSetupRunner.RunSetupAsync(e.Args);
            Shutdown(exitCode);
            return;
        }

        if (e.Args.Any(a => a.Equals("--selftest", StringComparison.OrdinalIgnoreCase)))
        {
            var exitCode = await SelfTestRunner.RunAsync(e.Args);
            Shutdown(exitCode);
            return;
        }

        _mutex = new Mutex(initiallyOwned: true, @"Local\SIBANSOS_SBD_LAUNCHER", out var createdNew);
        if (!createdNew)
        {
            MessageBox.Show(
                "SIBANSOS SBD Launcher sudah berjalan. Cukup gunakan jendela yang sudah terbuka.",
                "SIBANSOS SBD Launcher",
                MessageBoxButton.OK,
                MessageBoxImage.Information);
            Shutdown(0);
            return;
        }

        var window = new MainWindow();
        window.Show();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _mutex?.Dispose();
        base.OnExit(e);
    }
}
