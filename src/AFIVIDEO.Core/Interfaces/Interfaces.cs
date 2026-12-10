using AFIVIDEO.Core.Models;

namespace AFIVIDEO.Core.Interfaces;

public interface IProjectRepository
{
    Task<IReadOnlyList<ProjectSummary>> ListAsync(CancellationToken ct = default);
    Task<Project> LoadAsync(Guid id, CancellationToken ct = default);
    Task SaveAsync(Project project, CancellationToken ct = default);
}

public interface IBootstrapService
{
    Task<IReadOnlyList<DependencyStatus>> CheckAsync(CancellationToken ct = default);
    Task InstallAsync(IProgress<WorkProgress> progress, CancellationToken ct);
}

public interface IMediaService
{
    Task<MediaInfo> ProbeAsync(string path, CancellationToken ct);

    /// <summary>Trả về đường dẫn ảnh xem trước (có cache).</summary>
    Task<string> ThumbnailAsync(string path, double atSeconds, bool isHdr, CancellationToken ct);

    /// <summary>Tách clip thành các cảnh ngắn, không tạo file video mới.</summary>
    Task<IReadOnlyList<MediaClip>> SplitScenesAsync(MediaClip clip, CancellationToken ct);
}

public interface ITtsService
{
    /// <summary>Sinh giọng đọc ra file WAV (có cache) và trả về đường dẫn.</summary>
    Task<string> SynthesizeAsync(string text, string voice, CancellationToken ct);
}

/// <summary>Tài khoản ElevenLabs: API key (mã hóa trên máy) và danh sách giọng.</summary>
public interface IElevenLabs
{
    bool HasKey { get; }

    /// <param name="key">Chuỗi rỗng hoặc null = xóa key.</param>
    void SaveKey(string? key);

    Task<IReadOnlyList<ElevenLabsVoice>> ListVoicesAsync(CancellationToken ct);
}

public interface IScriptService
{
    Task<ScriptResult> GenerateAsync(Project project, IProgress<WorkProgress> progress, CancellationToken ct);
}

/// <summary>Chọn AI viết kịch bản (Claude hoặc Gemini) và giữ API key của từng AI; lựa chọn được nhớ giữa các lần mở app.</summary>
public interface IScriptAi : IScriptService
{
    AiProvider Provider { get; set; }
    bool HasKey(AiProvider provider);
    void SaveKey(AiProvider provider, string? key);
}

public interface IVideoComposer
{
    /// <summary>Dựng video thứ <paramref name="index"/> từ một kịch bản, trả về đường dẫn MP4.</summary>
    Task<string> ComposeAsync(Project project, ScriptVariant script, int index,
        IProgress<WorkProgress> progress, CancellationToken ct);
}

public interface ISoundLibrary
{
    Task<IReadOnlyList<SoundEffect>> ListAsync(CancellationToken ct = default);

    /// <summary>Chuẩn hóa file âm thanh của người dùng rồi thêm vào kho.</summary>
    Task<SoundEffect> ImportAsync(string file, SfxCategory category, CancellationToken ct = default);

    Task DeleteAsync(string id, CancellationToken ct = default);
}

public interface IStickerLibrary
{
    Task<IReadOnlyList<Sticker>> ListAsync(CancellationToken ct = default);

    /// <summary>Chuyển ảnh của người dùng thành PNG nền trong suốt rồi thêm vào kho.</summary>
    Task<Sticker> ImportAsync(string file, CancellationToken ct = default);

    Task DeleteAsync(string id, CancellationToken ct = default);
}

/// <summary>Một nơi đăng video (TikTok, Facebook) mà bộ lên lịch dùng chung.</summary>
public interface IPostPublisher
{
    /// <summary>Tên hiển thị: "TikTok", "Facebook".</summary>
    string Platform { get; }

    bool DryRun { get; }

    /// <summary>
    /// true nếu bài hẹn lúc <paramref name="at"/> có thể gửi ngay để nền tảng tự đăng đúng giờ
    /// (khi đó app không cần mở lúc đến giờ).
    /// </summary>
    bool SchedulesRemotely(DateTimeOffset at, DateTimeOffset now) => false;

    /// <summary>Tải video lên và đăng (hoặc hẹn giờ trên nền tảng); trả về mã video trên nền tảng.</summary>
    Task<string> PublishAsync(ScheduledPost post, IProgress<string>? progress, CancellationToken ct);

    /// <summary>Bài đã lên nhưng còn việc phải làm sau khi đăng (Facebook: bình luận link sản phẩm).</summary>
    bool NeedsFollowUp(ScheduledPost post) => false;

