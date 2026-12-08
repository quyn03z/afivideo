using System.ComponentModel;
using System.Windows;
using System.Windows.Threading;
using AFIVIDEO.Wpf.ViewModels;

namespace AFIVIDEO.Wpf.Views;

public partial class MainWindow : Window
{
    private readonly MainViewModel _viewModel;
    private bool _canClose;
    private bool _closing;

    public MainWindow(MainViewModel viewModel)
    {
        _viewModel = viewModel;
        InitializeComponent();
        DataContext = viewModel;
    }

    protected override async void OnClosing(CancelEventArgs e)
    {
        base.OnClosing(e);
        if (_canClose)
            return;

        // Tự lưu trước khi đóng; lưu lỗi thì hỏi người dùng.
        e.Cancel = true;
        if (_closing)
            return;
        _closing = true;
        await Dispatcher.Yield(); // Close() không được gọi lại khi sự kiện Closing chưa xong.
        _canClose = await _viewModel.TrySaveAsync()
            || MessageBox.Show(this, "Chưa lưu được dự án. Vẫn thoát?", "AFIVIDEO",
                MessageBoxButton.YesNo, MessageBoxImage.Warning) == MessageBoxResult.Yes;
        if (_canClose && await _viewModel.CountWaitingPostsAsync() is > 0 and var waiting)
            _canClose = MessageBox.Show(this,
                $"Còn {waiting} bài đang chờ app gửi đi (TikTok, hoặc Facebook hẹn sát giờ). App phải đang mở thì mới đăng đúng giờ (có thể thu nhỏ cửa sổ). Bài Facebook đã hẹn giờ trên Facebook thì không ảnh hưởng.\n\nVẫn thoát? Lần mở sau, các bài lỡ giờ sẽ được dời lịch.",
                "AFIVIDEO", MessageBoxButton.YesNo, MessageBoxImage.Warning) == MessageBoxResult.Yes;
        _closing = false;
        if (_canClose)
            Close();
    }
}
