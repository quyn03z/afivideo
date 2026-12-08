using System.Windows;
using System.Windows.Controls;
using AFIVIDEO.Wpf.ViewModels;

namespace AFIVIDEO.Wpf.Views;

public partial class PublishView : UserControl
{
    public PublishView() => InitializeComponent();

    private async void OnLoaded(object sender, RoutedEventArgs e)
    {
        if (DataContext is not PublishViewModel vm)
            return;
        vm.RefreshAccount(); // Có thể vừa nhập cấu hình ở Cài đặt.
        await vm.RefreshQueueAsync();
        if (vm.Videos.Count == 0)
            await vm.ScanCommand.ExecuteAsync(null);
    }

    /// <summary>Chỉ ghi nhận "chọn tay" khi người dùng đổi, không phải khi app tự khớp.</summary>
    private void OnProductPicked(object sender, SelectionChangedEventArgs e)
    {
        if (sender is ComboBox box && (box.IsDropDownOpen || box.IsKeyboardFocusWithin) && box.DataContext is VideoRow row)
            PublishViewModel.MarkManual(row);
    }
}
