using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using AFIVIDEO.Infrastructure.Processes;
using AFIVIDEO.Infrastructure.Storage;

namespace AFIVIDEO.Infrastructure.Media;

/// <summary>
/// Ảnh bìa TikTok có nhãn tên sản phẩm (dải trắng chữ đen đậm ở góc dưới bên trái), lấy từ một khung hình của video.
/// Ảnh 1080×1920; nhãn đặt trong vùng TikTok giữ lại khi cắt bìa 3:4 trên lưới trang cá nhân.
/// </summary>
public sealed class CoverMaker(AppPaths paths)
{
    public const int MaxLabel = 30;
    public const double FrameAt = 1.0;

    private const int Width = 1080;
    private const int Height = 1920;
    /// <summary>Đáy vùng TikTok giữ lại khi cắt bìa 9:16 thành 3:4 ở giữa: (1920 + 1440) / 2.</summary>
    private const int GridBottom = 1680;
    private const int LabelHeight = 170;
    private const int TextLeft = 40;
    private const string LabelFont = "C:/Windows/Fonts/segoeuib.ttf";

    /// <summary>Tạo (hoặc lấy lại từ cache) ảnh bìa JPG cho video với nhãn đã cho.</summary>
    public async Task<string> MakeAsync(string videoPath, string label, CancellationToken ct)
    {
        label = Clean(label);
        if (label.Length == 0)
            throw new ArgumentException("Nhãn ảnh bìa trống.", nameof(label));
        var dir = Path.Combine(paths.Cache, "covers");
        Directory.CreateDirectory(dir);
        var stamp = File.GetLastWriteTimeUtc(videoPath).Ticks;
        var key = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes($"{videoPath}|{stamp}|{label}|v3")))[..24];
        var output = Path.Combine(dir, key + ".jpg");
        if (File.Exists(output))
            return output;

        // Chữ đi qua file để khỏi phải thoát ký tự đặc biệt trong bộ lọc FFmpeg.
        var utf8 = new UTF8Encoding(false);
        // Tên file riêng cho mỗi lần gọi: xem trước và lúc đăng có thể dựng cùng một bìa cùng lúc.
        var labelFile = Path.Combine(dir, $"{key}.{Guid.NewGuid():N}.txt");
        await File.WriteAllTextAsync(labelFile, label, utf8, ct).ConfigureAwait(false);

        // Dải trắng chữ đen sát mép trái, đáy nhãn trùng đáy vùng TikTok giữ lại khi cắt bìa 3:4 (y = 1680).
        // Hộp cao cố định (boxh), chữ căn giữa theo chiều cao font để mọi nhãn cùng kích thước dù có dấu hay không.
        var size = FontSize(label);
        var filter = string.Create(CultureInfo.InvariantCulture,
            $"scale={Width}:{Height}:force_original_aspect_ratio=increase,crop={Width}:{Height}," +
            $"drawtext=fontfile='{Escape(LabelFont)}':textfile='{Escape(labelFile)}':fontsize={size}:fontcolor=black:" +
            $"x={TextLeft}:y={GridBottom - LabelHeight}:y_align=font:text_align=M:boxh={LabelHeight}:" +
            $"box=1:boxcolor=white@0.96:boxborderw=0|{TextLeft}");

        var temp = $"{output}.{Guid.NewGuid():N}.jpg";
        try
        {
            await ProcessRunner.RunCheckedAsync(paths.Ffmpeg,
                ["-v", "error", "-y", "-ss", FrameAt.ToString("0.000", CultureInfo.InvariantCulture), "-i", videoPath,
                 "-frames:v", "1", "-vf", filter, "-q:v", "3", temp], ct).ConfigureAwait(false);
            File.Move(temp, output, overwrite: true);
        }
        finally
        {
            File.Delete(labelFile);
            if (File.Exists(temp))
                File.Delete(temp);
        }
        return output;
    }

    /// <summary>Bỏ xuống dòng / khoảng trắng thừa và giới hạn độ dài nhãn.</summary>
    public static string Clean(string? label)
    {
        var text = string.Join(' ', (label ?? "").Split([' ', '\t', '\r', '\n'], StringSplitOptions.RemoveEmptyEntries));
        return text.Length > MaxLabel ? text[..MaxLabel].TrimEnd() : text;
    }

    /// <summary>Chữ to (tối đa 96) và nhỏ dần theo độ dài để nhãn không tràn ra ngoài khung (~1000 px cho phần chữ).</summary>
    internal static int FontSize(string label) =>
        Math.Clamp((int)(1000 / (0.58 * Math.Max(1, label.Length))), 48, 96);

    /// <summary>Đường dẫn trong bộ lọc FFmpeg: dấu / và thoát dấu hai chấm.</summary>
    private static string Escape(string path) => path.Replace('\\', '/').Replace(":", "\\:").Replace("'", "");
}
