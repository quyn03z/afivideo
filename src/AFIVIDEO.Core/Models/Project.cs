using System.Text.Json.Serialization;

namespace AFIVIDEO.Core.Models;

/// <summary>Rổ chứa clip. Raw = rổ chung; ARoll/BRoll chỉ còn để đọc dự án cũ.</summary>
public enum ClipRole { Raw, ARoll, BRoll, Hook, Body, Cta }

public enum VideoLayout { Fill, BlurBackground, FitBlack }

public enum SubtitleStyle { Viral, Clean, Box }

public enum TransitionMode { None, Random, Fade, Slide, Zoom, Circle, Pixelize, FadeBlack }

/// <summary>Nhóm hiệu ứng âm thanh, quyết định chỗ được chèn trong video.</summary>
public enum SfxCategory { Whoosh, Pop, Ding, Money, Click, Success }

/// <summary>All = dùng mọi sound trong kho; Selected = chỉ dùng sound người dùng đã tích.</summary>
public enum SfxMode { All, Selected }

/// <summary>Hướng mũi tên trên video. Mọi nhãn dán gốc đều chỉ xuống, app xoay theo hướng này.</summary>
public enum StickerDirection { Down, DownLeft, DownRight, Left, Right }

public enum StickerMotion { Bounce, Shake, Blink, None }

/// <summary>AI dùng để viết kịch bản ở bước 3.</summary>
public enum AiProvider { Claude, Gemini }

/// <summary>Cta = từ câu chốt đơn (câu cuối) đến hết video; Always = suốt video.</summary>
public enum StickerTiming { Cta, Always }

/// <summary>Dữ liệu tổng của một dự án (công thức).</summary>
public sealed class Project
{
    public const int CurrentSchemaVersion = 2;

    public int SchemaVersion { get; set; } = CurrentSchemaVersion;
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Name { get; set; } = "Dự án mới";
    public DateTimeOffset UpdatedAt { get; set; } = DateTimeOffset.UtcNow;
    public ProductInfo Product { get; set; } = new();
    public bool UseBaskets { get; set; }
    public List<MediaClip> Clips { get; set; } = [];
    public ScriptOptions ScriptOptions { get; set; } = new();
    public List<ScriptVariant> Scripts { get; set; } = [];
    public RenderConfig Render { get; set; } = new();

    /// <summary>Tên file của đợt dựng gần nhất; chỉ đợt này được hiển thị, video cũ vẫn nằm trong thư mục.</summary>
    public List<string> LastRender { get; set; } = [];

    /// <summary>Chỉ dùng để đọc phiên bản 1.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public List<LegacySegment>? Script { get; set; }

    /// <summary>Chuyển dự án phiên bản 1 lên phiên bản hiện tại mà không mất dữ liệu.</summary>
    public void Migrate()
    {
        if (SchemaVersion < 2)
        {
            var text = string.Join("\n", (Script ?? []).Select(s => s.Text.Trim()).Where(t => t.Length > 0));
            if (text.Length > 0)
                Scripts.Add(new ScriptVariant { Text = text });

            Product.Info = string.Join("\n", new[]
            {
                Product.Info,
                Product.Highlights,
                string.IsNullOrWhiteSpace(Product.Price) ? null : $"Giá: {Product.Price}",
                string.IsNullOrWhiteSpace(Product.CallToAction) ? null : $"Kêu gọi: {Product.CallToAction}",
            }.Where(t => !string.IsNullOrWhiteSpace(t)));
            Product.Highlights = Product.Price = Product.CallToAction = null;
        }
        Script = null;
        SchemaVersion = CurrentSchemaVersion;
    }
}

public sealed class LegacySegment
{
    public string Text { get; set; } = "";
}

public sealed class ProductInfo
{
    public string Name { get; set; } = "";
    public string Industry { get; set; } = "";
    public string Audience { get; set; } = "";
    public string Info { get; set; } = "";
    public string Angle { get; set; } = "Review chân thực, bóc hộp";
    public string Language { get; set; } = "Tiếng Việt";
    public List<string> ReferenceImages { get; set; } = [];

    /// <summary>Link affiliate (Shopee...) của sản phẩm, đưa vào bài đăng Facebook Reels.</summary>
    public string AffiliateLink { get; set; } = "";

    /// <summary>Nội dung bài đăng do người dùng tự viết; trống thì app tự tạo từ kịch bản.</summary>
    public string PostText { get; set; } = "";

    /// <summary>Hashtag do người dùng tự nhập; trống thì app tự tạo theo tên sản phẩm.</summary>
    public string Hashtags { get; set; } = "";

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public string? Price { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public string? Highlights { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public string? CallToAction { get; set; }
}

public sealed class MediaClip
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Path { get; set; } = "";
    public ClipRole Role { get; set; } = ClipRole.Raw;

    /// <summary>Điểm bắt đầu trong file gốc (giây), khác 0 khi là cảnh được tách.</summary>
    public double Start { get; set; }

    /// <summary>Thời lượng sử dụng (giây); 0 = chưa quét.</summary>
    public double Duration { get; set; }

    public bool IsHdr { get; set; }
    public bool IsScene { get; set; }
}

public sealed class ScriptOptions
{
    public int VariantCount { get; set; } = 3;
    public int TargetSeconds { get; set; } = 30;
    public string Samples { get; set; } = "";
    public string ExtraPrompt { get; set; } = "";
}

public sealed class ScriptVariant
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Text { get; set; } = "";
}

