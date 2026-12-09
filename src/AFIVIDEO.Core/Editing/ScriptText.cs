using System.Text.RegularExpressions;

namespace AFIVIDEO.Core.Editing;

public static partial class ScriptText
{
    /// <summary>Đo trên giọng Hải Đăng (VieNeu v3 Turbo) ở tốc độ 1.0, gồm khoảng nghỉ giữa câu.</summary>
    public const double WordsPerSecond = 4.4;

    /// <summary>Đếm từ được đọc thành tiếng (không tính thẻ cảm xúc như [excited]).</summary>
    public static int CountWords(string text) =>
        StripTags(text).Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Length;

    /// <summary>
    /// Bỏ thẻ cảm xúc kiểu ElevenLabs ([excited], [laughs softly]...) để làm phụ đề, caption,
    /// hoặc gửi cho giọng không hiểu thẻ.
    /// </summary>
    public static string StripTags(string text)
    {
        if (!text.Contains('['))
            return text;
        var stripped = Tag().Replace(text, " ");
        stripped = SpaceBeforePunctuation().Replace(stripped, "$1");
        return HorizontalSpaces().Replace(stripped, " ").Trim();
    }

    public static double EstimateSeconds(string text) => CountWords(text) / WordsPerSecond;

    /// <summary>Tách câu, không cắt số thập phân như 10.000; câu dưới 3 từ được gộp vào câu trước.</summary>
    public static IReadOnlyList<string> Sentences(string text)
    {
        var result = new List<string>();
        var pending = ""; // Thẻ cảm xúc đứng riêng ở đầu kịch bản: gắn vào câu đầu tiên.
        foreach (var part in Boundary().Split(text))
        {
            var sentence = Spaces().Replace(part, " ").Trim();
            if (sentence.Length == 0)
                continue;
            if (!StripTags(sentence).Any(char.IsLetterOrDigit))
            {
                // Chỉ có thẻ (vd. "[giggles]" sau dấu chấm than): giữ cho giọng đọc, gắn vào câu trước.
                if (!sentence.Contains('['))
                    continue;
                if (result.Count > 0)
                    result[^1] += " " + sentence;
                else
                    pending = (pending + " " + sentence).Trim();
                continue;
            }
            if (pending.Length > 0)
            {
                sentence = pending + " " + sentence;
                pending = "";
            }
            if (result.Count > 0 && CountWords(sentence) < 3)
                result[^1] += " " + sentence;
            else
                result.Add(sentence);
        }
        return result;
    }

    [GeneratedRegex(@"(?<=[.!?…])\s+|[\r\n]+")]
    private static partial Regex Boundary();

    [GeneratedRegex(@"\s+")]
    private static partial Regex Spaces();

    [GeneratedRegex(@"\[[\p{L}\p{M} _'-]{1,40}\]")]
    private static partial Regex Tag();

    [GeneratedRegex(@"[ \t]+([,.!?…:;])")]
    private static partial Regex SpaceBeforePunctuation();

    [GeneratedRegex(@"[ \t]{2,}")]
    private static partial Regex HorizontalSpaces();
}
