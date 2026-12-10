using AFIVIDEO.Core.Models;
using AFIVIDEO.Infrastructure.Processes;
using AFIVIDEO.Infrastructure.Storage;

namespace AFIVIDEO.Infrastructure.Tests;

/// <summary>Thống kê công thức / video đã xào và dọn video cũ.</summary>
public sealed class RenderLibraryTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "AFI stats " + Guid.NewGuid().ToString("N")[..8]);
    private readonly AppPaths _paths;

    public RenderLibraryTests()
    {
        Environment.SetEnvironmentVariable("AFIVIDEO_DEPS", new AppPaths().Dependencies);
        _paths = new AppPaths(_root);
    }

    public void Dispose()
    {
        if (Directory.Exists(_root))
            Directory.Delete(_root, true);
    }

    private static string Video(string folder, string name, DateTime at, int bytes = 1000)
    {
        Directory.CreateDirectory(folder);
        var file = Path.Combine(folder, name);
        File.WriteAllBytes(file, new byte[bytes]);
        File.WriteAllText(Path.ChangeExtension(file, ".json"), "{}");
        File.SetLastWriteTime(file, at);
        return file;
    }

    [Fact]
    public async Task VideoScanner_UsesCurrentProductName_OverNameSavedAtRender()
    {
        var repo = new JsonProjectRepository(_paths);
        var project = new Project { Name = "Phục hồi nhựa" };
        project.Product.Name = "Dung dịch phục hồi nhựa";
        await repo.SaveAsync(project);
        var file = Video(_paths.Renders(project.Id), "v.mp4", DateTime.Now);
        File.WriteAllText(Path.ChangeExtension(file, ".json"),
            System.Text.Json.JsonSerializer.Serialize(new RenderInfo(project.Id, project.Name, "Chai Dưỡng Đồ Nhựa", Guid.Empty, "Kịch bản")));

        var video = (await new AFIVIDEO.Infrastructure.Publishing.VideoScanner(_paths, repo).ScanAsync(default)).Single();
        Assert.Equal("Dung dịch phục hồi nhựa", video.ProductName);
        Assert.Equal("Kịch bản", video.ScriptText);
    }

    [Fact]
    public async Task Scan_CountsProjectsScriptsAndVideos_ThenCleanupKeepsRecentAndPending()
    {
        var repo = new JsonProjectRepository(_paths);
        var a = new Project { Name = "Xịt lạnh", Clips = [new MediaClip(), new MediaClip()], Scripts = [new() { Text = "Một" }, new() { Text = " " }] };
        var b = new Project { Name = "Trống" };
        await repo.SaveAsync(a);
        await repo.SaveAsync(b);
        var now = DateTime.Now;
        var today = Video(_paths.Renders(a.Id), "v-today.mp4", now.AddMinutes(-1));
        var old = Video(_paths.Renders(a.Id), "v-old.mp4", now.AddDays(-10), 5000);
        var pending = Video(_paths.Renders(a.Id), "v-pending.mp4", now.AddDays(-40));

        var library = new RenderLibrary(_paths, repo);
        var stats = await library.ScanAsync(default);

        Assert.Equal(2, stats.Count);
        var sa = stats.Single(s => s.Id == a.Id);
        Assert.Equal((2, 1, 3), (sa.Clips, sa.Scripts, sa.Videos.Count));
        Assert.Empty(stats.Single(s => s.Id == b.Id).Videos);

        // Giữ 7 ngày: xóa video 10 ngày trước, giữ video đang chờ đăng dù đã cũ.
        var plan = CleanupPlan.Create(stats, a.Id, StatsPeriods.Since(StatsPeriod.Days7, now),
            new HashSet<string>(StringComparer.OrdinalIgnoreCase) { pending });
        Assert.Equal([old], plan.Videos.Select(v => v.Path));
        Assert.Equal(1, plan.SkippedPending);
        Assert.Equal(5000, plan.Bytes);

        var result = RenderLibrary.Delete(plan.Videos);
        Assert.Equal((1, 5000L, 0), (result.Deleted, result.Bytes, result.Failed));
        Assert.False(File.Exists(old));
        Assert.False(File.Exists(Path.ChangeExtension(old, ".json")));
        Assert.True(File.Exists(today));
        Assert.True(File.Exists(pending));

        // "Xóa tất cả" của công thức khác không đụng tới công thức này.
        Assert.Empty(CleanupPlan.Create(stats, b.Id, null, new HashSet<string>()).Videos);
    }

    [Theory]
    [InlineData(StatsPeriod.Today, 0, true)]
    [InlineData(StatsPeriod.Today, 1, false)]
    [InlineData(StatsPeriod.Days7, 6, true)]
    [InlineData(StatsPeriod.Days7, 7, false)]
    [InlineData(StatsPeriod.Days30, 29, true)]
    [InlineData(StatsPeriod.Days30, 30, false)]
    [InlineData(StatsPeriod.All, 3650, true)]
    public void Periods_IncludeToday(StatsPeriod period, int daysAgo, bool included)
    {
        var now = new DateTime(2026, 12, 9, 15, 0, 0);
        Assert.Equal(included, StatsPeriods.Contains(period, now.Date.AddDays(-daysAgo).AddHours(1), now));
    }

    [Fact]
    public async Task Mp4Seconds_ReadsDurationWithoutFfprobe()
    {
        if (!File.Exists(_paths.Ffmpeg))
            return; // Máy chưa cài thư viện.
        Directory.CreateDirectory(_root);
        var file = Path.Combine(_root, "clip.mp4");
        await ProcessRunner.RunCheckedAsync(_paths.Ffmpeg,
            ["-v", "error", "-f", "lavfi", "-i", "testsrc=s=320x240:r=30:d=3.5", "-pix_fmt", "yuv420p", file], default);

        Assert.InRange(RenderLibrary.Mp4Seconds(file), 3.4, 3.6);
        Assert.Equal(0, RenderLibrary.Mp4Seconds(Video(_root, "not-mp4.mp4", DateTime.Now)));
    }
}
