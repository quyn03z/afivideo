namespace AFIVIDEO.Core.Publishing;

/// <summary>
/// Tên sản phẩm hiện trên nút giỏ hàng dưới video TikTok (product_link_info.title). TikTok cho tối đa 29 ký tự,
/// nên tên dài được cắt ở ranh giới từ thay vì cắt giữa chữ.
/// </summary>
public static class ProductAnchor
{
    public const int Max = 29;

    public static string Shorten(string? text)
    {
        var clean = string.Join(' ', (text ?? "").Split(' ', '\t', '\r', '\n').Where(w => w.Length > 0));
        if (clean.Length <= Max)
            return clean;
        var cut = clean[..Max];
        var space = clean[Max] == ' ' ? Max : cut.LastIndexOf(' ');
        // Chỉ cắt về ranh giới từ khi không mất quá nhiều chữ.
        return (space >= Max / 2 ? cut[..space] : cut).TrimEnd(' ', ',', '-', '|', '/', '+', '&');
    }

    /// <summary>Tên người dùng nhập (nếu có), không thì rút gọn tên sản phẩm trên TikTok Shop.</summary>
    public static string For(string? anchorTitle, string? productTitle) =>
        Shorten(string.IsNullOrWhiteSpace(anchorTitle) ? productTitle : anchorTitle);
}
