using System.Globalization;
using System.IO;
using AFIVIDEO.Core.Models;
using CommunityToolkit.Mvvm.ComponentModel;

namespace AFIVIDEO.Wpf.ViewModels;

/// <summary>Một video đã dựng, chờ chọn để lên lịch.</summary>
public sealed partial class VideoRow(VideoCandidate video) : ObservableObject
{
    public VideoCandidate Video { get; } = video;
    public string FileName => Path.GetFileName(Video.Path);
    public string Subtitle => $"{Video.ProjectName} · {Video.CreatedAt:dd/MM HH:mm}";

    [ObservableProperty] private bool _isSelected;
    [ObservableProperty] private string _caption = "";
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Preview))]
    private string? _thumbnail;

    /// <summary>TikTok: chữ trên nhãn ảnh bìa (tối đa 30 ký tự); trống thì dùng bìa mặc định.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CoverCount))]
    private string _coverLabel = "";

    public string CoverCount => $"{CoverLabel.Length}/{AFIVIDEO.Infrastructure.Media.CoverMaker.MaxLabel}";

    /// <summary>Ảnh bìa có nhãn đã dựng để xem trước.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Preview))]
    private string? _coverPreview;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Preview))]
    private bool _showCover;

    /// <summary>Ảnh hiện ở ô xem trước: bìa có nhãn nếu đang bật, không thì khung hình thường.</summary>
    public string? Preview => ShowCover && CoverPreview is not null ? CoverPreview : Thumbnail;
    [ObservableProperty] private string _matchText = "";

    /// <summary>Đã có trong lịch (đang chờ, đang đăng hoặc đã đăng).</summary>
    [ObservableProperty] private string _queueText = "";

    [ObservableProperty] private ShowcaseProduct? _product;

    /// <summary>TikTok: tên sản phẩm hiện trên nút giỏ hàng dưới video (tối đa 29 ký tự).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(AnchorCount))]
    private string _anchorTitle = "";

    public string AnchorCount => $"{AnchorTitle.Length}/{AFIVIDEO.Core.Publishing.ProductAnchor.Max}";

    /// <summary>Facebook: link affiliate đưa vào mô tả reel (mặc định lấy từ bước 1 của dự án).</summary>
    [ObservableProperty] private string _affiliateLink = "";
    /// <summary>Người dùng tự chọn sản phẩm thì lần khớp tự động sau không ghi đè.</summary>
    public bool ManualProduct { get; set; }

    public bool IsQueued => QueueText.Length > 0;

    partial void OnQueueTextChanged(string value) => OnPropertyChanged(nameof(IsQueued));
}

/// <summary>Một dòng trong lịch đăng (TikTok hoặc Facebook).</summary>
public sealed class PostRow(ScheduledPost post, bool facebook = false)
{
    public ScheduledPost Post { get; } = post;
    public string When => Post.ScheduledAt.ToLocalTime().ToString("ddd dd/MM HH:mm", CultureInfo.GetCultureInfo("vi-VN"));
    public string FileName => Path.GetFileName(Post.VideoPath);
    public string ProductText => facebook
        ? Post.AffiliateLink is { Length: > 0 } link
            ? "🔗 " + link + (Post.CommentId is { Length: > 0 } ? "  ·  💬 đã bình luận link" : "")
            : "⚠ Không có link affiliate"
        : Post.ProductTitle is { Length: > 0 } t
            ? "🛒 " + t + (Post.AnchorTitle is { Length: > 0 } a ? $"  ·  🏷 \"{a}\"" : "")
            : "⚠ Chưa gắn sản phẩm";
    public string? Error => Post.Error;
    public bool HasError => !string.IsNullOrEmpty(Post.Error);
    public bool CanCancel => Post.Status is PostStatus.Waiting or PostStatus.Scheduled;
    public bool CanPostNow => Post.Status == PostStatus.Waiting;

    /// <summary>Facebook: reel đã lên nhưng chưa bình luận được link (đã hết lượt tự thử).</summary>
    public bool CanRetryComment => facebook && Post.Status == PostStatus.Posted && !Post.DryRun && Post.CommentId is null
        && !string.IsNullOrEmpty(Post.AffiliateLink) && !string.IsNullOrEmpty(Post.FacebookVideoId);
    public bool CanRetry => Post.Status is PostStatus.Failed or PostStatus.Canceled;

    public string StatusText => Post.Status switch
    {
        PostStatus.Waiting => "⏳ Chờ đăng",
        PostStatus.Posting => "📤 Đang đăng",
        PostStatus.Posted => Post.DryRun ? "🧪 Đã chạy thử" : "✅ Đã đăng",
        PostStatus.Scheduled => Post.DryRun ? "🧪 Đã hẹn (chạy thử)" : "📅 Facebook sẽ tự đăng",
        PostStatus.Failed => "❌ Lỗi",
        _ => "⛔ Đã hủy",
    };

    public string StatusColor => Post.Status switch
    {
        PostStatus.Posted => "#34D399",
        PostStatus.Failed => "#F87171",
        PostStatus.Posting => "#FDBA74",
        PostStatus.Scheduled => "#60A5FA",
        PostStatus.Canceled => "#8A8A93",
        _ => "#E4E4E7",
    };
}