    /// <summary>Làm việc sau khi đăng; trả về mã kết quả (mã bình luận).</summary>
    Task<string> FollowUpAsync(ScheduledPost post, CancellationToken ct) => Task.FromResult("");
}

/// <summary>Kết nối TikTok Shop (API cho creator affiliate): liên kết tài khoản, đọc giỏ hàng, đăng video gắn sản phẩm.</summary>
public interface ITikTokShop : IPostPublisher
{
    string IPostPublisher.Platform => "TikTok";
    bool IPostPublisher.DryRun => false; // TikTok luôn đăng thật (đã bỏ chế độ chạy thử)

    TikTokSettings Settings { get; }
    bool HasAppSecret { get; }

    /// <summary>Đã nhập đủ App Key, App Secret và link ủy quyền.</summary>
    bool IsConfigured { get; }

    TikTokAccount? Account { get; }

    /// <param name="appSecret">null = giữ secret cũ; chuỗi rỗng = xóa.</param>
    void SaveSettings(TikTokSettings settings, string? appSecret);

    string BuildAuthorizeUrl(string state);

    /// <summary>Chờ TikTok chuyển hướng về localhost sau khi người dùng đồng ý; trả về mã ủy quyền.</summary>
    Task<string> WaitForCallbackAsync(string state, CancellationToken ct);

    /// <summary>Đổi mã ủy quyền (hoặc cả URL chứa mã) lấy token và lưu tài khoản.</summary>
    Task<TikTokAccount> ConnectAsync(string codeOrUrl, CancellationToken ct);

    void Disconnect();

    Task<IReadOnlyList<ShowcaseProduct>> ListShowcaseAsync(CancellationToken ct);
}

/// <summary>Đăng Facebook Reels lên Trang qua Graph API: liên kết tài khoản, chọn Trang, đăng hoặc hẹn giờ.</summary>
public interface IFacebookPages : IPostPublisher
{
    string IPostPublisher.Platform => "Facebook";
    bool IPostPublisher.DryRun => false; // Facebook luôn đăng thật

    FacebookSettings Settings { get; }
    bool HasAppSecret { get; }

    /// <summary>Đã nhập App ID và App Secret.</summary>
    bool IsConfigured { get; }

    FacebookAccount? Account { get; }

    /// <param name="appSecret">null = giữ secret cũ; chuỗi rỗng = xóa.</param>
    void SaveSettings(FacebookSettings settings, string? appSecret);

    /// <summary>Địa chỉ Graph API Explorer (mở sẵn app Meta) để tạo token.</summary>
    string ExplorerUrl { get; }

    /// <summary>Liên kết bằng user access token dán từ Graph API Explorer; lưu token các Trang (không hết hạn).</summary>
    Task<FacebookAccount> ConnectAsync(string token, CancellationToken ct);

    void SelectPage(string pageId);

    void Disconnect();

    /// <summary>Xóa reel đã hẹn giờ trên Facebook (hủy lịch).</summary>
    Task DeleteVideoAsync(string videoId, CancellationToken ct);

    /// <summary>Nội dung bình luận link sản phẩm cho bài đăng.</summary>
    static string CommentText(ScheduledPost post) =>
        $"🛒 Link mua {(post.ProductTitle is { Length: > 0 } name ? name : "sản phẩm")} ở đây nhé 👉 {post.AffiliateLink}";
}

/// <summary>Danh sách bài đã lên lịch, lưu trên máy.</summary>
public interface IPublishQueue
{
    event Action? Changed;

    Task<List<ScheduledPost>> LoadAsync(CancellationToken ct = default);

    /// <summary>Sửa danh sách trong khóa; hàm <paramref name="change"/> trả về true nếu có thay đổi cần lưu.</summary>
    Task UpdateAsync(Func<List<ScheduledPost>, bool> change, CancellationToken ct = default);
}

/// <summary>Tìm các video đã dựng trong mọi dự án.</summary>
public interface IVideoScanner
{
    Task<IReadOnlyList<VideoCandidate>> ScanAsync(CancellationToken ct);
}

public interface ISecretStore
{
    string? Read();
    void Write(string? value);
}

/// <summary>Lỗi có thông báo dành cho người dùng.</summary>
public sealed class UserException(string message, Exception? inner = null) : Exception(message, inner);

/// <summary>Lỗi xảy ra ở bước đăng cuối: không chắc TikTok đã nhận bài hay chưa, nên không được tự đăng lại.</summary>
public sealed class PostUncertainException(string message, Exception? inner = null) : Exception(message, inner);
