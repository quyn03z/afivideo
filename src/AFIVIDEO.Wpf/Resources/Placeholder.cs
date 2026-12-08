using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;

namespace AFIVIDEO.Wpf.Resources;

/// <summary>Ô nhập có chữ gợi ý, đặt TextBox bên trong Content.</summary>
public sealed class Placeholder : ContentControl
{
    public static readonly DependencyProperty HintProperty =
        DependencyProperty.Register(nameof(Hint), typeof(string), typeof(Placeholder), new PropertyMetadata(""));

    public string Hint
    {
        get => (string)GetValue(HintProperty);
        set => SetValue(HintProperty, value);
    }

    protected override void OnContentChanged(object oldContent, object newContent)
    {
        base.OnContentChanged(oldContent, newContent);
        if (newContent is not TextBox box)
            return;
        Focusable = false;
        Content = null;
        var hint = new TextBlock
        {
            IsHitTestVisible = false, Opacity = 0.45, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(13, 9, 13, 0),
        };
        hint.SetBinding(TextBlock.TextProperty, new Binding(nameof(Hint)) { Source = this });
        hint.SetBinding(VisibilityProperty, new Binding("Text.Length") { Source = box, Converter = new EmptyToVisible() });
        var grid = new Grid();
        grid.Children.Add(box);
        grid.Children.Add(hint);
        Content = grid;
    }

    private sealed class EmptyToVisible : IValueConverter
    {
        public object Convert(object value, Type targetType, object parameter, System.Globalization.CultureInfo culture) =>
            value is 0 ? Visibility.Visible : Visibility.Collapsed;

        public object ConvertBack(object value, Type targetType, object parameter, System.Globalization.CultureInfo culture) =>
            throw new NotSupportedException();
    }
}
