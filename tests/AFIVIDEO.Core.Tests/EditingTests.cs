using AFIVIDEO.Core.Editing;
using AFIVIDEO.Core.Models;

namespace AFIVIDEO.Core.Tests;

public class EditingTests
{
    private static List<MediaClip> Clips(int n, double duration = 9) =>
        [.. Enumerable.Range(0, n).Select(i => new MediaClip { Path = $"c{i}.mp4", Duration = duration })];

    [Theory]
    [InlineData(new[] { 10, 20, 300, 5 })]
    [InlineData(new[] { 7 })]
    [InlineData(new[] { 106, 91, 45, 30, 500 })]
    public void Plan_KeepsTotalFrames(int[] sentences)
    {
        var shots = EditPlanner.Plan(sentences, Clips(5), new RenderConfig(), false, 1);
        Assert.Equal(sentences.Sum(), shots.Sum(s => s.Frames));
        Assert.Null(shots[^1].TransitionOut);
    }

    [Fact]
    public void Plan_NeverRepeatsClipOrFramingBackToBack_AndStaysInsideSource()
    {
        for (var seed = 0; seed < 50; seed++)
        {
            var shots = EditPlanner.Plan([90, 200, 150, 300, 60, 120], Clips(4), new RenderConfig { Variety = 100 }, false, seed);
            foreach (var (a, b) in shots.Zip(shots.Skip(1)))
            {
                Assert.NotEqual(a.Clip.Path, b.Clip.Path);
                Assert.NotEqual(a.Zoom, b.Zoom);
            }
            Assert.All(shots, s => Assert.True(s.SourceStart + s.TotalFrames / 30.0 <= s.Clip.Start + s.Clip.Duration + 1e-6));
        }
    }

    [Fact]
    public void Plan_SameSeedIsStable_DifferentSeedDiffers()
    {
        string Key(int seed) => string.Join("|", EditPlanner.Plan([300, 300], Clips(8), new RenderConfig(), false, seed).Select(s => s.Clip.Path + s.SourceStart));
        Assert.Equal(Key(3), Key(3));
        Assert.NotEqual(Key(3), Key(4));
    }

    [Fact]
    public void Plan_UsesBasketsByPosition()
    {
        var clips = Clips(3);
        clips[0].Role = ClipRole.Hook; clips[1].Role = ClipRole.Body; clips[2].Role = ClipRole.Cta;
        var shots = EditPlanner.Plan([90, 90, 90, 90], clips, new RenderConfig(), true, 1);
        Assert.Equal(ClipRole.Hook, shots[0].Clip.Role);
        Assert.Equal(ClipRole.Body, shots[1].Clip.Role);
        Assert.Equal(ClipRole.Cta, shots[^1].Clip.Role);
    }

    [Fact]
    public void Plan_WorksWithSingleShortClip() =>
        Assert.NotEmpty(EditPlanner.Plan([200], Clips(1, 1.0), new RenderConfig(), false, 1));

    [Fact]
    public void Sentences_KeepNumbers_AndMergeShortOnes() =>
        Assert.Equal(["Máy 10.000Pa rất khỏe. Mua ngay!", "Bảo hành 12 tháng nha"],
            ScriptText.Sentences("Máy 10.000Pa rất khỏe. Mua ngay!\n\nBảo hành 12   tháng nha"));

    [Fact]
    public void Subtitles_StripAssCommands_AndEndAtLastFrame()
    {
        var ass = SubtitleBuilder.Build([new(@"xin {\pos(0,0)} chào", 30), new("hết phim rồi", 45)], SubtitleStyle.Viral);
        Assert.DoesNotContain(@"\pos", ass, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("0:00:02.50", ass);
    }

    [Fact]
    public void Migrate_KeepsOldScriptAndProductText()
    {
        var p = new Project { SchemaVersion = 1, Script = [new() { Text = "Câu một." }, new() { Text = "Câu hai." }] };
        p.Product.Price = "199K"; p.Product.Highlights = "Mát lạnh";
        p.Migrate();
        Assert.Equal("Câu một.\nCâu hai.", Assert.Single(p.Scripts).Text);
        Assert.Equal("Mát lạnh\nGiá: 199K", p.Product.Info);
        Assert.Equal(2, p.SchemaVersion);
    }

    [Fact]
    public void RenderConfig_Clone_IsIndependent()
    {
        var original = new RenderConfig { Voice = "Trúc Ly", VideoCount = 7, StickerX = 42, SfxSelected = ["pop-bat"] };
        var copy = original.Clone();
        Assert.Equal("Trúc Ly", copy.Voice);
        Assert.Equal(7, copy.VideoCount);
        Assert.Equal(42, copy.StickerX);
        copy.SfxSelected.Add("tien-roi");
        copy.Voice = "Mai Anh";
        Assert.Equal(["pop-bat"], original.SfxSelected);
        Assert.Equal("Trúc Ly", original.Voice);
    }
}
