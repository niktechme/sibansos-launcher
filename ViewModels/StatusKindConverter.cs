using System.Globalization;
using System.Windows.Data;
using System.Windows.Media;

namespace SibansosLauncher.ViewModels;

/// <summary>Warna titik status: hijau siap, kuning peringatan, merah gagal, abu belum jalan.</summary>
public sealed class StatusKindToBrushConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        return value is StatusKind kind
            ? kind switch
            {
                StatusKind.Ready => new SolidColorBrush(Color.FromRgb(0x2E, 0x7D, 0x32)),
                StatusKind.Warning => new SolidColorBrush(Color.FromRgb(0xB7, 0x79, 0x1F)),
                StatusKind.Error => new SolidColorBrush(Color.FromRgb(0xA2, 0x3B, 0x2A)),
                StatusKind.Checking => new SolidColorBrush(Color.FromRgb(0x3D, 0x6E, 0xB0)),
                _ => new SolidColorBrush(Color.FromRgb(0x9A, 0x91, 0x82)),
            }
            : new SolidColorBrush(Color.FromRgb(0x9A, 0x91, 0x82));
    }

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
    {
        throw new NotSupportedException();
    }
}
