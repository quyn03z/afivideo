using System.IO;
using AFIVIDEO.Core.Models;
using AFIVIDEO.Infrastructure.Storage;

namespace AFIVIDEO.Wpf.Services;

/// <summary>Cầu nối giữa các bước và cửa sổ chính; các hàm do MainViewModel gán.</summary>
public sealed class Workspace(AppPaths paths)
{
    /// <summary>Tên sản phẩm đang nhập, kể cả khi chưa lưu.</summary>
    public Func<string> ProductName { get; set; } = () => "";
    public Func<Task<Project?>> SaveAsync { get; set; } = () => Task.FromResult<Project?>(null);
    public Action<int> GoTo { get; set; } = _ => { };
    public Action<string> SetStatus { get; set; } = _ => { };
    public Action OpenSettings { get; set; } = () => { };

    public void Log(Exception ex)
    {
        try
        {
            Directory.CreateDirectory(paths.Logs);
            File.AppendAllText(Path.Combine(paths.Logs, $"{DateTime.Now:yyyyMMdd}.log"),
                $"[{DateTime.Now:HH:mm:ss}] {ex}{Environment.NewLine}");
        }
        catch (Exception logError) when (logError is IOException or UnauthorizedAccessException)
        {
            // Không ghi được log thì vẫn phải báo lỗi gốc cho người dùng.
        }
    }
}
