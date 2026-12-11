using System.Security.Cryptography;
using System.Text;

namespace AFIVIDEO.Infrastructure.Publishing;

/// <summary>
/// Địa chỉ và cách ký request của TikTok Shop Open API (nhóm affiliate_creator).
///
/// Đường dẫn và tên trường theo bản sao đặc tả Partner Center (đối chiếu 2026-12-10 qua OpenAPI của SDK cộng đồng
/// isaackogan/TikTok-Shop-Api-SDKs). Mỗi endpoint có số phiên bản riêng; mọi đường dẫn nằm tập trung ở đây.
/// </summary>
internal static class TikTokShopApi
{
    public const string Host = "https://open-api.tiktokglobalshop.com";
    public const string AuthHost = "https://auth.tiktok-shops.com";

    /// <summary>Trang creator ủy quyền cho app: dùng App Key (không phải service_id), một trang cho mọi khu vực.</summary>
    public const string CreatorAuthorizeUrl = "https://shop.tiktok.com/alliance/creator/auth";

    public const string TokenGet = "/api/v2/token/get";
    public const string TokenRefresh = "/api/v2/token/refresh";

    /// <summary>Get Showcase Products (GET); bắt buộc origin=SHOWCASE và page_size 1–20.</summary>
    public const string ShowcaseProducts = "/affiliate_creator/202405/showcases/products";
    public const string ShowcaseOrigin = "SHOWCASE";
    public const int ShowcasePageSize = 20;

    /// <summary>Upload Shoppable Video File (POST multipart, trường "data"); trả data.video_file.id. Tối đa 10 MB.</summary>
    public const string UploadVideo = "/affiliate_creator/202505/videos/video_files";
    public const string UploadField = "data";
    public const long UploadMaxBytes = 10L * 1024 * 1024;

    /// <summary>Upload Shoppable Photo File (POST multipart, trường "data"): trả data.photo_file.photo_uri, dùng làm cover_uri.</summary>
    public const string UploadPhoto = "/affiliate_creator/202511/photos/photo_files";

    /// <summary>Create Video Precheck Task (POST): video_info.file_id + product_link_info; trả data.precheck.task_id.</summary>
    public const string PrecheckCreate = "/affiliate_creator/202511/videos/precheck_task";

    /// <summary>Get Shoppable Video Precheck Result (GET, task_id trong đường dẫn).</summary>
    public static string PrecheckResult(string taskId) => $"/affiliate_creator/202601/videos/precheck_tasks/{Uri.EscapeDataString(taskId)}";

    /// <summary>Post Shoppable Video (POST): video_info{file_id,title} + product_link_info{product_id,title}; trả data.video.id.</summary>
    public const string PostVideo = "/affiliate_creator/202603/videos";

    /// <summary>Get Shoppable Video Status (GET): data.video.post_status = PROCESSING | SUCCESS | FAIL.</summary>
    public static string VideoStatus(string videoId) => $"/affiliate_creator/202509/videos/{Uri.EscapeDataString(videoId)}/status";

    /// <summary>Caption (video_info.title): tối đa 2200 ký tự.</summary>
    public const int CaptionMax = 2200;

    /// <summary>
    /// Chữ ký TikTok Shop: ghép path + các tham số query (trừ sign, access_token) xếp theo tên dạng "tênGiá trị"
    /// + body (nếu không phải multipart), bọc secret hai đầu, rồi HMAC-SHA256 bằng secret, viết hex thường.
    /// </summary>
    public static string Sign(string path, IEnumerable<KeyValuePair<string, string>> query, string? body, string secret)
    {
        var sb = new StringBuilder(secret).Append(path);
        foreach (var (key, value) in query.Where(p => p.Key is not "sign" and not "access_token").OrderBy(p => p.Key, StringComparer.Ordinal))
            sb.Append(key).Append(value);
        if (body is not null)
            sb.Append(body);
        sb.Append(secret);
        return Convert.ToHexStringLower(HMACSHA256.HashData(Encoding.UTF8.GetBytes(secret), Encoding.UTF8.GetBytes(sb.ToString())));
    }
}
