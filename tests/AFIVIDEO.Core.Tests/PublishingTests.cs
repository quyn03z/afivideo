using AFIVIDEO.Core.Models;
using AFIVIDEO.Core.Publishing;

namespace AFIVIDEO.Core.Tests;

public class PublishingTests
{
    // Thứ Sáu 04/12/2026 14:10 giờ Việt Nam.
    private static readonly DateTimeOffset Now = new(2026, 12, 4, 14, 10, 0, TimeSpan.FromHours(7));

    [Theory]
    [InlineData("Lên lịch đăng cho tôi mỗi video cách nhau 15 phút", 15)]
    [InlineData("len lich moi video cach nhau 15p", 15)]
    [InlineData("đăng mỗi 2 tiếng", 120)]
    [InlineData("cách nhau 1 tiếng rưỡi", 90)]
    [InlineData("cách nhau nửa tiếng", 30)]
    [InlineData("mỗi 45 phút một video", 45)]
    public void Command_ReadsInterval(string text, int minutes)
    {
        Assert.Equal(TimeSpan.FromMinutes(minutes), ScheduleCommand.Parse(text, Now).Interval);
    }

    [Theory]
    [InlineData("bắt đầu lúc 20h", 4, 20, 0)]
    [InlineData("từ 20:30", 4, 20, 30)]
    [InlineData("lúc 8 giờ tối", 4, 20, 0)]
    [InlineData("bắt đầu 9h sáng", 5, 9, 0)]        // 9h sáng hôm nay đã qua → ngày mai
    [InlineData("từ 8h sáng mai", 5, 8, 0)]
    [InlineData("lúc 7h rưỡi tối", 4, 19, 30)]
    public void Command_ReadsStart(string text, int day, int hour, int minute)
    {
        var start = ScheduleCommand.Parse(text, Now).Start;
        Assert.Equal(new DateTimeOffset(2026, 12, day, hour, minute, 0, Now.Offset), start);
    }

    [Fact]
    public void Command_FullSentence()
    {
        var r = ScheduleCommand.Parse("Đăng 5 video, mỗi video cách nhau 15 phút, bắt đầu lúc 20h", Now);
        Assert.Equal(TimeSpan.FromMinutes(15), r.Interval);
        Assert.Equal(new DateTimeOffset(2026, 12, 4, 20, 0, 0, Now.Offset), r.Start);
        Assert.Equal(5, r.Count);
    }

    [Fact]
    public void Command_PostNow_AndIgnoresUnknownText()
    {
        Assert.Equal(Now, ScheduleCommand.Parse("đăng ngay bây giờ, cách 10 phút", Now).Start);
        Assert.Equal(Now.AddDays(1), ScheduleCommand.Parse("đăng ngày mai", Now).Start);
        Assert.Equal(new ScheduleRequest(null, null, null), ScheduleCommand.Parse("xin chào", Now));
        // "mỗi video" không phải số lượng; "15 phút" không phải giờ bắt đầu.
        var r = ScheduleCommand.Parse("mỗi video cách nhau 15 phút", Now);
        Assert.Null(r.Count);
        Assert.Null(r.Start);
    }

    [Fact]
    public void Planner_SpacesPostsEvenly_AndCountsPerDay()
    {
        var times = PostPlanner.Times(4, Now, TimeSpan.FromMinutes(15));
        Assert.Equal([Now, Now.AddMinutes(15), Now.AddMinutes(30), Now.AddMinutes(45)], times);
        Assert.Equal(Now.AddMinutes(1), PostPlanner.Times(2, Now, TimeSpan.Zero)[1]); // tối thiểu 1 phút

        Assert.Equal(16, PostPlanner.MaxPerDay(PostPlanner.Times(16, Now, TimeSpan.FromMinutes(15))));
        Assert.Equal(12, PostPlanner.MaxPerDay(PostPlanner.Times(24, Now, TimeSpan.FromHours(2))));
    }

    [Fact]
    public void Reflow_ShiftsMissedPosts_KeepingGaps()
    {
        List<ScheduledPost> posts =
        [
            new() { ScheduledAt = Now.AddHours(-2) },
            new() { ScheduledAt = Now.AddHours(-2).AddMinutes(15) },
            new() { ScheduledAt = Now.AddHours(-3), Status = PostStatus.Posted },
        ];
        Assert.True(PostPlanner.Reflow(posts, Now));
        Assert.Equal(Now.AddMinutes(1), posts[0].ScheduledAt);
        Assert.Equal(Now.AddMinutes(16), posts[1].ScheduledAt);
        Assert.Equal(Now.AddHours(-3), posts[2].ScheduledAt);
        Assert.False(PostPlanner.Reflow(posts, Now)); // đã đúng giờ thì không dời nữa
    }

    private static readonly ShowcaseProduct[] Showcase =
    [
        new("1", "Áo Thun Unisex Premium Cotton 100% Form Rộng"),
        new("2", "Chai Xịt Lạnh Giảm Đau Cơ Thể Thao 200ml"),
        new("3", "Nồi Chiên Không Dầu 5L Chống Dính"),
    ];

    [Theory]
    [InlineData("Áo thun Unisex Premium", "1")]
    [InlineData("chai xit lanh", "2")]
    [InlineData("Nồi chiên không dầu", "3")]
    [InlineData("Máy hút bụi cầm tay", null)]
    [InlineData("", null)]
    public void Matcher_PicksProductAdvertised(string name, string? expected)
    {
        Assert.Equal(expected, ProductMatcher.Best(name, Showcase)?.Product.Id);
    }

    [Fact]
    public void Caption_UsesHookAndHashtags()
    {
        var caption = CaptionBuilder.Build("Chai xịt lạnh", "Bạn đã thử chai xịt lạnh này chưa? Dùng là hết đau.");
        Assert.StartsWith("Bạn đã thử chai xịt lạnh này chưa?", caption);
        Assert.Contains("Bấm giỏ hàng để mua Chai xịt lạnh", caption);
        Assert.Contains("#chaixitlanh", caption);
        Assert.Contains("#tiktokshop", caption);
    }

    [Fact]
    public void Caption_UsesCustomTextAndHashtags()
    {
        var caption = CaptionBuilder.Build("Chai xịt lạnh", "Câu kịch bản.", "Mát lạnh tức thì!", "xitlanh, #review  #XitLanh");
        Assert.Equal("Mát lạnh tức thì!\n#xitlanh #review", caption);
    }

    [Fact]
    public void Caption_FillsMissingPartAutomatically()
    {
        var onlyTags = CaptionBuilder.Build("Chai xịt lạnh", "Câu kịch bản.", "  ", "#mua1tang1");
        Assert.StartsWith("Câu kịch bản.\n🛒 Bấm giỏ hàng", onlyTags);
        Assert.EndsWith("\n#mua1tang1", onlyTags);
        Assert.DoesNotContain("#tiktokshop", onlyTags);

        var onlyText = CaptionBuilder.Build("Chai xịt lạnh", "Câu kịch bản.", "Nội dung riêng", null);
        Assert.Equal("Nội dung riêng\n" + CaptionBuilder.DefaultTags("Chai xịt lạnh"), onlyText);
    }

    [Fact]
    public void FacebookCaption_KeepsLinkWithCustomText()
    {
        var caption = CaptionBuilder.BuildFacebook("Hub", "Câu một.", "https://s.shopee.vn/abc", postText: "Hub xịn", hashtags: "hub");
        Assert.StartsWith("Hub xịn\n🛒 Mua Hub tại đây 👉 https://s.shopee.vn/abc", caption);
        Assert.EndsWith("#hub", caption);
    }
}
