using AFIVIDEO.Core.Editing;
using AFIVIDEO.Core.Models;

namespace AFIVIDEO.Core.Tests;

public class StickerPlannerTests
{
    private static readonly TimedSentence[] Script = [new("Mở đầu.", 120), new("Thân bài.", 150), new("Bấm giỏ hàng mua ngay!", 90)];

    [Fact]
    public void Cta_StartsAtLastSentence_AndLastsAtLeast2_5Seconds()
    {
        var plan = StickerPlanner.Plan(new RenderConfig(), Script, "a.png", 300, 300);
        Assert.Equal(270, plan.StartFrame);
        Assert.Equal(360, plan.EndFrame);

        var shortEnd = StickerPlanner.Plan(new RenderConfig(), [new("Một.", 200), new("Hai!", 30)], "a.png", 300, 300);
        Assert.Equal(230 - 75, shortEnd.StartFrame);

        var always = StickerPlanner.Plan(new RenderConfig { StickerTiming = StickerTiming.Always }, Script, "a.png", 300, 300);
        Assert.Equal(0, always.StartFrame);
    }

    [Theory]
    [InlineData(StickerDirection.Down, 0, 0, 1)]
    [InlineData(StickerDirection.DownLeft, 45, -0.7071, 0.7071)]
    [InlineData(StickerDirection.Left, 90, -1, 0)]
    [InlineData(StickerDirection.Right, -90, 1, 0)]
    public void Direction_SetsRotationAndBounceVector(StickerDirection direction, double degrees, double dx, double dy)
    {
        var plan = StickerPlanner.Plan(new RenderConfig { StickerDirection = direction }, Script, "a.png", 300, 300);
        Assert.Equal(degrees, plan.Angle * 180 / Math.PI, 3);
        Assert.Equal(dx, plan.DirX, 3);
        Assert.Equal(dy, plan.DirY, 3);
    }

    [Fact]
    public void Size_ScalesByArea_EvenPixels_AndPositionIsPercent()
    {
        var wide = StickerPlanner.Plan(new RenderConfig { StickerSize = 200, StickerX = 50, StickerY = 25 }, Script, "a.png", 800, 200);
        Assert.Equal(400, wide.Width);
        Assert.Equal(100, wide.Height);
        Assert.Equal(540, wide.CenterX);
        Assert.Equal(480, wide.CenterY);
    }
}
