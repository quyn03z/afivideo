using System.Security.Cryptography;
using System.Text;

namespace AFIVIDEO.Infrastructure.Publishing;

/// <summary>
/// Địa chỉ và cách ký request của TikTok Shop Open API (nhóm affiliate_creator).
///
/// LƯU Ý: tài liệu Partner Center chỉ xem được khi đăng nhập. Hai endpoint đã đối chiếu qua tìm kiếm:
/// Post Shoppable Video (POST /affiliate_creator/202607/videos, body video_info + product_link_info)
/// và Add Showcase Products (POST /affiliate_creator/202405/showcases/products/add).
/// Các đường dẫn đánh dấu [CẦN ĐỐI CHIẾU] cần so lại với tài liệu khi đã có app trên Partner Center;
/// mọi đường dẫn nằm tập trung ở đây để chỉ phải sửa một chỗ.
/// </summary>
internal static class TikTokShopApi
{
    public const string Host = "https://open-api.tiktokglobalshop.com";
    public const string AuthHost = "https://auth.tiktok-shops.com";

    public const string TokenGet = "/api/v2/token/get";
    public const string TokenRefresh = "/api/v2/token/refresh";

    /// <summary>[CẦN ĐỐI CHIẾU] Danh sách sản phẩm trong showcase của creator.</summary>
    public const string ShowcaseProducts = "/affiliate_creator/202405/showcases/products";

    /// <summary>[CẦN ĐỐI CHIẾU] Upload Shoppable Video File (multipart).</summary>
    public const string UploadVideo = "/affiliate_creator/202607/videos/upload";
    public const string UploadField = "data";

    /// <summary>[CẦN ĐỐI CHIẾU] Create Video Precheck Task.</summary>
    public const string PrecheckCreate = "/affiliate_creator/202607/videos/precheck";

    /// <summary>[CẦN ĐỐI CHIẾU] Get Shoppable Video Precheck Result (task_id trong query).</summary>
    public const string PrecheckResult = "/affiliate_creator/202607/videos/precheck_result";

    /// <summary>Post Shoppable Video.</summary>
    public const string PostVideo = "/affiliate_creator/202607/videos";

    /// <summary>Chữ trên nút sản phẩm (anchor) dưới video; TikTok giới hạn độ dài ngắn.</summary>
    public const int AnchorTitleMax = 30;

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
