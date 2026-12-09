using AFIVIDEO.Wpf.Views;
using System.Diagnostics;
using System.Windows;
using Microsoft.Win32;

namespace AFIVIDEO.Wpf.Services;

public interface IDialogService
{
    IReadOnlyList<string> PickFiles(string title, string filter);
    string? PickFolder(string title);
    string? PickSaveFile(string title, string fileName, string filter);
    /// <param name="danger">Hỏi trước khi xóa: nút chính màu đỏ, mặc định chọn nút Hủy.</param>
    bool Confirm(string message, string yes = "Đồng ý", string no = "Hủy", bool danger = false);
    void ShowError(string message);
    void ShowInfo(string message);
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

    public bool Confirm(string message, string yes = "Đồng ý", string no = "Hủy", bool danger = false) =>
        AppDialog.Show(message, danger ? DialogKind.Danger : DialogKind.Question, primary: yes, secondary: no);

    public void ShowError(string message) => AppDialog.Show(message, DialogKind.Warning);

    public void ShowInfo(string message) => AppDialog.Show(message, DialogKind.Info);

    public void Open(string path)
    {
        if (System.IO.File.Exists(path) || System.IO.Directory.Exists(path))
            Process.Start(new ProcessStartInfo(path) { UseShellExecute = true })?.Dispose();
    }
}
