using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using AFIVIDEO.Core.Interfaces;
using AFIVIDEO.Core.Models;
using AFIVIDEO.Infrastructure.Storage;

namespace AFIVIDEO.Infrastructure.Publishing;

/// <summary>
/// Đăng Facebook Reels lên Trang qua Graph API (Reels Publishing API): khởi tạo phiên tải lên,
/// tải file lên rupload.facebook.com, rồi kết thúc với video_state PUBLISHED hoặc SCHEDULED.
/// Facebook tự hẹn giờ được trong khoảng 10 phút tới 29 ngày, nên bài trong khoảng đó được gửi ngay.
/// Cấu hình ở facebook.json; App Secret và token mã hóa DPAPI theo tài khoản Windows.
/// </summary>
public sealed class FacebookClient : IFacebookPages
{
    public const string Version = "v27.0";
    /// <summary>Bình luận dưới tên Trang cần cả pages_manage_engagement lẫn pages_read_user_content.</summary>
    public const string Scopes = "pages_show_list,pages_read_engagement,pages_manage_posts,pages_manage_engagement,pages_read_user_content";

    /// <summary>Facebook đòi giờ hẹn cách hiện tại hơn 10 phút; để dư 5 phút cho thời gian tải lên.</summary>
    public static readonly TimeSpan RemoteMinLead = TimeSpan.FromMinutes(15);

    /// <summary>Facebook cho hẹn tối đa 29 ngày; để dư một ngày.</summary>
    public static readonly TimeSpan RemoteMaxLead = TimeSpan.FromDays(28);

    /// <summary>Meta giới hạn 30 reel đăng qua API trong 24 giờ cho mỗi Trang.</summary>
    public const int DailyLimit = 30;

    private static readonly HttpClient Shared = new() { Timeout = TimeSpan.FromMinutes(15) };
    private static readonly JsonSerializerOptions Options = new() { WriteIndented = true };

    private readonly AppPaths _paths;
    private readonly HttpClient _http;
    private readonly Lock _lock = new();
    private string? _secret;

    public FacebookClient(AppPaths paths, HttpClient? http = null)
    {
        _paths = paths;
        _http = http ?? Shared;
        Settings = ReadSettings() ?? new FacebookSettings();
        _secret = LocalAuth.ReadProtected(SecretFile);
        Account = LocalAuth.ReadProtected(AccountFile) is { } json ? TryDeserialize<FacebookAccount>(json) : null;
    }

    internal string GraphHost { get; init; } = "https://graph.facebook.com";
    internal string UploadHost { get; init; } = "https://rupload.facebook.com";

    /// <summary>Thời gian chờ giữa các lần hỏi trạng thái xử lý video (giảm khi kiểm thử).</summary>
    internal TimeSpan PollDelay { get; init; } = TimeSpan.FromSeconds(3);

    public Func<DateTimeOffset> Clock { get; init; } = () => DateTimeOffset.Now;

    private string SettingsFile => Path.Combine(_paths.Root, "facebook.json");
    private string SecretFile => Path.Combine(_paths.Root, "facebook-secret.key");
    private string AccountFile => Path.Combine(_paths.Root, "facebook-account.key");

    public FacebookSettings Settings { get; private set; }
    public bool HasAppSecret => !string.IsNullOrEmpty(_secret);
    public bool IsConfigured => Settings.AppId.Length > 0 && HasAppSecret;
    public FacebookAccount? Account { get; private set; }

    public bool SchedulesRemotely(DateTimeOffset at, DateTimeOffset now) =>
        at - now >= RemoteMinLead && at - now <= RemoteMaxLead;

    public void SaveSettings(FacebookSettings settings, string? appSecret)
    {
        lock (_lock)
        {
            Directory.CreateDirectory(_paths.Root);
            settings.AppId = settings.AppId.Trim();
            File.WriteAllText(SettingsFile, JsonSerializer.Serialize(settings, Options));
            Settings = settings;
            if (appSecret is not null)
            {
                _secret = appSecret.Trim().Length > 0 ? appSecret.Trim() : null;
                LocalAuth.WriteProtected(SecretFile, _secret);
            }
        }
    }

    /// <summary>Graph API Explorer, mở sẵn đúng app Meta, để người dùng tạo user token rồi dán vào app.</summary>
    public string ExplorerUrl => "https://developers.facebook.com/tools/explorer/"
        + (Settings.AppId.Length > 0 ? "?app_id=" + Uri.EscapeDataString(Settings.AppId) : "");

