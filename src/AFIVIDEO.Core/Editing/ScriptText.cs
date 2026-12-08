using System.Text.RegularExpressions;

namespace AFIVIDEO.Core.Editing;

public static partial class ScriptText
{
    /// <summary>Đo trên giọng Hải Đăng (VieNeu v3 Turbo) ở tốc độ 1.0, gồm khoảng nghỉ giữa câu.</summary>
    public const double WordsPerSecond = 4.4;

    public static int CountWords(string text) =>
        text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Length;

    public static double EstimateSeconds(string text) => CountWords(text) / WordsPerSecond;

    /// <summary>Tách câu, không cắt số thập phân như 10.000; câu dưới 3 từ được gộp vào câu trước.</summary>
    public static IReadOnlyList<string> Sentences(string text)
    {
        var result = new List<string>();
        foreach (var part in Boundary().Split(text))
        {
            var sentence = Spaces().Replace(part, " ").Trim();
            if (!sentence.Any(char.IsLetterOrDigit))
                continue;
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
}
