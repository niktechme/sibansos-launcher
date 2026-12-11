using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using SibansosLauncher.ViewModels;

namespace SibansosLauncher;

/// <summary>Jendela utama launcher (Fase 1): dashboard status + START/STOP server.</summary>
public partial class MainWindow : Window
{
    private readonly MainViewModel _viewModel = new();

    public MainWindow()
    {
        InitializeComponent();
        DataContext = _viewModel;
        LogBox.TextChanged += OnLogTextChanged;
        Loaded += OnLoaded;
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        // Jendela tidak boleh lebih besar dari area kerja layar (mis. skala 150%+),
        // lalu posisikan ulang di tengah area kerja.
        var work = SystemParameters.WorkArea;
        if (Width > work.Width - 16)
        {
            Width = Math.Max(MinWidth, work.Width - 16);
        }

        if (Height > work.Height - 16)
        {
            Height = Math.Max(MinHeight, work.Height - 16);
        }

        Left = work.Left + Math.Max(0, (work.Width - Width) / 2);
        Top = work.Top + Math.Max(0, (work.Height - Height) / 2);
    }

    private void OnLogTextChanged(object sender, TextChangedEventArgs e)
    {
        LogBox.ScrollToEnd();
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        if (_viewModel.IsServerRunning)
        {
            var answer = MessageBox.Show(
                "Aplikasi SIBANSOS sedang berjalan.\nMatikan aplikasi SIBANSOS juga?",
                "SIBANSOS SBD Launcher",
                MessageBoxButton.YesNo,
                MessageBoxImage.Question);
            if (answer != MessageBoxResult.Yes)
            {
                e.Cancel = true;
                return;
            }

            _viewModel.StopServer();
        }

        _viewModel.Dispose();
        base.OnClosing(e);
    }
}
