using System.Diagnostics;
using System.Windows;
using Microsoft.Win32;

namespace AFIVIDEO.Wpf.Services;

public interface IDialogService
{
    IReadOnlyList<string> PickFiles(string title, string filter);
    string? PickFolder(string title);
    string? PickSaveFile(string title, string fileName, string filter);
    bool Confirm(string message);
    void ShowError(string message);
    void Open(string path);
}

public sealed class DialogService : IDialogService
{
    public IReadOnlyList<string> PickFiles(string title, string filter)
    {
        var dialog = new OpenFileDialog { Title = title, Filter = filter, Multiselect = true };
        return dialog.ShowDialog() == true ? dialog.FileNames : [];
    }

    public string? PickFolder(string title)
    {
        var dialog = new OpenFolderDialog { Title = title };
        return dialog.ShowDialog() == true ? dialog.FolderName : null;
    }

    public string? PickSaveFile(string title, string fileName, string filter)
    {
        var dialog = new SaveFileDialog { Title = title, FileName = fileName, Filter = filter, OverwritePrompt = true };
        return dialog.ShowDialog() == true ? dialog.FileName : null;
    }

    public bool Confirm(string message) =>
        MessageBox.Show(message, "AFIVIDEO", MessageBoxButton.YesNo, MessageBoxImage.Question) == MessageBoxResult.Yes;

    public void ShowError(string message) =>
        MessageBox.Show(message, "AFIVIDEO", MessageBoxButton.OK, MessageBoxImage.Warning);

    public void Open(string path)
    {
        if (System.IO.File.Exists(path) || System.IO.Directory.Exists(path))
            Process.Start(new ProcessStartInfo(path) { UseShellExecute = true })?.Dispose();
    }
}
