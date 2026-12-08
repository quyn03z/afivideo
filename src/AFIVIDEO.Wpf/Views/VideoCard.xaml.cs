using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using AFIVIDEO.Wpf.ViewModels;

namespace AFIVIDEO.Wpf.Views;

/// <summary>Thẻ video thành phẩm: phát ngay trong app, mỗi lúc chỉ một thẻ phát.</summary>
public partial class VideoCard : UserControl
{
    private static VideoCard? _active;
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromMilliseconds(200) };
    private bool _opened;
    private bool _playing;
    private bool _seeking;

    public VideoCard()
    {
        InitializeComponent();
        _timer.Tick += (_, _) => UpdateTime();
    }

    private OutputFile? File => DataContext as OutputFile;

    private void OnTogglePlay(object sender, RoutedEventArgs e)
    {
        if (_playing)
            Pause();
        else
            Play();
        e.Handled = true;
    }

    private void Play()
    {
        if (File is not { } file || !System.IO.File.Exists(file.FilePath))
            return;
        if (_active is { } other && other != this)
            other.Pause();
        _active = this;
        if (Player.Source is null)
            Player.Source = new Uri(file.FilePath);
        Player.Visibility = Visibility.Visible;
        Player.Play();
        _playing = true;
        _timer.Start();
        BigPlay.Visibility = Visibility.Collapsed;
        PlayButton.Content = "⏸";
    }

    private void Pause()
    {
        if (!_playing)
            return;
        Player.Pause();
        _playing = false;
        _timer.Stop();
        BigPlay.Visibility = Visibility.Visible;
        PlayButton.Content = "▶";
    }

    private void OnMediaOpened(object sender, RoutedEventArgs e)
    {
        _opened = true;
        if (Player.NaturalDuration.HasTimeSpan)
            Seek.Maximum = Math.Max(0.1, Player.NaturalDuration.TimeSpan.TotalSeconds);
    }

    private void OnMediaEnded(object sender, RoutedEventArgs e)
    {
        Pause();
        Player.Position = TimeSpan.Zero;
        UpdateTime();
    }

    private void OnMediaFailed(object sender, ExceptionRoutedEventArgs e)
    {
        Pause();
        Close();
        TimeText.Text = "⚠ Không phát được, bấm ⛶";
    }

    private void OnToggleMute(object sender, RoutedEventArgs e)
    {
        Player.IsMuted = !Player.IsMuted;
        MuteButton.Content = Player.IsMuted ? "🔇" : "🔊";
    }

    private void OnSeekStart(object sender, MouseButtonEventArgs e) => _seeking = true;

    private void OnSeekEnd(object sender, MouseButtonEventArgs e)
    {
        _seeking = false;
        if (!_opened)
            Play();
        Player.Position = TimeSpan.FromSeconds(Seek.Value);
        UpdateTime();
    }

    private void UpdateTime()
    {
        if (!_opened || _seeking)
            return;
        var now = Player.Position.TotalSeconds;
        Seek.Value = Math.Min(now, Seek.Maximum);
        TimeText.Text = $"{now:0.0}/{Seek.Maximum:0.0}s";
    }

    private void OnOpenExternal(object sender, RoutedEventArgs e)
    {
        Pause();
        if (File is { } file && System.IO.File.Exists(file.FilePath))
            Process.Start(new ProcessStartInfo(file.FilePath) { UseShellExecute = true })?.Dispose();
    }

    /// <summary>Nhả file khi thẻ bị gỡ (đổi dự án, tải lại danh sách).</summary>
    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        Pause();
        Close();
    }

    private void Close()
    {
        _timer.Stop();
        Player.Close();
        Player.Source = null;
        Player.Visibility = Visibility.Collapsed;
        _opened = false;
        if (_active == this)
            _active = null;
    }
}
