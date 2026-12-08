using System.Windows;
using System.Windows.Controls;
using AFIVIDEO.Wpf.ViewModels;

namespace AFIVIDEO.Wpf.Views;

public partial class Step2SourceView : UserControl
{
    public Step2SourceView() => InitializeComponent();

    private void OnDrop(object sender, DragEventArgs e)
    {
        if (DataContext is Step2SourceViewModel vm && e.Data.GetData(DataFormats.FileDrop) is string[] files)
            vm.AddFiles(files);
    }
}
