using System.Globalization;
using System.Text.RegularExpressions;
using AFIVIDEO.Core.Models;

namespace AFIVIDEO.Core.Editing;

/// <summary>Một lần phát hiệu ứng âm thanh tại khung hình <see cref="Frame"/> của video.</summary>
public sealed record SfxCue(SoundEffect Sound, int Frame, double Gain);

/// <summary>
/// Tự chọn chỗ chèn hiệu ứng âm thanh theo lời đọc và điểm cắt cảnh:
/// câu mở đầu → gây chú ý, nhắc giá/ưu đãi → tiếng tiền, kêu gọi bấm mua → click,
/// từ nhấn mạnh → pop, chuyển cảnh → whoosh, cuối video → chốt đơn.
/// Mốc của mỗi ứng viên là lúc tiếng phải kêu rõ nhất; cue được lùi sớm theo
/// <see cref="SoundEffect.HitSeconds"/> để đỉnh của sound rơi đúng chữ/điểm cắt.
/// Cùng seed cho cùng kết quả.
/// </summary>
public static partial class SfxPlanner
{
    /// <summary>Hai hiệu ứng cách nhau ít nhất 1 giây để không bị dồn.</summary>
    private const int MinGap = 30;

    /// <summary>Tối đa trung bình 1 hiệu ứng mỗi 2,5 giây.</summary>
    private const int FramesPerCue = 75;

    // Thứ tự thay thế khi người dùng không chọn sound nào của nhóm cần dùng.
    private static readonly Dictionary<SfxCategory, SfxCategory[]> Fallback = new()
    {
        [SfxCategory.Ding] = [SfxCategory.Ding, SfxCategory.Pop],
        [SfxCategory.Money] = [SfxCategory.Money, SfxCategory.Ding, SfxCategory.Pop],
        [SfxCategory.Click] = [SfxCategory.Click, SfxCategory.Pop],
        [SfxCategory.Success] = [SfxCategory.Success, SfxCategory.Ding],
        [SfxCategory.Pop] = [SfxCategory.Pop, SfxCategory.Click],
        [SfxCategory.Whoosh] = [SfxCategory.Whoosh],
    };

    /// <summary>Whoosh từ độ dài này trở lên hợp với chuyển cảnh mềm, ngắn hơn hợp với cắt cứng.</summary>
    private const double LongWhoosh = 0.4;

    private enum Length { Any, Short, Long }

    private sealed record Candidate(int Frame, SfxCategory Category, int Priority, Length Prefer = Length.Any);

