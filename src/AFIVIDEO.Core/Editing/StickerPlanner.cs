using AFIVIDEO.Core.Models;

namespace AFIVIDEO.Core.Editing;

/// <summary>Nhãn dán đã tính sẵn kích thước, góc xoay, vị trí và thời điểm để FFmpeg phủ lên video.</summary>
/// <param name="Width">Chiều rộng sau khi thu phóng (chưa xoay), số chẵn.</param>
/// <param name="Angle">Góc xoay theo chiều kim đồng hồ, radian.</param>
/// <param name="DirX">Hướng mũi tên (vector đơn vị) để nhảy về phía đó.</param>
/// <param name="CenterX">Tâm nhãn dán, px trên khung 1080x1920.</param>
/// <param name="StartFrame">Khung bắt đầu hiện.</param>
/// <param name="Amplitude">Biên độ chuyển động, px.</param>
public sealed record StickerPlan(string Path, int Width, int Height, double Angle, double DirX, double DirY,
    double CenterX, double CenterY, int StartFrame, int EndFrame, StickerMotion Motion, double Amplitude);

public static class StickerPlanner
{
    public const int FrameWidth = 1080;
    public const int FrameHeight = 1920;

    /// <summary>Đoạn chốt đơn hiện ít nhất 2,5 giây.</summary>
    private const int MinCtaFrames = 75;

    public static StickerPlan Plan(RenderConfig config, IReadOnlyList<TimedSentence> sentences, string path, int imageWidth, int imageHeight)
    {
        var total = sentences.Sum(s => s.Frames);
        var start = 0;
        if (config.StickerTiming == StickerTiming.Cta)
        {
            var lastStart = total - (sentences.Count > 0 ? sentences[^1].Frames : 0);
            start = Math.Max(0, Math.Min(sentences.Count > 1 ? lastStart : total, total - MinCtaFrames));
        }

        // Thu phóng theo diện tích để mũi tên vuông và nhãn chữ dài trông cân nhau ở cùng một cỡ.
        var size = Math.Clamp(config.StickerSize, 60, 700);
        var scale = size / Math.Sqrt(Math.Max(1, imageWidth) * (double)Math.Max(1, imageHeight));
        var width = Even(imageWidth * scale);
        var height = Even(imageHeight * scale);

        var (angle, dx, dy) = config.StickerDirection switch
        {
            StickerDirection.DownLeft => (Math.PI / 4, -Math.Sqrt(0.5), Math.Sqrt(0.5)),
            StickerDirection.DownRight => (-Math.PI / 4, Math.Sqrt(0.5), Math.Sqrt(0.5)),
            StickerDirection.Left => (Math.PI / 2, -1.0, 0.0),
            StickerDirection.Right => (-Math.PI / 2, 1.0, 0.0),
            _ => (0.0, 0.0, 1.0),
        };

        return new StickerPlan(path, width, height, angle, dx, dy,
            Math.Clamp(config.StickerX, 0, 100) / 100 * FrameWidth, Math.Clamp(config.StickerY, 0, 100) / 100 * FrameHeight,
            start, total, config.StickerMotion, Math.Round(size * 0.16));
    }

    private static int Even(double value) => Math.Max(2, (int)Math.Round(value / 2) * 2);
}
