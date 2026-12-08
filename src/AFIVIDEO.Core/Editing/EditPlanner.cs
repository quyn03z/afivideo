using AFIVIDEO.Core.Models;

namespace AFIVIDEO.Core.Editing;

/// <summary>Một cảnh trên timeline. Frames là phần hiển thị; TotalFrames gồm cả phần dư cho chuyển cảnh.</summary>
public sealed record Shot(MediaClip Clip, double SourceStart, int Frames, int TotalFrames, double Zoom, bool ZoomIn, string? TransitionOut);

/// <summary>Chọn clip và chia cảnh theo thời lượng giọng đọc. Cùng seed cho cùng kết quả.</summary>
public static class EditPlanner
{
    public const int Fps = 30;
    public const int TransitionFrames = 8;
    private const int MinShot = 36;    // 1,2 giây
    private const int MaxShot = 105;   // 3,5 giây
    private const int TargetShot = 75; // 2,5 giây

    private static readonly double[] ZoomLevels = [1.0, 1.14, 1.28];
    private static readonly string[] RandomTransitions = ["fade", "slideleft", "circleopen", "pixelize", "fadeblack", "zoomin"];

    public static IReadOnlyList<Shot> Plan(IReadOnlyList<int> sentenceFrames, IReadOnlyList<MediaClip> clips,
        RenderConfig config, bool useBaskets, int seed)
    {
        var usable = clips.Where(c => c.Duration >= 0.5).ToList();
        if (usable.Count == 0)
            throw new InvalidOperationException("Không có clip nào dùng được.");

        var random = new Random(seed);
        var variety = Math.Clamp(config.Variety, 0, 100) / 100.0;
        var lengths = SplitLengths(sentenceFrames);
        var total = lengths.Sum();
        var used = usable.ToDictionary(c => c, _ => 0);
        var shots = new List<Shot>();
        MediaClip? previous = null;
        var previousZoom = -1;
        var position = 0;

        for (var i = 0; i < lengths.Count; i++)
        {
            var length = lengths[i];
            var isLast = i == lengths.Count - 1;
            var transition = isLast ? null : PickTransition(config.Transition, random);
            var need = length + (transition is null ? 0 : TransitionFrames);

            var pool = useBaskets ? Basket(usable, position, length, total) : usable;
            var clip = PickClip(pool, used, previous, need, variety, random);
            used[clip]++;

            var slack = Math.Max(0, clip.Duration - (double)need / Fps);
            var start = clip.Start + slack * variety * random.NextDouble();
            var zoom = PickZoom(previousZoom, random);

            shots.Add(new Shot(clip, start, length, need, ZoomLevels[zoom], random.Next(2) == 0, transition));
            previous = clip;
            previousZoom = zoom;
            position += length;
        }
        return shots;
    }

    /// <summary>Gộp câu quá ngắn, chia câu quá dài; tổng số frame luôn giữ nguyên.</summary>
    internal static List<int> SplitLengths(IReadOnlyList<int> sentenceFrames)
    {
        var merged = new List<int>();
        var carry = 0;
        foreach (var frames in sentenceFrames)
        {
            carry += frames;
            if (carry < MinShot)
                continue;
            merged.Add(carry);
            carry = 0;
        }
        if (carry > 0)
        {
            if (merged.Count == 0) merged.Add(carry);
            else merged[^1] += carry;
        }

        var result = new List<int>();
        foreach (var length in merged)
        {
            var parts = length <= MaxShot ? 1 : (int)Math.Ceiling((double)length / TargetShot);
            for (var p = 0; p < parts; p++)
                result.Add(length * (p + 1) / parts - length * p / parts);
        }
        return result;
    }

    private static List<MediaClip> Basket(List<MediaClip> clips, int position, int length, int total)
    {
        var role = position < 3 * Fps ? ClipRole.Hook
            : position + length > total - 3 * Fps ? ClipRole.Cta
            : ClipRole.Body;
        var exact = clips.Where(c => c.Role == role).ToList();
        if (exact.Count > 0)
            return exact;
        var general = clips.Where(c => c.Role is ClipRole.Raw or ClipRole.ARoll or ClipRole.BRoll).ToList();
        return general.Count > 0 ? general : clips;
    }

    private static MediaClip PickClip(List<MediaClip> pool, Dictionary<MediaClip, int> used, MediaClip? previous,
        int needFrames, double variety, Random random)
    {
        var need = (double)needFrames / Fps;
        IEnumerable<MediaClip> candidates = pool;
        if (previous is not null && pool.Any(c => c.Path != previous.Path))
            candidates = candidates.Where(c => c.Path != previous.Path);
        else if (previous is not null && pool.Any(c => c != previous))
            candidates = candidates.Where(c => c != previous);

        var list = candidates.ToList();
        var longEnough = list.Where(c => c.Duration >= need).ToList();
        if (longEnough.Count > 0)
            list = longEnough;
        else
        {
            var longest = list.Max(c => c.Duration);
            list = list.Where(c => c.Duration >= longest - 0.01).ToList();
        }

        var least = list.Min(c => used[c]);
        list = list.Where(c => used[c] == least).ToList();
        var choices = 1 + (int)Math.Round(variety * (list.Count - 1));
        return list[random.Next(choices)];
    }

    private static int PickZoom(int previous, Random random)
    {
        var next = random.Next(ZoomLevels.Length - (previous < 0 ? 0 : 1));
        return previous >= 0 && next >= previous ? next + 1 : next;
    }

    private static string? PickTransition(TransitionMode mode, Random random) => mode switch
    {
        TransitionMode.Random => RandomTransitions[random.Next(RandomTransitions.Length)],
        TransitionMode.Fade => "fade",
        TransitionMode.Slide => "slideleft",
        TransitionMode.Zoom => "zoomin",
        TransitionMode.Circle => "circleopen",
        TransitionMode.Pixelize => "pixelize",
        TransitionMode.FadeBlack => "fadeblack",
        _ => null,
    };
}
