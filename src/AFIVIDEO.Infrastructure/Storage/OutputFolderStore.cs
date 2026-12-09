using System.Text.Json;

namespace AFIVIDEO.Infrastructure.Storage;

/// <summary>
/// Thư mục người dùng chọn để lưu video thành phẩm (dùng chung mọi dự án, nhớ giữa các lần mở app).
/// Video vẫn được giữ trong thư mục của app để xem lại và lên lịch đăng; bản ở thư mục này là bản chép ra.
/// </summary>
public sealed class OutputFolderStore(AppPaths paths)
{
    private string FilePath => Path.Combine(paths.Root, "output.json");

    /// <summary>null = chưa chọn (chỉ lưu trong thư mục của app).</summary>
    public string? Folder
    {
        get
        {
            try
            {
                return File.Exists(FilePath) && JsonSerializer.Deserialize<Saved>(File.ReadAllText(FilePath))?.Folder is { Length: > 0 } folder
                    ? folder : null;
            }
            catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
            {
                return null;
            }
        }
        set
        {
            Directory.CreateDirectory(paths.Root);
            if (string.IsNullOrWhiteSpace(value))
                File.Delete(FilePath);
            else
                File.WriteAllText(FilePath, JsonSerializer.Serialize(new Saved(Path.GetFullPath(value))));
        }
    }

    /// <summary>Chép video vào thư mục đã chọn, không ghi đè file trùng tên; trả về đường dẫn bản chép.</summary>
    public static string CopyInto(string video, string folder)
    {
        Directory.CreateDirectory(folder);
        var name = Path.GetFileNameWithoutExtension(video);
        var ext = Path.GetExtension(video);
        var target = Path.Combine(folder, name + ext);
        for (var n = 2; File.Exists(target); n++)
            target = Path.Combine(folder, $"{name} ({n}){ext}");
        File.Copy(video, target);
        return target;
    }

    private sealed record Saved(string Folder);
}
