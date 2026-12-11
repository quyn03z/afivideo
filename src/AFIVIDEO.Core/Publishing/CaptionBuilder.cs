using AFIVIDEO.Core.Editing;

namespace AFIVIDEO.Core.Publishing;

/// <summary>
/// Caption mặc định: câu mở đầu của kịch bản + lời mời bấm giỏ hàng + hashtag theo tên sản phẩm.
/// Người dùng nhập nội dung / hashtag riêng ở bước 1 thì phần đó thay cho phần tự tạo.
/// </summary>
public static class CaptionBuilder
{
    public const int MaxLength = 2200;

    public static string Build(string productName, string scriptText, string? postText = null, string? hashtags = null)
    {
        var text = postText?.Trim() is { Length: > 0 } custom ? custom
            : $"{Hook(productName, scriptText)}\n{(productName.Trim().Length > 0 ? $"🛒 Bấm giỏ hàng để mua {productName.Trim()} nhé!" : "🛒 Bấm giỏ hàng để mua ngay nhé!")}";
        return Join(text, TagsOrDefault(hashtags, productName, "tiktokshop"));
    }

    /// <summary>
    /// Caption Facebook Reels: câu mở đầu + link affiliate + hashtag. Khi <paramref name="linkInComment"/>
    /// (app tự bình luận link sau khi đăng) thì thêm lời nhắc link cũng có ở bình luận.
    /// Nội dung tự viết thay cho câu mở đầu; dòng link vẫn được giữ.
    /// </summary>
    public static string BuildFacebook(string productName, string scriptText, string? affiliateLink, bool linkInComment = false,
        string? postText = null, string? hashtags = null)
    {
        var hook = postText?.Trim() is { Length: > 0 } custom ? custom : Hook(productName, scriptText);
        var name = productName.Trim();
        var link = affiliateLink?.Trim() ?? "";
        var cta = link.Length > 0
            ? $"🛒 Mua {(name.Length > 0 ? name : "sản phẩm")} tại đây 👉 {link}" + (linkInComment ? "\n💬 Link cũng có ở bình luận 👇" : "")
            : $"🛒 Mua {(name.Length > 0 ? name : "sản phẩm")} ngay hôm nay!";
        return Join($"{hook}\n{cta}", TagsOrDefault(hashtags, productName, "reels"));
    }

    /// <summary>Hashtag tự tạo theo tên sản phẩm (dùng làm gợi ý khi người dùng để trống).</summary>
    public static string DefaultTags(string productName, string platformTag = "tiktokshop")
    {
        var tag = new string([.. ScheduleCommand.Fold(productName).Where(char.IsLetterOrDigit)]);
        return string.Join(' ', new[] { tag, "review", platformTag, "xuhuong" }
            .Where(t => t.Length > 0).Distinct().Select(t => "#" + t));
    }

    /// <summary>
    /// Chuẩn hóa hashtag người dùng gõ: tách theo khoảng trắng, dấu phẩy, chấm phẩy hoặc dấu #,
    /// thêm # nếu thiếu, bỏ trùng. "review, #tat trang" → "#review #tat #trang".
    /// </summary>
    public static string NormalizeTags(string? hashtags) =>
        string.Join(' ', (hashtags ?? "")
            .Split([' ', '\t', '\r', '\n', ',', ';', '#'], StringSplitOptions.RemoveEmptyEntries)
            .Select(t => t.Trim('.', '!', '?'))
            .Where(t => t.Length > 0)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Select(t => "#" + t));

    private static string TagsOrDefault(string? hashtags, string productName, string platformTag) =>
        NormalizeTags(hashtags) is { Length: > 0 } tags ? tags : DefaultTags(productName, platformTag);

    private static string Hook(string productName, string scriptText) =>
        ScriptText.Sentences(scriptText).Select(ScriptText.StripTags).FirstOrDefault()?.Trim() ?? productName.Trim();

    private static string Join(string text, string tags)
    {
        var caption = $"{text}\n{tags}".Trim();
        return caption.Length <= MaxLength ? caption : caption[..MaxLength];
    }
}
