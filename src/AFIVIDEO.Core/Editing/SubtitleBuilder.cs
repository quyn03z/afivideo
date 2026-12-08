using System.Globalization;
using System.Text;
using AFIVIDEO.Core.Models;

namespace AFIVIDEO.Core.Editing;

public sealed record TimedSentence(string Text, int Frames);

/// <summary>Tạo phụ đề ASS. Mốc thời gian từng từ là ước lượng theo độ dài chữ trong câu.</summary>
public static class SubtitleBuilder
{
    private const int WordsPerLine = 4;

    public static string Build(IReadOnlyList<TimedSentence> sentences, SubtitleStyle style)
    {
        // Thứ tự màu ASS: &HAABBGGRR
        var (size, outline, border, back, highlight) = style switch
        {
            SubtitleStyle.Viral => (68, 5, 1, "&H00000000", @"{\c&H00D7FF&}"),
            SubtitleStyle.Box => (58, 11, 3, "&H00000000", @"{\c&H4DD0FF&}"),
            _ => (56, 3, 1, "&H00000000", ""),
        };
        var font = style == SubtitleStyle.Viral ? "Segoe UI Black" : "Segoe UI Semibold";

        var sb = new StringBuilder();
        sb.Append("[Script Info]\nScriptType: v4.00+\nPlayResX: 1080\nPlayResY: 1920\nWrapStyle: 0\nScaledBorderAndShadow: yes\n\n");
        sb.Append("[V4+ Styles]\nFormat: Name, Fontname, Fontsize, PrimaryColour, SecondaryColour, OutlineColour, BackColour, Bold, Italic, Underline, StrikeOut, ScaleX, ScaleY, Spacing, Angle, BorderStyle, Outline, Shadow, Alignment, MarginL, MarginR, MarginV, Encoding\n");
        sb.Append(CultureInfo.InvariantCulture, $"Style: Main,{font},{size},&H00FFFFFF,&H00FFFFFF,{back},{back},0,0,0,0,100,100,0,0,{border},{outline},0,2,90,90,520,1\n\n");
        sb.Append("[Events]\nFormat: Layer, Start, End, Style, Name, MarginL, MarginR, MarginV, Effect, Text\n");

        var offset = 0;
        foreach (var sentence in sentences)
        {
            AppendSentence(sb, sentence, offset, highlight, style == SubtitleStyle.Viral);
            offset += sentence.Frames;
        }
        return sb.ToString();
    }

    private static void AppendSentence(StringBuilder sb, TimedSentence sentence, int offset, string highlight, bool upper)
    {
        var words = sentence.Text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)
            .Select(w => Clean(upper ? w.ToUpper(CultureInfo.GetCultureInfo("vi-VN")) : w)).Where(w => w.Length > 0).ToArray();
        if (words.Length == 0)
            return;

        double totalWeight = words.Sum(w => w.Length + 2);
        var marks = new double[words.Length + 1];
        for (var i = 0; i < words.Length; i++)
            marks[i + 1] = marks[i] + (words[i].Length + 2) / totalWeight * sentence.Frames;

        for (var first = 0; first < words.Length; first += WordsPerLine)
        {
            var last = Math.Min(first + WordsPerLine, words.Length);
            if (highlight.Length == 0)
            {
                AppendEvent(sb, offset + marks[first], offset + marks[last], string.Join(' ', words[first..last]));
                continue;
            }
            for (var current = first; current < last; current++)
            {
                var text = string.Join(' ', Enumerable.Range(first, last - first)
                    .Select(i => i == current ? $@"{highlight}{words[i]}{{\r}}" : words[i]));
                AppendEvent(sb, offset + marks[current], offset + marks[current + 1], text);
            }
        }
    }

    private static void AppendEvent(StringBuilder sb, double startFrame, double endFrame, string text) =>
        sb.Append(CultureInfo.InvariantCulture, $"Dialogue: 0,{Time(startFrame)},{Time(endFrame)},Main,,0,0,0,,{text}\n");

    private static string Time(double frame)
    {
        var cs = (long)Math.Round(frame * 100 / EditPlanner.Fps);
        return string.Create(CultureInfo.InvariantCulture, $"{cs / 360000}:{cs / 6000 % 60:00}:{cs / 100 % 60:00}.{cs % 100:00}");
    }

    /// <summary>Bỏ ký tự điều khiển của ASS để chữ người dùng không thành lệnh định dạng.</summary>
    private static string Clean(string word) => word.Replace("{", "").Replace("}", "").Replace("\\", "");
}
