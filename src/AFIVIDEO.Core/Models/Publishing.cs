namespace AFIVIDEO.Core.Models;

/// <summary>Scheduled: video đã gửi lên nền tảng và được nền tảng tự đăng đúng giờ (Facebook hẹn giờ).</summary>
public enum PostStatus { Waiting, Posting, Posted, Failed, Canceled, Scheduled }

/// <summary>Một bài đăng đã lên lịch (TikTok: gắn sản phẩm trong giỏ; Facebook: kèm link affiliate).</summary>
public sealed class ScheduledPost
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string VideoPath { get; set; } = "";
    public Guid ProjectId { get; set; }
    public string ProjectName { get; set; } = "";
    public string Caption { get; set; } = "";
    public string? ProductId { get; set; }
    public string? ProductTitle { get; set; }

    /// <summary>TikTok: tên sản phẩm hiện trên nút giỏ hàng dưới video (tối đa 29 ký tự); trống thì rút gọn từ ProductTitle.</summary>
    public string? AnchorTitle { get; set; }

    /// <summary>TikTok: chữ trên nhãn ảnh bìa; trống thì không làm ảnh bìa (TikTok tự lấy khung hình).</summary>
    public string? CoverLabel { get; set; }
    public DateTimeOffset ScheduledAt { get; set; }
    public PostStatus Status { get; set; } = PostStatus.Waiting;
    public string? Error { get; set; }
    public int Attempts { get; set; }
    public DateTimeOffset? PostedAt { get; set; }
    public string? TikTokVideoId { get; set; }

    /// <summary>Facebook: link affiliate (Shopee...) đưa vào mô tả reel để Facebook nhận diện sản phẩm.</summary>
    public string? AffiliateLink { get; set; }

    /// <summary>Facebook: mã video reel, dùng để kiểm tra hoặc hủy lịch đã hẹn trên Facebook.</summary>
    public string? FacebookVideoId { get; set; }

    /// <summary>Đăng ở chế độ chạy thử: không gửi gì lên TikTok.</summary>
    public bool DryRun { get; set; }

    /// <summary>Facebook: mã bình luận chứa link sản phẩm (null = chưa bình luận).</summary>
    public string? CommentId { get; set; }

    /// <summary>Số lần đã thử bình luận link; lần thử tiếp theo không sớm hơn <see cref="NextFollowUpAt"/>.</summary>
    public int FollowUpAttempts { get; set; }
    public DateTimeOffset? NextFollowUpAt { get; set; }
}

/// <summary>Sản phẩm trong giỏ hàng (showcase) của tài khoản creator.</summary>
public sealed record ShowcaseProduct(string Id, string Title, string? Price = null, string? ImageUrl = null);

/// <summary>Cấu hình kết nối TikTok Shop (App Secret lưu riêng, đã mã hóa).</summary>
public sealed class TikTokSettings
{
    public string AppKey { get; set; } = "";

    /// <summary>Link ủy quyền lấy ở trang app trên TikTok Shop Partner Center.</summary>
    public string AuthorizeUrl { get; set; } = "";

    /// <summary>Cổng nhận mã ủy quyền: redirect URL trên Partner Center là http://localhost:{port}/callback.</summary>
    public int CallbackPort { get; set; } = 53682;

    /// <summary>Tự làm ảnh bìa có nhãn tên sản phẩm khi đăng.</summary>
    public bool UseCover { get; set; } = true;

}

/// <summary>Tài khoản TikTok đã liên kết, lưu mã hóa.</summary>
public sealed class TikTokAccount
{
    public string OpenId { get; set; } = "";
    public string Name { get; set; } = "";
    public string AccessToken { get; set; } = "";
    public DateTimeOffset AccessExpiresAt { get; set; }
    public string RefreshToken { get; set; } = "";
    public DateTimeOffset RefreshExpiresAt { get; set; }
}

/// <summary>Cấu hình app Meta (Facebook) để đăng Reels lên Trang. App Secret lưu riêng, đã mã hóa.</summary>
public sealed class FacebookSettings
{
    public string AppId { get; set; } = "";

    /// <summary>Đánh dấu reel có dùng AI (giọng đọc, kịch bản AI) theo yêu cầu minh bạch của Meta.</summary>
    public bool LabelAi { get; set; } = true;

    /// <summary>Tự bình luận link sản phẩm vào reel ngay sau khi reel được đăng.</summary>
    public bool CommentLink { get; set; } = true;
}

/// <summary>Một Trang Facebook người dùng quản lý, kèm token của Trang.</summary>
public sealed class FacebookPage
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string AccessToken { get; set; } = "";
}

/// <summary>Tài khoản Facebook đã liên kết (lưu mã hóa) và Trang được chọn để đăng.</summary>
public sealed class FacebookAccount
{
    public string UserName { get; set; } = "";
    public List<FacebookPage> Pages { get; set; } = [];
    public string? SelectedPageId { get; set; }
    [System.Text.Json.Serialization.JsonIgnore]
    public FacebookPage? SelectedPage => Pages.FirstOrDefault(p => p.Id == SelectedPageId) ?? Pages.FirstOrDefault();
}

/// <summary>Ghi kèm mỗi video đã dựng (file .json cạnh .mp4) để biết video quảng cáo sản phẩm nào.</summary>
public sealed record RenderInfo(Guid ProjectId, string ProjectName, string ProductName, Guid ScriptId, string ScriptText);

/// <summary>Video đã dựng tìm thấy khi quét, sẵn sàng để lên lịch đăng.</summary>
public sealed record VideoCandidate(string Path, Guid ProjectId, string ProjectName, string ProductName,
    string ScriptText, DateTime CreatedAt, string AffiliateLink = "", string PostText = "", string Hashtags = "");
