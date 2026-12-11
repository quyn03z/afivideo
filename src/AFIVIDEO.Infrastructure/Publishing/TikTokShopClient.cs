using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using AFIVIDEO.Core.Interfaces;
using AFIVIDEO.Core.Models;
using AFIVIDEO.Core.Publishing;
using AFIVIDEO.Infrastructure.Media;
using AFIVIDEO.Infrastructure.Processes;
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
    private readonly EncoderSelector _encoders;
    private readonly CoverMaker _covers;
    private readonly SemaphoreSlim _tokenGate = new(1, 1);
    private readonly Lock _lock = new();
    private string? _secret;

    public TikTokShopClient(AppPaths paths, HttpClient? http = null)
    {
        _paths = paths;
        _http = http ?? Http;
        _encoders = new EncoderSelector(paths);
        _covers = new CoverMaker(paths);
        Settings = ReadJson<TikTokSettings>(SettingsFile) ?? new TikTokSettings();
        _secret = ReadProtected(SecretFile);
        Account = ReadProtected(AccountFile) is { } json ? TryDeserialize<TikTokAccount>(json) : null;
    }

    private string SettingsFile => Path.Combine(_paths.Root, "tiktok.json");
    private string SecretFile => Path.Combine(_paths.Root, "tiktok-secret.key");
    private string AccountFile => Path.Combine(_paths.Root, "tiktok-account.key");

    public TikTokSettings Settings { get; private set; }
    public bool HasAppSecret => !string.IsNullOrEmpty(_secret);
    /// <summary>Link ủy quyền để trống thì dùng trang ủy quyền creator dựng từ App Key.</summary>
    public bool IsConfigured => Settings.AppKey.Length > 0 && HasAppSecret;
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
        var url = Settings.AuthorizeUrl.Length > 0 ? Settings.AuthorizeUrl
            : $"{TikTokShopApi.CreatorAuthorizeUrl}?app_key={Uri.EscapeDataString(Settings.AppKey)}";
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
            var query = new Dictionary<string, string>
            {
                ["page_size"] = TikTokShopApi.ShowcasePageSize.ToString(CultureInfo.InvariantCulture),
                ["origin"] = TikTokShopApi.ShowcaseOrigin,
            };
            if (pageToken is not null)
                query["page_token"] = pageToken;
            var data = await CallAsync(HttpMethod.Get, TikTokShopApi.ShowcaseProducts, query, null, null, ct).ConfigureAwait(false);
            var items = FindArray(data, "products", "showcase_products", "items") ?? [];
            foreach (var item in items.OfType<JsonObject>())
            {
                var id = (item["id"] ?? item["product_id"])?.ToString();
                var title = Str(item, "title", "product_name", "name");
                if (string.IsNullOrEmpty(id) || title is null)
                    continue;
                result.Add(new ShowcaseProduct(id, title, PriceOf(item), ImageOf(item)));
            }
            pageToken = data["next_page_token"]?.ToString();
            if (string.IsNullOrEmpty(pageToken) || items.Count == 0)
                break;
        }
        return result;
    }

    public async Task<string> PublishAsync(ScheduledPost post, IProgress<string>? progress, CancellationToken ct)
    {
        // Ghi lại bước đang chạy để lỗi của TikTok (vd. 36009003 Internal error) cho biết hỏng ở đâu.
        var steps = new StepTracker(progress);
        try
        {
            return await PublishCoreAsync(post, steps, ct).ConfigureAwait(false);
        }
        catch (UserException ex) when (steps.Current is { } step)
        {
            throw new UserException($"{ex.Message} (bước: {step})", ex);
        }
    }

    private sealed class StepTracker(IProgress<string>? inner) : IProgress<string>
    {
        public string? Current { get; private set; }

        public void Report(string value)
        {
            Current = value;
            inner?.Report(value);
        }
    }

    private async Task<string> PublishCoreAsync(ScheduledPost post, IProgress<string>? progress, CancellationToken ct)
    {
        if (string.IsNullOrEmpty(post.ProductId))
            throw new UserException("Bài đăng chưa chọn sản phẩm trong giỏ hàng.");
        if (!File.Exists(post.VideoPath))
            throw new UserException($"Không còn file video: {post.VideoPath}");

        // 1. Tải file video lên (TikTok nhận tối đa 10 MB mỗi lần, file lớn hơn thì nén lại trước).
        var videoPath = await FitUploadLimitAsync(post.VideoPath, progress, ct).ConfigureAwait(false);
        progress?.Report("Tải video lên TikTok");
        JsonNode upload;
        await using (var stream = File.OpenRead(videoPath))
        {
            using var form = new MultipartFormDataContent();
            var file = new StreamContent(stream);
            file.Headers.ContentType = new MediaTypeHeaderValue("video/mp4");
            form.Add(file, TikTokShopApi.UploadField, Path.GetFileName(post.VideoPath));
            upload = await CallAsync(HttpMethod.Post, TikTokShopApi.UploadVideo, null, null, form, ct).ConfigureAwait(false);
        }
        var fileId = upload["video_file"]?["id"]?.ToString() is { Length: > 0 } id ? id
            : Str(upload, "file_id", "video_file_id")
            ?? throw new UserException("TikTok không trả về mã file video sau khi tải lên.");

        var title = ProductAnchor.For(post.AnchorTitle, post.ProductTitle);
        JsonObject ProductLink() => new() { ["product_id"] = post.ProductId, ["title"] = title };

        // 2. Kiểm tra trước: video và sản phẩm có hợp lệ để gắn giỏ hàng không.
        // Chỉ dừng khi TikTok báo vi phạm (FAIL). Kiểm tra trước chỉ là bước tham khảo: TikTok lỗi nội bộ
        // (36009003) hoặc xử lý quá lâu thì vẫn đăng, TikTok sẽ tự kiểm duyệt bài sau khi đăng.
        progress?.Report("TikTok đang kiểm tra video");
        if (!await TryPrecheckAsync(fileId, ProductLink(), ct).ConfigureAwait(false))
            progress?.Report("TikTok kiểm tra trước chưa xong, vẫn tiếp tục đăng");

        // 3. Ảnh bìa có nhãn tên sản phẩm (không bắt buộc: lỗi thì đăng với bìa mặc định của TikTok).
        var coverUri = await TryUploadCoverAsync(post, progress, ct).ConfigureAwait(false);

        // 4. Đăng bài kèm sản phẩm. Lỗi mạng ở bước này không rõ đã đăng hay chưa, nên không tự thử lại.
        progress?.Report("Đăng bài");
        var caption = post.Caption.Length > TikTokShopApi.CaptionMax ? post.Caption[..TikTokShopApi.CaptionMax] : post.Caption;
        var videoInfo = new JsonObject { ["file_id"] = fileId, ["title"] = caption };
        if (coverUri is not null)
            videoInfo["cover_uri"] = coverUri;
        var body = new JsonObject
        {
            ["video_info"] = videoInfo,
            ["product_link_info"] = ProductLink(),
        };
        string videoId;
        try
        {
            var posted = await CallAsync(HttpMethod.Post, TikTokShopApi.PostVideo, null, body, null, ct).ConfigureAwait(false);
            videoId = posted["video"]?["id"]?.ToString() ?? Str(posted, "video_id", "id") ?? "";
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException && !ct.IsCancellationRequested)
        {
            throw new PostUncertainException("Mất kết nối lúc đăng bài, không rõ TikTok đã nhận chưa. Hãy kiểm tra trên TikTok trước khi đăng lại.", ex);
        }

        // 5. TikTok xử lý bài đăng bất đồng bộ: chờ một lúc để bắt lỗi FAIL; còn PROCESSING thì coi như đã gửi.
        if (videoId.Length > 0)
            await WaitPostedAsync(videoId, progress, ct).ConfigureAwait(false);
        return videoId;
    }

    /// <summary>Làm ảnh bìa có nhãn rồi tải lên; trả photo_uri, hoặc null nếu không có nhãn hay bị lỗi.</summary>
    private async Task<string?> TryUploadCoverAsync(ScheduledPost post, IProgress<string>? progress, CancellationToken ct)
    {
        if (CoverMaker.Clean(post.CoverLabel).Length == 0)
            return null;
        try
        {
            progress?.Report("Tạo ảnh bìa có nhãn");
            var cover = await _covers.MakeAsync(post.VideoPath, post.CoverLabel!, ct).ConfigureAwait(false);
            await using var stream = File.OpenRead(cover);
            using var form = new MultipartFormDataContent();
            var file = new StreamContent(stream);
            file.Headers.ContentType = new MediaTypeHeaderValue("image/jpeg");
            form.Add(file, TikTokShopApi.UploadField, Path.GetFileName(cover));
            var data = await CallAsync(HttpMethod.Post, TikTokShopApi.UploadPhoto, null, null, form, ct).ConfigureAwait(false);
            return data["photo_file"]?["photo_uri"]?.ToString() is { Length: > 0 } uri ? uri : Str(data, "photo_uri", "uri");
        }
        catch (Exception ex) when (!ct.IsCancellationRequested && ex is not OperationCanceledException)
        {
            progress?.Report("Không gửi được ảnh bìa (" + ex.Message + "), dùng bìa mặc định");
            return null;
        }
    }

    /// <summary>
    /// true: TikTok báo đạt. false: không có kết quả (lỗi nội bộ hoặc quá ~90 giây).
    /// Ném lỗi chỉ khi TikTok báo video vi phạm.
    /// </summary>
    private async Task<bool> TryPrecheckAsync(string fileId, JsonObject productLink, CancellationToken ct)
    {
        try
        {
            var task = await CallAsync(HttpMethod.Post, TikTokShopApi.PrecheckCreate, null,
                new JsonObject { ["video_info"] = new JsonObject { ["file_id"] = fileId }, ["product_link_info"] = productLink }, null, ct).ConfigureAwait(false);
            var taskId = Str(task, "task_id");
            if (taskId is null)
                return false;
            for (var i = 0; i < 30; i++)
            {
                JsonNode data;
                try { data = await CallAsync(HttpMethod.Get, TikTokShopApi.PrecheckResult(taskId), null, null, null, ct).ConfigureAwait(false); }
                catch (UserException) when (i < 29) { await Task.Delay(TimeSpan.FromSeconds(3), ct).ConfigureAwait(false); continue; }
                var check = data["precheck_task"]?["violation_check_result"] ?? data;
                var status = (Str(check, "status") ?? "").ToUpperInvariant();
                if (status.Contains("FAIL"))
                    throw new PrecheckRejected("TikTok không cho đăng video này kèm sản phẩm: " + Issues(check));
                if (status.Contains("SUCCESS"))
                    return true;
                await Task.Delay(TimeSpan.FromSeconds(3), ct).ConfigureAwait(false);
            }
            return false;
        }
        catch (PrecheckRejected ex)
        {
            throw new UserException(ex.Message, ex);
        }
        catch (Exception ex) when (ex is UserException or HttpRequestException && !ct.IsCancellationRequested)
        {
            return false;
        }
    }

    private sealed class PrecheckRejected(string message) : Exception(message);

    private async Task WaitPostedAsync(string videoId, IProgress<string>? progress, CancellationToken ct)
    {
        progress?.Report("Chờ TikTok xử lý bài đăng");
        for (var i = 0; i < 20; i++)
        {
            await Task.Delay(TimeSpan.FromSeconds(3), ct).ConfigureAwait(false);
            JsonNode data;
            try { data = await CallAsync(HttpMethod.Get, TikTokShopApi.VideoStatus(videoId), null, null, null, ct).ConfigureAwait(false); }
            catch (Exception ex) when (ex is HttpRequestException or UserException && !ct.IsCancellationRequested)
            {
                return; // Bài đã gửi; không đọc được trạng thái thì không coi là lỗi.
            }
            var status = (Str(data, "post_status", "posting_status") ?? "").ToUpperInvariant();
            if (status == "FAIL")
                throw new UserException("TikTok đã nhận video nhưng đăng thất bại (trạng thái FAIL). Kiểm tra lại video hoặc sản phẩm rồi đăng lại.");
            if (status == "SUCCESS")
                return;
        }
    }

    /// <summary>Gom các gợi ý sửa lỗi TikTok trả về trong kết quả kiểm tra.</summary>
    private static string Issues(JsonNode? check)
    {
        var lines = (check?["issues"] as JsonArray ?? [])
            .OfType<JsonObject>()
            .Select(i => string.Join(" ", new[] { Str(i, "risk", "code"), (i["suggestions"] as JsonArray)?.Select(s => s?.ToString()).FirstOrDefault(s => !string.IsNullOrEmpty(s)) }
                .Where(s => !string.IsNullOrEmpty(s))))
            .Where(s => s.Length > 0)
            .ToList();
        return lines.Count > 0 ? string.Join("; ", lines) : "vi phạm quy định nội dung.";
    }

    /// <summary>
    /// TikTok chỉ nhận file tối đa 10 MB qua API upload thường. File lớn hơn được nén lại (H.264, bitrate tính theo
    /// thời lượng) vào thư mục cache; file gốc giữ nguyên.
    /// </summary>
    private async Task<string> FitUploadLimitAsync(string path, IProgress<string>? progress, CancellationToken ct)
    {
        if (new FileInfo(path).Length <= TikTokShopApi.UploadMaxBytes)
            return path;
        var dir = Path.Combine(_paths.Cache, "tiktok-upload");
        Directory.CreateDirectory(dir);
        var stamp = File.GetLastWriteTimeUtc(path).Ticks;
        var key = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes($"{path}|{stamp}|v1")))[..24];
        var output = Path.Combine(dir, key + ".mp4");
        if (File.Exists(output) && new FileInfo(output).Length <= TikTokShopApi.UploadMaxBytes)
            return output;

        progress?.Report("Nén video xuống dưới 10 MB để tải lên TikTok");
        var probe = await ProcessRunner.RunCheckedAsync(_paths.Ffprobe,
            ["-v", "error", "-show_entries", "format=duration", "-of", "default=nw=1:nk=1", path], ct).ConfigureAwait(false);
        if (!double.TryParse(probe.Output.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var seconds) || seconds <= 0)
            throw new UserException("Không đọc được thời lượng video để nén.");

        var encoder = await _encoders.GetAsync(ct).ConfigureAwait(false);
        const int audioKbps = 96;
        var budget = 9.2 * 1024 * 1024 * 8; // chừa chỗ cho phần đầu file mp4
        foreach (var factor in new[] { 1.0, 0.8, 0.6 })
        {
            var videoKbps = (int)Math.Max(300, budget * factor / seconds / 1000 - audioKbps);
            var temp = $"{output}.{Guid.NewGuid():N}.mp4";
            await ProcessRunner.RunCheckedAsync(_paths.Ffmpeg,
                ["-v", "error", "-y", "-i", path,
                 "-c:v", encoder, "-b:v", $"{videoKbps}k", "-maxrate", $"{videoKbps}k", "-bufsize", $"{videoKbps * 2}k",
                 "-pix_fmt", "nv12", "-c:a", "aac", "-b:a", $"{audioKbps}k", "-movflags", "+faststart", temp], ct).ConfigureAwait(false);
            if (new FileInfo(temp).Length <= TikTokShopApi.UploadMaxBytes)
            {
                File.Move(temp, output, overwrite: true);
                return output;
            }
            File.Delete(temp);
        }
        throw new UserException("Video quá dài để nén xuống dưới 10 MB cho TikTok. Hãy rút ngắn video.");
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

    /// <summary>Giá hiển thị: price.{seller_discount_price|original_price}.minimum_amount + currency.</summary>
    private static string? PriceOf(JsonObject item) =>
        item["price"] switch
        {
            JsonValue v => v.ToString(),
            JsonObject p => new[] { "platform_discount_price", "seller_discount_price", "original_price" }
                .Select(name => p[name] as JsonObject)
                .Where(o => Str(o, "minimum_amount") is { Length: > 0 } amount && amount != "0")
                .Select(o => $"{Str(o, "minimum_amount")} {Str(o, "currency")}".Trim())
                .FirstOrDefault() ?? Str(p, "sale_price", "min_price", "price", "amount"),
            _ => Str(item, "sale_price", "min_price"),
        };

    /// <summary>Ảnh đại diện: main_images[0].url (hoặc các tên trường cũ).</summary>
    private static string? ImageOf(JsonObject item) =>
        (item["main_images"] as JsonArray)?.OfType<JsonObject>().Select(i => i["url"]?.ToString()).FirstOrDefault(u => !string.IsNullOrEmpty(u))
        ?? Str(item, "main_image_url", "image_url", "cover_url");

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