    public static IReadOnlyList<SfxCue> Plan(IReadOnlyList<TimedSentence> sentences, IReadOnlyList<Shot> shots,
        IReadOnlyList<SoundEffect> sounds, double volume, int seed)
    {
        var total = sentences.Sum(s => s.Frames);
        if (sounds.Count == 0 || total <= 0 || volume <= 0)
            return [];

        var candidates = new List<Candidate>();
        var offset = 0;
        for (var i = 0; i < sentences.Count; i++)
        {
            var sentence = sentences[i];
            var words = sentence.Text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            var marks = WordMarks(words, sentence.Frames);
            var lower = words.Select(w => w.ToLower(CultureInfo.GetCultureInfo("vi-VN"))).ToArray();

            if (i == 0)
                candidates.Add(new(0, SfxCategory.Ding, 5));
            AddKeyword(candidates, lower, marks, offset, Money(), SfxCategory.Money, 4);
            AddKeyword(candidates, lower, marks, offset, CallToAction(), SfxCategory.Click, 4);
            AddKeyword(candidates, lower, marks, offset, Emphasis(), SfxCategory.Pop, 2);
            if (i > 0 && sentence.Text.TrimEnd().EndsWith('!'))
                candidates.Add(new(offset, SfxCategory.Pop, 2));
            offset += sentence.Frames;
        }
        // Âm chốt đơn ở cuối video, kết thúc trước khung cuối một chút.
        if (sentences.Count > 1)
            candidates.Add(new(Math.Max(0, total - 24), SfxCategory.Success, 3));

        // Whoosh đúng điểm cắt: cắt cứng dùng tiếng vụt ngắn, chuyển cảnh mềm dùng tiếng gió dài
        // và đặt đỉnh vào giữa đoạn chuyển.
        var position = 0;
        for (var i = 0; i + 1 < shots.Count; i++)
        {
            position += shots[i].Frames;
            var soft = shots[i].TransitionOut is not null;
            candidates.Add(soft
                ? new(position + EditPlanner.TransitionFrames / 2, SfxCategory.Whoosh, 2, Length.Long)
                : new(position, SfxCategory.Whoosh, 1, Length.Short));
        }

        var random = new Random(seed);
        var byCategory = sounds.GroupBy(s => s.Category).ToDictionary(g => g.Key, g => g.ToList());
        var limit = Math.Max(2, total / FramesPerCue);
        var accepted = new List<SfxCue>();
        var hits = new List<int>(); // mốc kêu rõ của các cue đã nhận, để giữ khoảng cách
        SoundEffect? last = null;
        foreach (var candidate in candidates.OrderByDescending(c => c.Priority).ThenBy(c => c.Frame))
        {
            if (accepted.Count >= limit || candidate.Frame >= total - 6)
                continue;
            if (hits.Any(h => Math.Abs(h - candidate.Frame) < MinGap))
                continue;
            var pool = Fallback[candidate.Category].Select(c => byCategory.GetValueOrDefault(c)).FirstOrDefault(p => p is { Count: > 0 });
            if (pool is null)
                continue;
            var fitting = candidate.Prefer switch
            {
                Length.Long => pool.Where(s => s.DurationSeconds >= LongWhoosh).ToList(),
                Length.Short => pool.Where(s => s.DurationSeconds < LongWhoosh).ToList(),
                _ => pool,
            };
            if (fitting.Count == 0)
                fitting = pool;
            var choices = fitting.Count > 1 ? fitting.Where(s => s != last).ToList() : fitting;
            var sound = choices[random.Next(choices.Count)];
            last = sound;
            // Whoosh nhẹ hơn để không lấn giọng đọc.
            var gain = volume * (sound.Category == SfxCategory.Whoosh ? 0.75 : 1.0);
            var start = candidate.Frame - (int)Math.Round(sound.HitSeconds * EditPlanner.Fps);
            // Âm chốt đơn phải kêu trọn trước khi video hết.
            if (candidate.Category == SfxCategory.Success)
                start = Math.Min(start, total - 2 - (int)Math.Ceiling(sound.DurationSeconds * EditPlanner.Fps));
            accepted.Add(new SfxCue(sound, Math.Max(0, start), gain));
            hits.Add(candidate.Frame);
        }
        return [.. accepted.OrderBy(c => c.Frame)];
    }

    /// <summary>Mốc bắt đầu từng từ, ước lượng theo độ dài chữ như phụ đề.</summary>
    private static double[] WordMarks(string[] words, int frames)
    {
        var marks = new double[words.Length + 1];
        double totalWeight = words.Sum(w => w.Length + 2);
        for (var i = 0; i < words.Length; i++)
            marks[i + 1] = marks[i] + (words[i].Length + 2) / Math.Max(1, totalWeight) * frames;
        return marks;
    }

    private static void AddKeyword(List<Candidate> list, string[] words, double[] marks, int offset, Regex pattern,
        SfxCategory category, int priority)
    {
        // Ghép cả cụm hai từ để bắt được "giỏ hàng", "chỉ còn"...
        for (var i = 0; i < words.Length; i++)
        {
            var single = words[i];
            var pair = i + 1 < words.Length ? single + " " + words[i + 1] : single;
            if (pattern.IsMatch(single) || pattern.IsMatch(pair))
            {
                list.Add(new(offset + (int)marks[i], category, priority));
                return; // mỗi câu chỉ một lần cho mỗi nhóm
            }
        }
    }

    [GeneratedRegex(@"^(giá|giảm|sale|rẻ|ưu đãi|voucher|freeship|khuyến mãi|deal|chỉ còn|chỉ có|tặng|miễn phí)\b|\d+([.,]\d+)?\s*(k|đ|nghìn|ngàn|triệu)\b|\d+\s*%", RegexOptions.CultureInvariant)]
    private static partial Regex Money();

    [GeneratedRegex(@"^(bấm|nhấn|giỏ hàng|đặt ngay|đặt hàng|mua ngay|chốt|inbox|link|ghé|săn ngay|click)\b", RegexOptions.CultureInvariant)]
    private static partial Regex CallToAction();

    [GeneratedRegex(@"^(siêu|cực|quá|wow|bất ngờ|đặc biệt|nhất|hot|xịn|thật sự|cực kỳ|đỉnh)\b", RegexOptions.CultureInvariant)]
    private static partial Regex Emphasis();
}
