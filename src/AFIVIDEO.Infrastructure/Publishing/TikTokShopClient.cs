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
/// Kết nối TikTok Shop cho creator affiliate. Cấu hình lưu ở tiktok.json; App Secret và token tài khoản
/// mã hóa theo tài khoản Windows (DPAPI), không bao giờ ghi ra dạng chữ thường.
/// </summary>
public sealed class TikTokShopClient : ITikTokShop
{
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromMinutes(10) };
    private static readonly JsonSerializerOptions Options = new() { WriteIndented = true };

    private readonly AppPaths _paths;
    private readonly HttpClient _http;
    private readonly SemaphoreSlim _tokenGate = new(1, 1);
    private readonly Lock _lock = new();
    private string? _secret;

    public TikTokShopClient(AppPaths paths, HttpClient? http = null)
    {
        _paths = paths;
        _http = http ?? Http;
        Settings = ReadJson<TikTokSettings>(SettingsFile) ?? new TikTokSettings();
        _secret = ReadProtected(SecretFile);
        Account = ReadProtected(AccountFile) is { } json ? TryDeserialize<TikTokAccount>(json) : null;
    }

    private string SettingsFile => Path.Combine(_paths.Root, "tiktok.json");
    private string SecretFile => Path.Combine(_paths.Root, "tiktok-secret.key");
    private string AccountFile => Path.Combine(_paths.Root, "tiktok-account.key");

    public TikTokSettings Settings { get; private set; }
    public bool HasAppSecret => !string.IsNullOrEmpty(_secret);
    public bool IsConfigured => Settings.AppKey.Length > 0 && HasAppSecret && Settings.AuthorizeUrl.Length > 0;
    public TikTokAccount? Account { get; private set; }

    public void SaveSettings(TikTokSettings settings, string? appSecret)
    {
        lock (_lock)
        {
            Directory.CreateDirectory(_paths.Root);
            settings.AppKey = settings.AppKey.Trim();
            settings.AuthorizeUrl = settings.AuthorizeUrl.Trim();
            File.WriteAllText(SettingsFile, JsonSerializer.Serialize(settings, Options));
            Settings = settings;
            if (appSecret is not null)
            {
                _secret = appSecret.Trim().Length > 0 ? appSecret.Trim() : null;
                WriteProtected(SecretFile, _secret);
            }
        }
    }

    public string BuildAuthorizeUrl(string state)
    {
        if (!IsConfigured)
            throw new UserException("Chưa cấu hình TikTok Shop. Vào ⚙ Cài đặt, nhập App Key, App Secret và link ủy quyền.");
        var url = Settings.AuthorizeUrl;
        return url + (url.Contains('?') ? "&" : "?") + "state=" + Uri.EscapeDataString(state);
    }

    public Task<string> WaitForCallbackAsync(string state, CancellationToken ct) =>
        LocalAuth.WaitForCodeAsync(Settings.CallbackPort, state, "TikTok", ct);

    public async Task<TikTokAccount> ConnectAsync(string codeOrUrl, CancellationToken ct)
    {
        if (!IsConfigured)
            throw new UserException("Chưa cấu hình TikTok Shop. Vào ⚙ Cài đặt, nhập App Key, App Secret và link ủy quyền.");
        var code = ExtractCode(codeOrUrl);
        if (code.Length == 0)
            throw new UserException("Chưa có mã ủy quyền.");
        var data = await TokenAsync(TikTokShopApi.TokenGet, new()
        {
            ["app_key"] = Settings.AppKey, ["app_secret"] = _secret!, ["auth_code"] = code, ["grant_type"] = "authorized_code",
        }, ct).ConfigureAwait(false);
        var account = ToAccount(data, previous: null);
        SaveAccount(account);
        return account;
    }

    public void Disconnect() => SaveAccount(null);

    public async Task<IReadOnlyList<ShowcaseProduct>> ListShowcaseAsync(CancellationToken ct)
    {
        var result = new List<ShowcaseProduct>();
        string? pageToken = null;
        for (var page = 0; page < 20; page++)
        {
            var query = new Dictionary<string, string> { ["page_size"] = "20" };
            if (pageToken is not null)
                query["page_token"] = pageToken;
            var data = await CallAsync(HttpMethod.Get, TikTokShopApi.ShowcaseProducts, query, null, null, ct).ConfigureAwait(false);
            var items = FindArray(data, "products", "showcase_products", "items") ?? [];
            foreach (var item in items.OfType<JsonObject>())
            {
                var id = Str(item, "product_id", "id");
                var title = Str(item, "title", "product_name", "name");
                if (id is null || title is null)
                    continue;
                result.Add(new ShowcaseProduct(id, title, PriceOf(item), Str(item, "main_image_url", "image_url", "cover_url")));
            }
            pageToken = Str(data, "next_page_token", "page_token");
            if (string.IsNullOrEmpty(pageToken) || items.Count == 0)
                break;
        }
        return result;
    }

    public async Task<string> PublishAsync(ScheduledPost post, IProgress<string>? progress, CancellationToken ct)
    {
        if (string.IsNullOrEmpty(post.ProductId))
            throw new UserException("Bài đăng chưa chọn sản phẩm trong giỏ hàng.");
        if (!File.Exists(post.VideoPath))
            throw new UserException($"Không còn file video: {post.VideoPath}");

        // 1. Tải file video lên.
        progress?.Report("Tải video lên TikTok");
        JsonNode upload;
        await using (var stream = File.OpenRead(post.VideoPath))
        {
            using var form = new MultipartFormDataContent();
            var file = new StreamContent(stream);
            file.Headers.ContentType = new MediaTypeHeaderValue("video/mp4");
            form.Add(file, TikTokShopApi.UploadField, Path.GetFileName(post.VideoPath));
            upload = await CallAsync(HttpMethod.Post, TikTokShopApi.UploadVideo, null, null, form, ct).ConfigureAwait(false);
        }
        var videoFileId = Str(upload, "video_file_id", "file_id", "video_id", "id")
            ?? throw new UserException("TikTok không trả về mã file video sau khi tải lên.");

        // 2. Kiểm tra trước: video và sản phẩm có hợp lệ để gắn giỏ hàng không.
        progress?.Report("TikTok đang kiểm tra video");
        var task = await CallAsync(HttpMethod.Post, TikTokShopApi.PrecheckCreate, null,
            new JsonObject { ["video_file_id"] = videoFileId, ["product_id"] = post.ProductId }, null, ct).ConfigureAwait(false);
        var taskId = Str(task, "task_id", "precheck_task_id", "id");
        if (taskId is not null)
            await WaitPrecheckAsync(taskId, ct).ConfigureAwait(false);

        // 3. Đăng bài kèm sản phẩm. Lỗi mạng ở bước này không rõ đã đăng hay chưa, nên không tự thử lại.
        progress?.Report("Đăng bài");
        var title = post.ProductTitle ?? "";
        var body = new JsonObject
        {
            ["video_info"] = new JsonObject { ["video_file_id"] = videoFileId, ["caption"] = post.Caption },
            ["product_link_info"] = new JsonObject
            {
                ["product_id"] = post.ProductId,
                ["title"] = (title.Length > TikTokShopApi.AnchorTitleMax ? title[..TikTokShopApi.AnchorTitleMax] : title).TrimEnd(),
            },
        };
        try
        {
            var posted = await CallAsync(HttpMethod.Post, TikTokShopApi.PostVideo, null, body, null, ct).ConfigureAwait(false);
            return Str(posted, "video_id", "item_id", "id") ?? "";
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException && !ct.IsCancellationRequested)
        {
            throw new PostUncertainException("Mất kết nối lúc đăng bài, không rõ TikTok đã nhận chưa. Hãy kiểm tra trên TikTok trước khi đăng lại.", ex);
        }
    }

    private async Task WaitPrecheckAsync(string taskId, CancellationToken ct)
    {
        for (var i = 0; i < 60; i++)
        {
            var data = await CallAsync(HttpMethod.Get, TikTokShopApi.PrecheckResult, new() { ["task_id"] = taskId }, null, null, ct).ConfigureAwait(false);
            var status = (Str(data, "status", "precheck_status", "result") ?? "").ToUpperInvariant();
            if (status.Contains("FAIL") || status.Contains("REJECT"))
                throw new UserException("TikTok không cho gắn sản phẩm vào video này: " + (Str(data, "fail_reason", "reason", "message") ?? status));
            if (status.Contains("SUCCESS") || status.Contains("PASS") || status is "DONE" or "COMPLETED")
                return;
            await Task.Delay(TimeSpan.FromSeconds(3), ct).ConfigureAwait(false);
        }
        throw new UserException("TikTok kiểm tra video quá lâu, sẽ thử lại sau.");
    }

    // ---------- Gọi API ----------

    private async Task<JsonNode> CallAsync(HttpMethod method, string path, Dictionary<string, string>? query, JsonNode? body,
        HttpContent? multipart, CancellationToken ct)
    {
        var account = await EnsureTokenAsync(ct).ConfigureAwait(false);
        var q = new Dictionary<string, string>(query ?? [])
        {
            ["app_key"] = Settings.AppKey,
            ["timestamp"] = DateTimeOffset.UtcNow.ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture),
        };
        var json = body?.ToJsonString();
        q["sign"] = TikTokShopApi.Sign(path, q, multipart is null ? json : null, _secret!);
        using var request = new HttpRequestMessage(method, TikTokShopApi.Host + path + "?" + Query(q));
        request.Headers.Add("x-tts-access-token", account.AccessToken);
        request.Content = multipart ?? (json is null ? null : new StringContent(json, Encoding.UTF8, "application/json"));
        using var response = await _http.SendAsync(request, ct).ConfigureAwait(false);
        return Unwrap(await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false), response.StatusCode);
    }

    private async Task<JsonNode> TokenAsync(string path, Dictionary<string, string> query, CancellationToken ct)
    {
        using var response = await _http.GetAsync(TikTokShopApi.AuthHost + path + "?" + Query(query), ct).ConfigureAwait(false);
        return Unwrap(await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false), response.StatusCode);
    }

    /// <summary>Phản hồi TikTok Shop có dạng { code, message, data }; code khác 0 là lỗi.</summary>
    internal static JsonNode Unwrap(string text, HttpStatusCode status)
    {
        JsonNode? root;
        try { root = JsonNode.Parse(text); }
        catch (JsonException) { root = null; }
        if (root is not JsonObject obj)
            throw new HttpRequestException($"TikTok trả về phản hồi không đọc được (HTTP {(int)status}).");
        var code = obj["code"]?.GetValueKind() == JsonValueKind.Number ? obj["code"]!.GetValue<long>() : 0;
        if (code != 0 || (int)status >= 400)
            throw new UserException($"TikTok báo lỗi {code}: {obj["message"]?.ToString() ?? status.ToString()}");
        return obj["data"] ?? new JsonObject();
    }

    private async Task<TikTokAccount> EnsureTokenAsync(CancellationToken ct)
    {
        if (!IsConfigured)
            throw new UserException("Chưa cấu hình TikTok Shop. Vào ⚙ Cài đặt, nhập App Key, App Secret và link ủy quyền.");
        await _tokenGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var account = Account ?? throw new UserException("Chưa liên kết tài khoản TikTok.");
            if (account.AccessExpiresAt > DateTimeOffset.UtcNow.AddMinutes(10))
                return account;
            if (account.RefreshExpiresAt <= DateTimeOffset.UtcNow)
                throw new UserException("Liên kết TikTok đã hết hạn. Hãy bấm Liên kết lại.");
            var data = await TokenAsync(TikTokShopApi.TokenRefresh, new()
            {
                ["app_key"] = Settings.AppKey, ["app_secret"] = _secret!, ["refresh_token"] = account.RefreshToken, ["grant_type"] = "refresh_token",
            }, ct).ConfigureAwait(false);
            var renewed = ToAccount(data, account);
            SaveAccount(renewed);
            return renewed;
        }
        finally { _tokenGate.Release(); }
    }

    private static TikTokAccount ToAccount(JsonNode data, TikTokAccount? previous) => new()
    {
        AccessToken = Str(data, "access_token") ?? throw new UserException("TikTok không trả về access token."),
        AccessExpiresAt = Expiry(data, "access_token_expire_in"),
        RefreshToken = Str(data, "refresh_token") ?? previous?.RefreshToken ?? "",
        RefreshExpiresAt = Expiry(data, "refresh_token_expire_in"),
        OpenId = Str(data, "open_id") ?? previous?.OpenId ?? "",
        Name = Str(data, "user_name", "creator_name", "seller_name", "nickname") ?? previous?.Name ?? "Tài khoản TikTok",
    };

    /// <summary>TikTok Shop trả mốc hết hạn dạng Unix time; nếu số nhỏ thì hiểu là số giây tính từ bây giờ.</summary>
    private static DateTimeOffset Expiry(JsonNode data, string name)
    {
        var raw = Str(data, name);
        if (!long.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out var value) || value <= 0)
            return DateTimeOffset.UtcNow.AddHours(1);
        return value > 1_000_000_000 ? DateTimeOffset.FromUnixTimeSeconds(value) : DateTimeOffset.UtcNow.AddSeconds(value);
    }

    private void SaveAccount(TikTokAccount? account)
    {
        lock (_lock)
        {
            Account = account;
            WriteProtected(AccountFile, account is null ? null : JsonSerializer.Serialize(account));
        }
    }

    // ---------- Tiện ích ----------

    internal static string ExtractCode(string codeOrUrl) => LocalAuth.ExtractCode(codeOrUrl);

    private static string Query(Dictionary<string, string> query) =>
        string.Join("&", query.Select(p => $"{Uri.EscapeDataString(p.Key)}={Uri.EscapeDataString(p.Value)}"));

    /// <summary>Lấy chuỗi theo tên đầu tiên có mặt, tìm cả trong các object con (tên trường của TikTok đôi khi lồng).</summary>
    internal static string? Str(JsonNode? node, params string[] names)
    {
        if (node is not JsonObject obj)
            return null;
        foreach (var name in names)
            if (obj[name] is JsonValue value && value.ToString() is { Length: > 0 } text)
                return text;
        foreach (var child in obj.Select(p => p.Value).OfType<JsonObject>())
            if (Str(child, names) is { } nested)
                return nested;
        return null;
    }

    private static JsonArray? FindArray(JsonNode? node, params string[] names) =>
        node is JsonObject obj ? names.Select(n => obj[n]).OfType<JsonArray>().FirstOrDefault() : null;

    private static string? PriceOf(JsonObject item) =>
        item["price"] switch
        {
            JsonValue v => v.ToString(),
            JsonObject p => Str(p, "sale_price", "min_price", "price", "amount"),
            _ => Str(item, "sale_price", "min_price"),
        };

    private static T? ReadJson<T>(string file) where T : class
    {
        try { return File.Exists(file) ? TryDeserialize<T>(File.ReadAllText(file)) : null; }
        catch (IOException) { return null; }
    }

    private static T? TryDeserialize<T>(string json) where T : class
    {
        try { return JsonSerializer.Deserialize<T>(json); }
        catch (JsonException) { return null; }
    }

    private static string? ReadProtected(string file) => LocalAuth.ReadProtected(file);

    private static void WriteProtected(string file, string? value) => LocalAuth.WriteProtected(file, value);
}