    /// <summary>
    /// Liên kết bằng user access token tạo ở Graph API Explorer (chuỗi "EAA..."): đổi sang token dài hạn,
    /// rồi lấy token các Trang (token Trang lấy từ token dài hạn thì không hết hạn).
    /// </summary>
    public async Task<FacebookAccount> ConnectAsync(string pastedToken, CancellationToken ct)
    {
        RequireConfigured();
        var shortToken = pastedToken.Trim();
        if (shortToken.Length == 0)
            throw new UserException("Chưa dán access token.");
        if (!shortToken.StartsWith("EAA", StringComparison.Ordinal) || shortToken.Any(char.IsWhiteSpace))
            throw new UserException("Đây không phải access token của Facebook (token bắt đầu bằng EAA…, copy ở ô \"Mã truy cập\" trong Graph API Explorer).");

        // Đổi sang token dài hạn; token Trang lấy từ token dài hạn thì không hết hạn.
        var longLived = await GetAsync("oauth/access_token", new()
        {
            ["grant_type"] = "fb_exchange_token", ["client_id"] = Settings.AppId,
            ["client_secret"] = _secret!, ["fb_exchange_token"] = shortToken,
        }, null, ct).ConfigureAwait(false);
        var userToken = Str(longLived, "access_token") ?? shortToken;

        var me = await GetAsync("me", new() { ["fields"] = "name" }, userToken, ct).ConfigureAwait(false);
        var pages = new List<FacebookPage>();
        var accounts = await GetAsync("me/accounts", new() { ["fields"] = "id,name,access_token,tasks", ["limit"] = "100" }, userToken, ct).ConfigureAwait(false);
        foreach (var page in (accounts["data"] as JsonArray ?? []).OfType<JsonObject>())
        {
            var tasks = (page["tasks"] as JsonArray)?.Select(t => t?.ToString()).ToList() ?? [];
            if (Str(page, "id") is not { } id || Str(page, "access_token") is not { } token)
                continue;
            if (tasks.Count > 0 && !tasks.Contains("CREATE_CONTENT"))
                continue; // Không có quyền tạo nội dung trên Trang này.
            pages.Add(new FacebookPage { Id = id, Name = Str(page, "name") ?? id, AccessToken = token });
        }
        if (pages.Count == 0)
            throw new UserException("Tài khoản này không quản lý Trang nào có quyền đăng bài, hoặc chưa cấp quyền cho Trang khi đăng nhập. "
                + "Facebook Reels qua API chỉ đăng được lên Trang (Page), không đăng lên trang cá nhân.");

        var account = new FacebookAccount
        {
            UserName = Str(me, "name") ?? "Tài khoản Facebook",
            Pages = pages,
            SelectedPageId = Account?.SelectedPageId is { } old && pages.Any(p => p.Id == old) ? old : pages[0].Id,
        };
        SaveAccount(account);
        return account;
    }

    public void SelectPage(string pageId)
    {
        if (Account is { } account && account.Pages.Any(p => p.Id == pageId))
        {
            account.SelectedPageId = pageId;
            SaveAccount(account);
        }
    }

    public void Disconnect() => SaveAccount(null);

    public async Task<string> PublishAsync(ScheduledPost post, IProgress<string>? progress, CancellationToken ct)
    {
        RequireConfigured();
        var page = Account?.SelectedPage ?? throw new UserException("Chưa liên kết Trang Facebook.");
        if (!File.Exists(post.VideoPath))
            throw new UserException($"Không còn file video: {post.VideoPath}");
        var now = Clock();
        var schedule = SchedulesRemotely(post.ScheduledAt, now);

        // 1. Mở phiên tải lên.
        progress?.Report("Mở phiên tải lên Facebook");
        var start = await PostFormAsync($"{page.Id}/video_reels", new() { ["upload_phase"] = "start" }, page.AccessToken, ct).ConfigureAwait(false);
        var videoId = Str(start, "video_id") ?? throw new UserException("Facebook không trả về mã video khi mở phiên tải lên.");

        // 2. Tải file lên rupload.facebook.com.
        progress?.Report("Tải video lên Facebook");
        await UploadAsync(videoId, post.VideoPath, page.AccessToken, ct).ConfigureAwait(false);

        // 3. Kết thúc: đăng ngay hoặc để Facebook tự đăng đúng giờ. Lỗi mạng ở đây không rõ đã đăng chưa.
        progress?.Report(schedule ? "Hẹn giờ trên Facebook" : "Đăng reel");
        var finish = new Dictionary<string, string>
        {
            ["video_id"] = videoId,
            ["upload_phase"] = "finish",
            ["video_state"] = schedule ? "SCHEDULED" : "PUBLISHED",
            ["description"] = post.Caption,
        };
        if (schedule)
            finish["scheduled_publish_time"] = post.ScheduledAt.ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture);
        if (Settings.LabelAi)
            finish["is_ai_generated"] = "true";
        try
        {
            var done = await PostFormAsync($"{page.Id}/video_reels", finish, page.AccessToken, ct).ConfigureAwait(false);
            if (done["success"]?.GetValueKind() == JsonValueKind.False)
                throw new UserException("Facebook không nhận reel (success = false).");
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException && !ct.IsCancellationRequested)
        {
            throw new PostUncertainException("Mất kết nối lúc đăng reel, không rõ Facebook đã nhận chưa. Hãy kiểm tra trên Trang trước khi đăng lại.", ex);
        }

