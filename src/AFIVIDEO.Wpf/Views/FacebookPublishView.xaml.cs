using System.Windows;
using System.Windows.Controls;
using AFIVIDEO.Wpf.ViewModels;

namespace AFIVIDEO.Wpf.Views;

public partial class FacebookPublishView : UserControl
{
    public FacebookPublishView() => InitializeComponent();

    private async void OnLoaded(object sender, RoutedEventArgs e)
    {
        if (DataContext is not FacebookPublishViewModel vm)
            return;
        vm.RefreshAccount(); // Có thể vừa nhập cấu hình ở Cài đặt.
        await vm.RefreshQueueAsync();
        if (vm.Videos.Count == 0)
            await vm.ScanCommand.ExecuteAsync(null);
    }
}
