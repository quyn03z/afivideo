using AFIVIDEO.Core.Models;

namespace AFIVIDEO.Core.Publishing;

public sealed record ProductMatch(ShowcaseProduct Product, double Score);

/// <summary>
/// Chọn sản phẩm trong giỏ hàng khớp với sản phẩm mà video quảng cáo, dựa trên tên sản phẩm của dự án.
/// So khớp không dấu theo từ; tên trên TikTok Shop thường dài hơn tên trong dự án nên tính theo tỉ lệ từ của dự án có mặt.
/// </summary>
public static class ProductMatcher
{
    /// <summary>Dưới ngưỡng này thì coi như không tìm thấy, để người dùng tự chọn.</summary>
    public const double Threshold = 0.6;

    public static ProductMatch? Best(string productName, IEnumerable<ShowcaseProduct> products)
    {
        var wanted = Words(productName);
        if (wanted.Count == 0)
            return null;
        var folded = string.Join(' ', wanted);
        ProductMatch? best = null;
        foreach (var product in products)
        {
            var have = Words(product.Title);
            if (have.Count == 0)
                continue;
            var covered = wanted.Count(w => have.Contains(w)) / (double)wanted.Count;
            // Đủ cả cụm liền nhau thì chắc chắn hơn; tên thừa nhiều từ lạ thì giảm nhẹ.
            var phrase = string.Join(' ', have).Contains(folded, StringComparison.Ordinal) ? 0.15 : 0;
            var precision = wanted.Count(w => have.Contains(w)) / (double)have.Count;
            var score = Math.Min(1, covered * 0.85 + phrase + precision * 0.1);
            if (best is null || score > best.Score)
                best = new ProductMatch(product, score);
        }
        return best is { Score: >= Threshold } ? best : null;
    }

    private static List<string> Words(string text) =>
        [.. ScheduleCommand.Fold(text)
            .Split([' ', ',', '.', '-', '/', '|', '(', ')', '[', ']', '+', '&', '!', '?', ':', ';', '"', '\''], StringSplitOptions.RemoveEmptyEntries)
            .Where(w => w.Length >= 2 || char.IsDigit(w[0]))
            .Distinct()];
}