public sealed class RenderConfig
{
    public string Voice { get; set; } = "Hải Đăng";
    public double VoiceSpeed { get; set; } = 1.0;

    /// <summary>Đọc bằng giọng ElevenLabs (cần API key) thay cho giọng VieNeu cài trên máy.</summary>
    public bool UseElevenLabs { get; set; }
    public string ElevenLabsVoiceId { get; set; } = "";
    public string ElevenLabsVoiceName { get; set; } = "";
    public string ElevenLabsModel { get; set; } = ElevenLabsVoices.DefaultModel;

    /// <summary>Giọng đang chọn đọc được thẻ cảm xúc [..] (ElevenLabs v3/v4); giọng khác thì bỏ thẻ trước khi đọc.</summary>
    public bool VoiceReadsAudioTags() => UseElevenLabs && ElevenLabsVoices.SupportsAudioTags(ElevenLabsModel);

    /// <summary>Tên giọng truyền cho ITtsService: giọng VieNeu, hoặc "elevenlabs:model/voiceId".</summary>
    public string TtsVoice() => UseElevenLabs
        ? ElevenLabsVoices.Encode(ElevenLabsModel, ElevenLabsVoiceId)
        : Voice;

    public int Variety { get; set; } = 50;
    public int VideoCount { get; set; } = 1;
    public VideoLayout Layout { get; set; } = VideoLayout.Fill;
    public bool SubtitlesEnabled { get; set; } = true;
    public SubtitleStyle SubtitleStyle { get; set; } = SubtitleStyle.Viral;
    public bool KenBurns { get; set; } = true;
    public TransitionMode Transition { get; set; } = TransitionMode.Random;
    public bool JumpCut { get; set; }

    /// <summary>Chữ mờ (tên người dùng) trôi ngẫu nhiên khắp video để chống người khác lấy lại video.</summary>
    public bool WatermarkEnabled { get; set; }
    public string WatermarkText { get; set; } = "";

    public bool SfxEnabled { get; set; } = true;
    public SfxMode SfxMode { get; set; } = SfxMode.All;
    public List<string> SfxSelected { get; set; } = [];

    /// <summary>0-100, 50 là mức vừa phải (nhỏ hơn giọng đọc).</summary>
    public int SfxVolume { get; set; } = 50;

    public bool StickerEnabled { get; set; } = true;
    public string StickerId { get; set; } = "mui-ten-cam";

    /// <summary>
    /// Tâm nhãn dán theo % khung 1080x1920. Mặc định ngay trên giỏ hàng TikTok:
    /// đo trên video đã đăng, ô giỏ hàng nằm ở khoảng 8-37% ngang, 88% dọc.
    /// </summary>
    public double StickerX { get; set; } = 16;
    public double StickerY { get; set; } = 79;

    /// <summary>Cạnh "trung bình" (căn bậc hai diện tích) của nhãn dán, tính bằng px trên khung 1080.</summary>
    public int StickerSize { get; set; } = 220;
    public StickerDirection StickerDirection { get; set; } = StickerDirection.Down;
    public StickerMotion StickerMotion { get; set; } = StickerMotion.Bounce;
    public StickerTiming StickerTiming { get; set; } = StickerTiming.Cta;

    /// <summary>Bản sao độc lập, dùng để công thức mới kế thừa cài đặt của công thức trước.</summary>
    public RenderConfig Clone()
    {
        var copy = (RenderConfig)MemberwiseClone();
        copy.SfxSelected = [.. SfxSelected];
        return copy;
    }
}

/// <summary>Nhãn dán (PNG nền trong suốt) có sẵn hoặc người dùng tải lên.</summary>
public sealed record Sticker(string Id, string Name, string Path, bool IsCustom);

/// <summary>
/// Một hiệu ứng âm thanh trong kho (có sẵn hoặc người dùng tải lên).
/// <see cref="HitSeconds"/>: lúc tiếng kêu rõ nhất tính từ đầu file (để căn đúng chữ/điểm cắt);
/// <see cref="DurationSeconds"/>: độ dài file.
/// </summary>
public sealed record SoundEffect(string Id, string Name, SfxCategory Category, string Path, bool IsCustom,
    double HitSeconds = 0, double DurationSeconds = 0);

public sealed record ProjectSummary(Guid Id, string Name, DateTimeOffset UpdatedAt, string? Error = null);

public sealed record DependencyStatus(string Name, string? Path)
{
    public bool IsInstalled => Path is not null;
}

public sealed record WorkProgress(double Percent, string Message);

public sealed record MediaInfo(double Duration, int Width, int Height, bool IsHdr);

public sealed record ScriptResult(IReadOnlyList<string> Scripts, decimal CostUsd);
