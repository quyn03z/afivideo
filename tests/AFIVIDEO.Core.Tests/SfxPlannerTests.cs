using AFIVIDEO.Core.Editing;
using AFIVIDEO.Core.Models;

namespace AFIVIDEO.Core.Tests;

public class SfxPlannerTests
{
    private static readonly SoundEffect[] All =
    [
        new("w", "w", SfxCategory.Whoosh, "w.wav", false), new("p", "p", SfxCategory.Pop, "p.wav", false),
        new("d", "d", SfxCategory.Ding, "d.wav", false), new("m", "m", SfxCategory.Money, "m.wav", false),
        new("c", "c", SfxCategory.Click, "c.wav", false), new("s", "s", SfxCategory.Success, "s.wav", false),
    ];

    private static readonly TimedSentence[] Script =
    [
        new("Bạn đã thử chai xịt lạnh này chưa?", 90),
        new("Dùng một lần là hết đau cơ, cực kỳ tiện khi đá bóng.", 120),
        new("Giá chỉ còn 99k hôm nay thôi.", 90),
        new("Bấm vào giỏ hàng để mua ngay nhé!", 90),
    ];

    private static List<Shot> Shots(params int[] frames) =>
        [.. frames.Select((f, i) => new Shot(new MediaClip { Path = $"c{i}" }, 0, f, f + 8, 1, true, i == frames.Length - 1 ? null : "fade"))];

    [Fact]
    public void Plan_PlacesSoundsWhereScriptAsks()
    {
        var cues = SfxPlanner.Plan(Script, Shots(100, 100, 100, 90), All, 0.35, 1);
        var at = cues.ToDictionary(c => c.Frame, c => c.Sound.Category);

        Assert.Equal(SfxCategory.Ding, at[0]);                                       // câu mở đầu
        Assert.Contains(cues, c => c.Sound.Category == SfxCategory.Money && c.Frame is >= 210 and < 300);
        Assert.Contains(cues, c => c.Sound.Category == SfxCategory.Click && c.Frame is >= 300 and < 390);
        Assert.Contains(cues, c => c.Sound.Category == SfxCategory.Success && c.Frame > 330);
        // Không dồn: cách nhau ít nhất 1 giây, không vượt cuối video.
        Assert.All(cues.Zip(cues.Skip(1)), p => Assert.True(p.Second.Frame - p.First.Frame >= 30));
        Assert.All(cues, c => Assert.InRange(c.Frame, 0, 389));
    }

    [Fact]
    public void Plan_UsesOnlyGivenSounds_WithFallback()
    {
        var onlyPop = All.Where(s => s.Category == SfxCategory.Pop).ToList();
        var cues = SfxPlanner.Plan(Script, Shots(200, 190), onlyPop, 0.35, 3);
        Assert.NotEmpty(cues);
        Assert.All(cues, c => Assert.Equal("p", c.Sound.Id));
    }

    [Fact]
    public void Plan_IsEmpty_WhenNothingToUse()
    {
        Assert.Empty(SfxPlanner.Plan(Script, Shots(390), [], 0.35, 1));
        Assert.Empty(SfxPlanner.Plan(Script, Shots(390), All, 0, 1));
        Assert.Empty(SfxPlanner.Plan(Script, Shots(390), All.Where(s => s.Category == SfxCategory.Whoosh).ToList(), 0.35, 1));
    }

    [Fact]
    public void Plan_IsStablePerSeed_AndWhooshIsQuieter()
    {
        string Key(int seed) => string.Join("|", SfxPlanner.Plan(Script, Shots(60, 60, 60, 60, 60, 90), All, 0.4, seed).Select(c => $"{c.Frame}:{c.Sound.Id}"));
        Assert.Equal(Key(7), Key(7));
        var cues = SfxPlanner.Plan(Script, Shots(60, 60, 60, 60, 60, 90), All, 0.4, 7);
        Assert.All(cues.Where(c => c.Sound.Category == SfxCategory.Whoosh), c => Assert.Equal(0.3, c.Gain, 3));
    }

    [Theory]
    [InlineData("Nặng 2 kg thôi", false)]
    [InlineData("Chỉ 199.000đ một chai", true)]
    [InlineData("Giảm 50% hôm nay", true)]
    [InlineData("Mua 2 tặng 1", true)]
    public void Plan_DetectsPriceWords(string sentence, bool expected)
    {
        var cues = SfxPlanner.Plan([new("Mở đầu thật hay nhé.", 60), new(sentence, 90)], Shots(150), All, 0.35, 1);
        Assert.Equal(expected, cues.Any(c => c.Sound.Category == SfxCategory.Money));
    }

    [Fact]
    public void Plan_AlignsSoundPeak_OnKeyword()
    {
        // "Tiền rơi" lăn 0,5 s rồi mới chạm đất: cue phải bắt đầu sớm 15 khung để tiếng chạm đúng chữ "giá".
        SoundEffect[] sounds = [new("m", "m", SfxCategory.Money, "m.wav", false, HitSeconds: 0.5, DurationSeconds: 0.8)];
        var cues = SfxPlanner.Plan([new("Mở đầu thật hay nhé.", 60), new("Giá chỉ còn 99k.", 90)], Shots(150), sounds, 0.35, 1);
        var money = Assert.Single(cues, c => c.Frame > 0);
        Assert.Equal(60 - 15, money.Frame);
    }

    [Fact]
    public void Plan_PicksLongWhooshForSoftTransition_ShortForHardCut()
    {
        SoundEffect[] sounds =
        [
            new("short", "s", SfxCategory.Whoosh, "s.wav", false, 0.03, 0.16),
            new("long", "l", SfxCategory.Whoosh, "l.wav", false, 0.3, 1.0),
        ];
        List<Shot> shots =
        [
            new(new MediaClip { Path = "a" }, 0, 100, 108, 1, true, "fade"),
            new(new MediaClip { Path = "b" }, 0, 100, 100, 1, true, null),
            new(new MediaClip { Path = "c" }, 0, 100, 100, 1, true, null),
        ];
        TimedSentence[] script = [new("Một câu bình thường", 150), new("Thêm câu nữa", 150)];
        var cues = SfxPlanner.Plan(script, shots, sounds, 0.35, 5);

        // Chuyển mềm ở 100..108: đỉnh tiếng gió (0,3 s = 9 khung) rơi vào giữa, khung 104.
        Assert.Contains(cues, c => c.Sound.Id == "long" && c.Frame == 104 - 9);
        // Cắt cứng ở 200: tiếng vụt ngắn, đỉnh 0,03 s ≈ 1 khung.
        Assert.Contains(cues, c => c.Sound.Id == "short" && c.Frame == 199);
    }

    [Fact]
    public void Plan_SuccessSound_EndsBeforeVideoEnds()
    {
        SoundEffect[] sounds = [new("s", "s", SfxCategory.Success, "s.wav", false, 0.1, 1.5)];
        var cues = SfxPlanner.Plan(Script, Shots(390), sounds, 0.35, 1);
        var success = Assert.Single(cues);
        Assert.True(success.Frame + 45 <= 390);
    }
}
