using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace AFIVIDEO.Core.Publishing;

/// <summary>Kết quả đọc lệnh lên lịch. Giá trị null nghĩa là lệnh không nhắc tới, giữ như đang chọn.</summary>
public sealed record ScheduleRequest(TimeSpan? Interval, DateTimeOffset? Start, int? Count);

/// <summary>
/// Đọc lệnh lên lịch bằng tiếng Việt, ví dụ:
/// "đăng mỗi video cách nhau 15 phút", "bắt đầu lúc 20h, mỗi 1 tiếng", "đăng 5 video từ 8h sáng mai", "đăng ngay, cách nửa tiếng".
/// </summary>
public static partial class ScheduleCommand
{
    public static ScheduleRequest Parse(string text, DateTimeOffset now)
    {
        var s = Fold(text);
        return new ScheduleRequest(ParseInterval(s), ParseStart(s, now), ParseCount(s));
    }

    private static TimeSpan? ParseInterval(string s)
    {
        if (HalfHour().IsMatch(s))
            return TimeSpan.FromMinutes(30);
        var m = Interval().Match(s);
        if (!m.Success)
            return null;
        var value = double.Parse(m.Groups["n"].Value.Replace(',', '.'), CultureInfo.InvariantCulture);
        var minutes = m.Groups["u"].Value.StartsWith('p') ? value : value * 60;
        if (m.Groups["ruoi"].Success)
            minutes += m.Groups["u"].Value.StartsWith('p') ? 0 : 30;
        return minutes > 0 ? TimeSpan.FromMinutes(minutes) : null;
    }

    private static DateTimeOffset? ParseStart(string s, DateTimeOffset now)
    {
        var tomorrow = Tomorrow().IsMatch(s);
        var m = StartAt().Match(s);
        if (!m.Success)
        {
            if (tomorrow)
                return now.AddDays(1); // "mai" mà không nói giờ: giờ này ngày mai.
            return Now().IsMatch(s) ? now : null;
        }

        var hour = int.Parse(m.Groups["h"].Value, CultureInfo.InvariantCulture);
        var minute = m.Groups["m"].Success ? int.Parse(m.Groups["m"].Value, CultureInfo.InvariantCulture)
            : m.Groups["ruoi"].Success ? 30 : 0;
        var part = m.Groups["part"].Value;
        if (part is "chieu" or "toi" or "dem" && hour < 12)
            hour += 12;
        if (hour > 23 || minute > 59)
            return null;

        var start = new DateTimeOffset(now.Year, now.Month, now.Day, hour, minute, 0, now.Offset);
        if (tomorrow || start <= now)
            start = start.AddDays(1); // Giờ đã qua trong hôm nay thì hiểu là ngày mai.
        return start;
    }

    private static int? ParseCount(string s)
    {
        var m = Count().Match(s);
        return m.Success && int.TryParse(m.Groups["n"].Value, out var n) && n > 0 ? n : null;
    }

    /// <summary>Bỏ dấu, chữ thường, "đ" thành "d" để bắt được cả khi người dùng gõ không dấu.</summary>
    public static string Fold(string text)
    {
        var sb = new StringBuilder();
        foreach (var c in text.ToLowerInvariant().Replace('đ', 'd').Normalize(NormalizationForm.FormD))
            if (CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark)
                sb.Append(c);
        return sb.ToString().Normalize(NormalizationForm.FormC);
    }

    [GeneratedRegex(@"(cach|moi)\s*(nhau\s*)?(khoang\s*)?nua\s*(tieng|gio)")]
    private static partial Regex HalfHour();

    [GeneratedRegex(@"\b(cach|moi)\s*(nhau\s*)?(khoang\s*)?(?<n>\d+([.,]\d+)?)\s*(?<u>phut|p\b|tieng|gio|h\b)(\s*(?<ruoi>ruoi))?")]
    private static partial Regex Interval();

    [GeneratedRegex(@"\b(bat dau|tu|luc|vao|khoi dau)\s*(luc\s*)?(?<h>\d{1,2})\s*(h|gio|:)\s*(?<m>\d{2})?\s*(?<ruoi>ruoi)?\s*(?<part>sang|trua|chieu|toi|dem)?")]
    private static partial Regex StartAt();

    [GeneratedRegex(@"\b(ngay bay gio|bay gio|ngay luon|luon bay gio|dang ngay)\b")]
    private static partial Regex Now();

    [GeneratedRegex(@"\b(ngay mai|sang mai|chieu mai|toi mai|mai)\b")]
    private static partial Regex Tomorrow();

    [GeneratedRegex(@"(?<n>\d+)\s*(video|clip|bai)")]
    private static partial Regex Count();
}
