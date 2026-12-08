using System.Windows.Controls;

namespace AFIVIDEO.Wpf.Views;

public partial class Step3ScriptView : UserControl
{
    public Step3ScriptView()
    {
        InitializeComponent();
        Loaded += (_, _) => (DataContext as ViewModels.Step3ScriptViewModel)?.RefreshKey();
    }
}
