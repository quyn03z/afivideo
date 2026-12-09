using AFIVIDEO.Core.Editing;

namespace AFIVIDEO.Core.Publishing;

/// <summary>Caption mặc định: câu mở đầu của kịch bản + lời mời bấm giỏ hàng + hashtag theo tên sản phẩm.</summary>
public static class CaptionBuilder
{
    public const int MaxLength = 2200;

    public static string Build(string productName, string scriptText)
    {
        var hook = ScriptText.Sentences(scriptText).Select(ScriptText.StripTags).FirstOrDefault()?.Trim() ?? productName.Trim();
        var tag = new string([.. ScheduleCommand.Fold(productName).Where(char.IsLetterOrDigit)]);
        var tags = string.Join(' ', new[] { tag, "review", "tiktokshop", "xuhuong" }
            .Where(t => t.Length > 0).Distinct().Select(t => "#" + t));
        var cta = productName.Trim().Length > 0 ? $"🛒 Bấm giỏ hàng để mua {productName.Trim()} nhé!" : "🛒 Bấm giỏ hàng để mua ngay nhé!";
        var caption = $"{hook}\n{cta}\n{tags}".Trim();
        return caption.Length <= MaxLength ? caption : caption[..MaxLength];
    }

    /// <summary>
    /// Caption Facebook Reels: câu mở đầu + link affiliate + hashtag. Khi <paramref name="linkInComment"/>
    /// (app tự bình luận link sau khi đăng) thì thêm lời nhắc link cũng có ở bình luận.
    /// </summary>
    public static string BuildFacebook(string productName, string scriptText, string? affiliateLink, bool linkInComment = false)
    {
        var hook = ScriptText.Sentences(scriptText).Select(ScriptText.StripTags).FirstOrDefault()?.Trim() ?? productName.Trim();
        var tag = new string([.. ScheduleCommand.Fold(productName).Where(char.IsLetterOrDigit)]);
        var tags = string.Join(' ', new[] { tag, "review", "reels", "xuhuong" }
            .Where(t => t.Length > 0).Distinct().Select(t => "#" + t));
        var name = productName.Trim();
        var link = affiliateLink?.Trim() ?? "";
        var cta = link.Length > 0
            ? $"🛒 Mua {(name.Length > 0 ? name : "sản phẩm")} tại đây 👉 {link}" + (linkInComment ? "\n💬 Link cũng có ở bình luận 👇" : "")
            : $"🛒 Mua {(name.Length > 0 ? name : "sản phẩm")} ngay hôm nay!";
        var caption = $"{hook}\n{cta}\n{tags}".Trim();
        return caption.Length <= MaxLength ? caption : caption[..MaxLength];
    }
}
