using System.Windows;
using System.Windows.Input;
using System.Windows.Media;

namespace AFIVIDEO.Wpf.Views;

public enum DialogKind { Info, Warning, Error, Question, Danger }

/// <summary>Hộp thoại theo giao diện tối của app, thay cho MessageBox của Windows.</summary>
public partial class AppDialog : Window
{
    private AppDialog() => InitializeComponent();

    /// <summary>Trả về true khi bấm nút chính (OK / Đồng ý), false khi bấm Hủy, Esc hoặc đóng.</summary>
    public static bool Show(string message, DialogKind kind, string? title = null, string primary = "OK", string? secondary = null,
        Window? owner = null)
    {
        var (icon, color, defaultTitle) = kind switch
        {
            DialogKind.Info => ("ℹ️", "#2FD8F0", "Thông báo"),
            DialogKind.Warning => ("⚠️", "#F59E0B", "Lưu ý"),
            DialogKind.Error => ("✖", "#F87171", "Có lỗi xảy ra"),
            DialogKind.Danger => ("🗑", "#F87171", "Xác nhận xóa"),
            _ => ("❓", "#F97316", "Xác nhận"),
        };
        var brush = (SolidColorBrush)new BrushConverter().ConvertFromString(color)!;
        var dialog = new AppDialog();
        dialog.TitleText.Text = title ?? defaultTitle;
        dialog.MessageText.Text = message;
        dialog.IconText.Text = icon;
        dialog.IconText.Foreground = brush;
        dialog.IconCircle.Background = new SolidColorBrush(Color.FromArgb(0x26, brush.Color.R, brush.Color.G, brush.Color.B));
        if (kind is not DialogKind.Question)
            dialog.Strip.Background = brush;
        dialog.PrimaryButton.Content = primary;
        if (kind is DialogKind.Danger)
            dialog.PrimaryButton.Background = new LinearGradientBrush(Color.FromRgb(0xDC, 0x26, 0x26), Color.FromRgb(0x99, 0x1B, 0x1B), 0);
        if (secondary is null)
        {
            dialog.SecondaryButton.Visibility = Visibility.Collapsed;
            dialog.PrimaryButton.IsCancel = true; // Esc cũng đóng được hộp thông báo một nút.
        }
        else
            dialog.SecondaryButton.Content = secondary;

        owner ??= Application.Current?.Windows.OfType<Window>().FirstOrDefault(w => w.IsActive)
                  ?? Application.Current?.MainWindow;
        if (owner is { IsVisible: true } && !ReferenceEquals(owner, dialog))
            dialog.Owner = owner;
        else
            dialog.WindowStartupLocation = WindowStartupLocation.CenterScreen;
        dialog.Loaded += (_, _) => (secondary is not null && kind is DialogKind.Danger ? dialog.SecondaryButton : dialog.PrimaryButton).Focus();
        return dialog.ShowDialog() == true;
    }

    private void OnPrimary(object sender, RoutedEventArgs e) => DialogResult = true;

    private void OnSecondary(object sender, RoutedEventArgs e) => DialogResult = false;

    private void OnDrag(object sender, MouseButtonEventArgs e)
    {
        if (e.ButtonState == MouseButtonState.Pressed)
            DragMove();
    }
}
