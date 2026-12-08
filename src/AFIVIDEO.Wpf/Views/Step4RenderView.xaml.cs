using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using AFIVIDEO.Core.Models;
using AFIVIDEO.Wpf.ViewModels;

namespace AFIVIDEO.Wpf.Views;

public partial class Step4RenderView : UserControl
{
    private readonly RotateTransform _rotate = new();
    private readonly TranslateTransform _move = new();
    private Step4RenderViewModel? _vm;
    private string? _imagePath;
    private bool _dragging;

    public Step4RenderView()
    {
        InitializeComponent();
        StickerImage.RenderTransform = new TransformGroup { Children = { _rotate, _move } };
        DataContextChanged += OnDataContextChanged;
    }

    private void OnDataContextChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (_vm is not null)
            _vm.PropertyChanged -= OnViewModelChanged;
        _vm = DataContext as Step4RenderViewModel;
        if (_vm is not null)
            _vm.PropertyChanged += OnViewModelChanged;
        UpdatePreview();
    }

    private void OnViewModelChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(Step4RenderViewModel.StickerPreview) or nameof(Step4RenderViewModel.StickerEnabled))
            UpdatePreview();
    }

    /// <summary>Đặt nhãn dán trong khung xem trước đúng như lúc dựng (cùng StickerPlanner), rồi cho chuyển động.</summary>
    private void UpdatePreview()
    {
        if (_vm?.StickerPreview is not { } plan || !_vm.StickerEnabled)
        {
            StickerImage.Visibility = Visibility.Collapsed;
            return;
        }
        const double k = Step4RenderViewModel.PreviewScale;
        if (_imagePath != plan.Path)
        {
            _imagePath = plan.Path;
            var bitmap = new BitmapImage();
            bitmap.BeginInit();
            bitmap.UriSource = new Uri(plan.Path);
            bitmap.CacheOption = BitmapCacheOption.OnLoad; // không giữ khóa file
            bitmap.EndInit();
            StickerImage.Source = bitmap;
        }
        StickerImage.Visibility = Visibility.Visible;
        StickerImage.Width = plan.Width * k;
        StickerImage.Height = plan.Height * k;
        Canvas.SetLeft(StickerImage, plan.CenterX * k - StickerImage.Width / 2);
        Canvas.SetTop(StickerImage, plan.CenterY * k - StickerImage.Height / 2);
        _rotate.Angle = plan.Angle * 180 / Math.PI;

        _move.BeginAnimation(TranslateTransform.XProperty, null);
        _move.BeginAnimation(TranslateTransform.YProperty, null);
        StickerImage.BeginAnimation(OpacityProperty, null);
        if (_dragging)
            return;
        var amp = plan.Amplitude * k;
        switch (plan.Motion)
        {
            case StickerMotion.Bounce:
                Swing(plan.DirX * amp, plan.DirY * amp, 0.25);
                break;
            case StickerMotion.Shake:
                Swing(-plan.DirY * amp * 0.45, plan.DirX * amp * 0.45, 1 / 12.0);
                break;
            case StickerMotion.Blink:
                var blink = new DoubleAnimationUsingKeyFrames { RepeatBehavior = RepeatBehavior.Forever };
                blink.KeyFrames.Add(new DiscreteDoubleKeyFrame(1, KeyTime.FromTimeSpan(TimeSpan.Zero)));
                blink.KeyFrames.Add(new DiscreteDoubleKeyFrame(0, KeyTime.FromTimeSpan(TimeSpan.FromSeconds(0.55))));
                blink.KeyFrames.Add(new DiscreteDoubleKeyFrame(0, KeyTime.FromTimeSpan(TimeSpan.FromSeconds(0.8))));
                StickerImage.BeginAnimation(OpacityProperty, blink);
                break;
        }
    }

    private void Swing(double x, double y, double seconds)
    {
        DoubleAnimation Make(double to) => new(0, to, TimeSpan.FromSeconds(seconds))
        {
            AutoReverse = true,
            RepeatBehavior = RepeatBehavior.Forever,
            EasingFunction = new SineEase { EasingMode = EasingMode.EaseOut },
        };
        _move.BeginAnimation(TranslateTransform.XProperty, Make(x));
        _move.BeginAnimation(TranslateTransform.YProperty, Make(y));
    }

    private void OnStickerDown(object sender, MouseButtonEventArgs e)
    {
        _dragging = true;
        StickerImage.CaptureMouse();
        UpdatePreview(); // dừng chuyển động khi đang kéo
        e.Handled = true;
    }

    private void OnStickerMove(object sender, MouseEventArgs e)
    {
        if (!_dragging || _vm is null)
            return;
        var p = e.GetPosition(StickerCanvas);
        _vm.StickerX = Math.Round(Math.Clamp(p.X / StickerCanvas.Width * 100, 0, 100), 1);
        _vm.StickerY = Math.Round(Math.Clamp(p.Y / StickerCanvas.Height * 100, 0, 100), 1);
    }

    private void OnStickerUp(object sender, MouseButtonEventArgs e)
    {
        _dragging = false;
        StickerImage.ReleaseMouseCapture();
        UpdatePreview();
    }
}
