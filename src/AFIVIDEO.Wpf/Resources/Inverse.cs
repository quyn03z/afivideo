using System.Globalization;
using System.Windows;
using System.Windows.Data;

namespace AFIVIDEO.Wpf.Resources;

/// <summary>Đảo giá trị bool trong binding; VisibilityInstance: true → ẩn, false → hiện.</summary>
public sealed class Inverse : IValueConverter
{
    public static readonly Inverse Instance = new();
    public static readonly Inverse VisibilityInstance = new() { _toVisibility = true };

    private bool _toVisibility;

    public object Convert(object value, Type targetType, object parameter, CultureInfo culture) =>
        _toVisibility ? (value is true ? Visibility.Collapsed : Visibility.Visible) : value is not true;

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) =>
        _toVisibility ? value is not Visibility.Visible : value is not true;
}