        // 4. Theo dõi xử lý: lỗi xử lý thì báo, quá lâu thì thôi (Facebook vẫn tiếp tục xử lý).
        progress?.Report("Facebook đang xử lý video");
        await WaitProcessedAsync(videoId, page.AccessToken, ct).ConfigureAwait(false);
        return videoId;
    }

    public bool NeedsFollowUp(ScheduledPost post) =>
        Settings.CommentLink && post.CommentId is null && !string.IsNullOrWhiteSpace(post.AffiliateLink)
        && !string.IsNullOrEmpty(post.FacebookVideoId);

    /// <summary>Bình luận link sản phẩm vào reel (cần quyền pages_manage_engagement). Trả về mã bình luận.</summary>
    public async Task<string> FollowUpAsync(ScheduledPost post, CancellationToken ct)
    {
        var page = Account?.SelectedPage ?? throw new UserException("Chưa liên kết Trang Facebook.");
        JsonNode result;
        try
        {
            result = await PostFormAsync($"{post.FacebookVideoId}/comments",
                new() { ["message"] = IFacebookPages.CommentText(post) }, page.AccessToken, ct).ConfigureAwait(false);
        }
        catch (UserException ex) when (ex.Message.Contains("(200)", StringComparison.Ordinal) || ex.Message.Contains("(10)", StringComparison.Ordinal))
        {
            // Facebook hay báo nhầm sang pages_read_user_content; nguyên nhân thật là token thiếu pages_manage_engagement.
            throw new UserException("Thiếu quyền bình luận (pages_manage_engagement và pages_read_user_content). Thêm 2 quyền này vào app Meta, "
                + "rồi tạo token mới trong Graph API Explorer (có 2 quyền này) và dán lại ở trang 📘 Đăng Facebook; sau đó bấm \"💬 Bình luận lại\" ở bài này.", ex);
        }
        return Str(result, "id") ?? throw new UserException("Facebook không trả về mã bình luận.");
    }

    public async Task DeleteVideoAsync(string videoId, CancellationToken ct)
    {
        var page = Account?.SelectedPage ?? throw new UserException("Chưa liên kết Trang Facebook.");
        using var request = new HttpRequestMessage(HttpMethod.Delete, Url(videoId, Signed(new(), page.AccessToken)));
        await SendAsync(request, ct).ConfigureAwait(false);
    }

    private async Task UploadAsync(string videoId, string file, string token, CancellationToken ct)
    {
        var size = new FileInfo(file).Length;
        await using var stream = File.OpenRead(file);
        using var request = new HttpRequestMessage(HttpMethod.Post, $"{UploadHost}/video-upload/{Version}/{videoId}")
        {
            Content = new StreamContent(stream),
        };
        request.Headers.TryAddWithoutValidation("Authorization", "OAuth " + token);
        request.Headers.TryAddWithoutValidation("offset", "0");
        request.Headers.TryAddWithoutValidation("file_size", size.ToString(CultureInfo.InvariantCulture));
        request.Content.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
        var result = await SendAsync(request, ct).ConfigureAwait(false);
        if (result["success"]?.GetValueKind() == JsonValueKind.False)
            throw new UserException("Facebook không nhận file video.");
    }

    private async Task WaitProcessedAsync(string videoId, string token, CancellationToken ct)
    {
        for (var i = 0; i < 60; i++)
        {
            var data = await GetAsync(videoId, new() { ["fields"] = "status" }, token, ct).ConfigureAwait(false);
            var status = data["status"];
            var video = Str(status, "video_status") ?? "";
            var processing = status?["processing_phase"];
            var publishing = status?["publishing_phase"];
            if (video is "error" or "upload_failed" or "expired" || Str(processing, "status") == "error" || Str(publishing, "status") == "error")
            {
                var why = Str(processing?["error"], "message") ?? Str(publishing?["error"], "message") ?? video;
                throw new UserException("Facebook xử lý video bị lỗi: " + why);
            }
            if (video == "ready" || Str(publishing, "publish_status") is "published" or "scheduled")
                return;
            await Task.Delay(PollDelay, ct).ConfigureAwait(false);
        }
    }

    // ---------- Gọi Graph API ----------

    private Task<JsonNode> GetAsync(string path, Dictionary<string, string> query, string? token, CancellationToken ct)
    {
        var request = new HttpRequestMessage(HttpMethod.Get, Url(path, token is null ? query : Signed(query, token)));
        return SendDisposingAsync(request, ct);
    }

    private Task<JsonNode> PostFormAsync(string path, Dictionary<string, string> form, string token, CancellationToken ct)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, $"{GraphHost}/{Version}/{path}")
        {
            Content = new FormUrlEncodedContent(Signed(form, token)),
        };
        return SendDisposingAsync(request, ct);
    }

    private async Task<JsonNode> SendDisposingAsync(HttpRequestMessage request, CancellationToken ct)
    {
        using (request)
            return await SendAsync(request, ct).ConfigureAwait(false);
    }

    /// <summary>Thêm access token và appsecret_proof (chữ ký bằng App Secret, Meta khuyên dùng cho app chạy trên máy).</summary>
    private Dictionary<string, string> Signed(Dictionary<string, string> values, string token)
    {
        var result = new Dictionary<string, string>(values) { ["access_token"] = token };
        if (_secret is not null)
            result["appsecret_proof"] = Convert.ToHexStringLower(HMACSHA256.HashData(Encoding.UTF8.GetBytes(_secret), Encoding.UTF8.GetBytes(token)));
        return result;
    }

    private string Url(string path, Dictionary<string, string> query) =>
        $"{GraphHost}/{Version}/{path}?" + string.Join("&", query.Select(p => $"{Uri.EscapeDataString(p.Key)}={Uri.EscapeDataString(p.Value)}"));

    private async Task<JsonNode> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        using var response = await _http.SendAsync(request, ct).ConfigureAwait(false);
        return Unwrap(await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false), response.StatusCode);
    }

    /// <summary>Lỗi Graph API có dạng { "error": { message, code, error_subcode, error_user_msg } }.</summary>
    internal static JsonNode Unwrap(string text, HttpStatusCode status)
    {
        JsonNode? root;
        try { root = JsonNode.Parse(text); }
        catch (JsonException) { root = null; }
        if (root?["error"] is JsonObject error)
        {
            var code = error["code"]?.GetValueKind() == JsonValueKind.Number ? error["code"]!.GetValue<int>() : 0;
            var message = Str(error, "error_user_msg") ?? Str(error, "message") ?? status.ToString();
            throw code switch
            {
                190 => new UserException("Liên kết Facebook đã hết hạn hoặc bị thu hồi (đổi mật khẩu, gỡ app...). Tạo token mới trong Graph API Explorer và dán lại ở trang 📘 Đăng Facebook."),
                10 or (>= 200 and < 300) => new UserException(
                    $"Facebook từ chối quyền ({code}): {message}. Kiểm tra app Meta đã có quyền {Scopes} và bạn là quản trị viên của app và Trang."),
                4 or 17 or 32 or 613 or 368 => new UserException($"Facebook đang giới hạn số lần đăng ({code}): {message}. Hãy giãn lịch ra và thử lại sau."),
                _ => new UserException($"Facebook báo lỗi {code}: {message}"),
            };
        }
        if (root is null || (int)status >= 400)
            throw new HttpRequestException($"Facebook trả về phản hồi không đọc được (HTTP {(int)status}).");
        return root;
    }

    // ---------- Tiện ích ----------

    private void RequireConfigured()
    {
        if (!IsConfigured)
            throw new UserException("Chưa cấu hình Facebook. Vào ⚙ Cài đặt, nhập App ID và App Secret của app Meta.");
    }

    private void SaveAccount(FacebookAccount? account)
    {
        lock (_lock)
        {
            Account = account;
            LocalAuth.WriteProtected(AccountFile, account is null ? null : JsonSerializer.Serialize(account));
        }
    }

    internal static string? Str(JsonNode? node, string name) =>
        node is JsonObject obj && obj[name] is JsonValue value && value.ToString() is { Length: > 0 } text ? text : null;

    private FacebookSettings? ReadSettings()
    {
        try { return File.Exists(SettingsFile) ? TryDeserialize<FacebookSettings>(File.ReadAllText(SettingsFile)) : null; }
        catch (IOException) { return null; }
    }

    private static T? TryDeserialize<T>(string json) where T : class
    {
        try { return JsonSerializer.Deserialize<T>(json); }
        catch (JsonException) { return null; }
    }
}
