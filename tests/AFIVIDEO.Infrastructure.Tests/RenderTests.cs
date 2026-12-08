using System.Diagnostics;
using AFIVIDEO.Core.Interfaces;
using AFIVIDEO.Core.Models;
using AFIVIDEO.Infrastructure.Media;
using AFIVIDEO.Infrastructure.Processes;
using AFIVIDEO.Infrastructure.Storage;

namespace AFIVIDEO.Infrastructure.Tests;

/// <summary>Chạy FFmpeg thật trong thư mục deps của máy; bỏ qua nếu chưa cài.</summary>
public sealed class RenderTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "AFI dựng 'thử' " + Guid.NewGuid().ToString("N")[..8]);
    private readonly AppPaths _paths;
    private readonly bool _ready;

    public RenderTests()
    {
        Directory.CreateDirectory(_root);
        Environment.SetEnvironmentVariable("AFIVIDEO_DEPS", new AppPaths().Dependencies);
        _paths = new AppPaths(_root);
        _ready = File.Exists(_paths.Ffmpeg);
    }

    public void Dispose()
    {
        for (var i = 0; ; i++)
        {
            try { Directory.Delete(_root, true); return; }
            catch (IOException) when (i < 20) { Thread.Sleep(100); }
        }
    }

    private sealed class ToneTts(AppPaths paths) : ITtsService
    {
        public async Task<string> SynthesizeAsync(string text, string voice, CancellationToken ct)
        {
            Directory.CreateDirectory(paths.Temp);
            var file = Path.Combine(paths.Temp, Guid.NewGuid().ToString("N") + ".wav");
            await ProcessRunner.RunCheckedAsync(paths.Ffmpeg, ["-v", "error", "-f", "lavfi", "-i", "sine=f=300:d=2.6:r=48000", file], ct);
            return file;
        }
    }

    private async Task<Project> CreateAsync()
    {
        var project = new Project { Scripts = [new() { Text = "Câu mở đầu thật hay nhé. Câu thứ hai giới thiệu {sản phẩm}. Bấm giỏ hàng mua ngay thôi!" }] };
        (string, double)[] sources = [("testsrc2=s=1920x1080:r=60:d=6", 6), ("testsrc=s=576x1024:r=25:d=5", 5), ("smptebars=s=1080x1920:r=30:d=1", 1)];
        for (var i = 0; i < sources.Length; i++)
        {
            var file = Path.Combine(_root, $"cảnh {i}.mp4");
            await ProcessRunner.RunCheckedAsync(_paths.Ffmpeg, ["-v", "error", "-f", "lavfi", "-i", sources[i].Item1, "-pix_fmt", "nv12", "-c:v", "h264_mf", "-b:v", "4M", file], default);
            var info = await new FfmpegMediaService(_paths).ProbeAsync(file, default);
            Assert.Equal(sources[i].Item2, info.Duration, 1);
            project.Clips.Add(new MediaClip { Path = file, Duration = info.Duration });
        }
        return project;
    }

    [Theory]
    [InlineData(VideoLayout.Fill, TransitionMode.Random, true)]
    [InlineData(VideoLayout.BlurBackground, TransitionMode.None, false)]
    [InlineData(VideoLayout.FitBlack, TransitionMode.Zoom, true)]
    [InlineData(VideoLayout.Fill, TransitionMode.Circle, false)]
    [InlineData(VideoLayout.Fill, TransitionMode.Pixelize, false)]
    [InlineData(VideoLayout.Fill, TransitionMode.FadeBlack, false)]
    [InlineData(VideoLayout.Fill, TransitionMode.Slide, false)]
    public async Task Compose_ProducesExactVideo(VideoLayout layout, TransitionMode transition, bool subtitles)
    {
        if (!_ready) return;
        var project = await CreateAsync();
        project.Render = new RenderConfig { Layout = layout, Transition = transition, SubtitlesEnabled = subtitles, VoiceSpeed = 1.1, JumpCut = subtitles };
        var file = await new FfmpegVideoComposer(_paths, new ToneTts(_paths)).ComposeAsync(project, project.Scripts[0], 0, new Progress<WorkProgress>(), default);
        // Composer tự kiểm tra kích thước, số khung và âm thanh; ở đây kiểm thêm thời lượng hình và tiếng.
        var probe = await ProcessRunner.RunCheckedAsync(_paths.Ffprobe, ["-v", "error", "-show_entries", "stream=duration", "-of", "csv=p=0", file], default);
        var d = probe.Output.Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(x => double.Parse(x.Trim(), System.Globalization.CultureInfo.InvariantCulture)).ToArray();
        Assert.Equal(2, d.Length);
        Assert.True(Math.Abs(d[0] - d[1]) < 0.06, $"Lệch hình/tiếng {d[0]} {d[1]}");
        Assert.Empty(Directory.GetDirectories(_paths.Temp));
    }

    [Fact]
    public async Task Cancel_StopsQuickly()
    {
        if (!_ready) return;
        var project = await CreateAsync();
        using var cts = new CancellationTokenSource();
        var task = new FfmpegVideoComposer(_paths, new ToneTts(_paths)).ComposeAsync(project, project.Scripts[0], 0, new Progress<WorkProgress>(), cts.Token);
        await Task.Delay(2500);
        var watch = Stopwatch.StartNew();
        await cts.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => task);
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(2), watch.Elapsed.ToString());
    }

    [Fact]
    public async Task SplitScenes_FindsCut()
    {
        if (!_ready) return;
        var file = Path.Combine(_root, "hai cảnh.mp4");
        await ProcessRunner.RunCheckedAsync(_paths.Ffmpeg, ["-v", "error", "-f", "lavfi", "-i", "color=red:s=320x568:r=30:d=2", "-f", "lavfi", "-i", "color=white:s=320x568:r=30:d=3",
            "-filter_complex", "concat=n=2,format=nv12", "-c:v", "h264_mf", "-b:v", "1M", file], default);
        var scenes = await new FfmpegMediaService(_paths).SplitScenesAsync(new MediaClip { Path = file, Duration = 5 }, default);
        Assert.Equal(2, scenes.Count);
        Assert.Equal(2, scenes[1].Start, 1);
    }

    [Fact]
    public async Task Compose_WithSoundEffects_MixesThemIn()
    {
        if (!_ready) return;
        var project = await CreateAsync();
        var composer = new FfmpegVideoComposer(_paths, new ToneTts(_paths), new SoundLibrary(_paths));

        async Task<string> OpeningRms(bool sfx)
        {
            project.Render = new RenderConfig { SubtitlesEnabled = false, SfxEnabled = sfx, SfxVolume = 100 };
            var file = await composer.ComposeAsync(project, project.Scripts[0], 0, new Progress<WorkProgress>(), default);
            var stats = await ProcessRunner.RunCheckedAsync(_paths.Ffmpeg,
                ["-hide_banner", "-nostats", "-i", file, "-af", "atrim=0:0.6,astats=measure_perchannel=0:measure_overall=RMS_level", "-f", "null", "-"], default);
            return System.Text.RegularExpressions.Regex.Match(stats.Error, @"RMS level dB: (\S+)").Groups[1].Value;
        }

        // Câu mở đầu luôn có tiếng gây chú ý ở giây 0, nên phần đầu phải khác bản không có hiệu ứng.
        var without = await OpeningRms(false);
        var with = await OpeningRms(true);
        Assert.NotEqual("", with);
        Assert.NotEqual(without, with);
    }

    [Fact]
    public async Task SoundLibrary_ListsBuiltIns_ImportsAndDeletes()
    {
        if (!_ready) return;
        var library = new SoundLibrary(_paths);
        var builtIn = await library.ListAsync();
        // Bộ sound mặc định của dự án: đúng 7 sound, không còn sound CC0 cũ, không có sound tải lên.
        Assert.Equal(["my-c87cd86ead", "my-5598937a17", "my-86c42f6c84", "my-247f9c5b80", "my-a4e5211922", "my-82d8a28516", "my-df3273d557"],
            builtIn.Select(s => s.Id));
        Assert.All(builtIn, s => Assert.False(s.IsCustom));
        Assert.Equal(SfxCategory.Success, builtIn.Single(s => s.Id == "my-5598937a17").Category);
        Assert.Equal(SfxCategory.Click, builtIn.Single(s => s.Id == "my-c87cd86ead").Category);
        // Đo được độ dài và lúc kêu rõ.
        Assert.All(builtIn, s => Assert.True(s.DurationSeconds > 0));
        Assert.All(builtIn, s => Assert.InRange(s.HitSeconds, 0, 0.5));

        // Sound người dùng từng tải lên trùng Id với sound mặc định thì chỉ hiện một lần (dạng mặc định).
        Directory.CreateDirectory(_paths.SfxCustom);
        File.Copy(builtIn[1].Path, Path.Combine(_paths.SfxCustom, "my-5598937a17.wav"));
        await File.WriteAllTextAsync(Path.Combine(_paths.SfxCustom, "custom.json"),
            """[{"Id":"my-5598937a17","Name":"correct","Category":"Pop","File":"my-5598937a17.wav"}]""");
        var merged = await library.ListAsync();
        Assert.Equal(7, merged.Count);
        Assert.False(merged.Single(s => s.Id == "my-5598937a17").IsCustom);

        // Âm nhỏ (-20 dB) có 0,5 giây lặng ở đầu: phải được cắt lặng và đưa đỉnh về khoảng -3 dB.
        var source = Path.Combine(_root, "tiếng 'của tôi'.flac");
        await ProcessRunner.RunCheckedAsync(_paths.Ffmpeg, ["-v", "error", "-f", "lavfi", "-i", "anullsrc=r=44100:cl=stereo:d=0.5", "-f", "lavfi", "-i", "sine=f=880:d=1:r=44100",
            "-filter_complex", "[1:a]volume=-20dB,aformat=channel_layouts=stereo[b];[0:a][b]concat=n=2:v=0:a=1", source], default);
        var sound = await library.ImportAsync(source, SfxCategory.Money);
        Assert.True(sound.IsCustom);
        Assert.Equal("tiếng 'của tôi'", sound.Name);
        var length = await ProcessRunner.RunCheckedAsync(_paths.Ffprobe, ["-v", "error", "-show_entries", "format=duration", "-of", "csv=p=0", sound.Path], default);
        Assert.InRange(double.Parse(length.Output.Trim(), System.Globalization.CultureInfo.InvariantCulture), 0.9, 1.1);
        var stats = await ProcessRunner.RunCheckedAsync(_paths.Ffmpeg, ["-hide_banner", "-nostats", "-i", sound.Path, "-af", "volumedetect", "-f", "null", "-"], default);
        var peak = double.Parse(System.Text.RegularExpressions.Regex.Match(stats.Error, @"max_volume: (-?[\d.]+)").Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture);
        Assert.InRange(peak, -4, -2);
        Assert.Contains(await library.ListAsync(), s => s.Id == sound.Id);

        await Assert.ThrowsAsync<UserException>(() => library.ImportAsync(Path.Combine(_root, "x.txt"), SfxCategory.Pop));

        await library.DeleteAsync(sound.Id);
        Assert.DoesNotContain(await library.ListAsync(), s => s.Id == sound.Id);
        Assert.False(File.Exists(sound.Path));
    }

    [Theory]
    [InlineData(StickerMotion.Bounce, StickerDirection.DownLeft)]
    [InlineData(StickerMotion.Shake, StickerDirection.Down)]
    [InlineData(StickerMotion.Blink, StickerDirection.Right)]
    public async Task Compose_WithSticker_ShowsArrowOnlyAtCta(StickerMotion motion, StickerDirection direction)
    {
        if (!_ready) return;
        var project = await CreateAsync();
        project.Render = new RenderConfig
        {
            SubtitlesEnabled = true, SfxEnabled = false, Transition = TransitionMode.None, KenBurns = false,
            StickerId = "mui-ten-cam", StickerX = 50, StickerY = 50, StickerSize = 360, StickerMotion = motion, StickerDirection = direction,
        };
        var library = new StickerLibrary(_paths);
        Assert.Equal(8, (await library.ListAsync()).Count);
        var file = await new FfmpegVideoComposer(_paths, new ToneTts(_paths), null, library)
            .ComposeAsync(project, project.Scripts[0], 0, new Progress<WorkProgress>(), default);

        // Màu cam của mũi tên (249,115,22) quanh tâm khung: không có ở đầu video, có ở đoạn chốt đơn.
        async Task<int> OrangePixels(double at)
        {
            var raw = Path.Combine(_root, $"frame{at}.rgb");
            await ProcessRunner.RunCheckedAsync(_paths.Ffmpeg, ["-v", "error", "-y", "-ss", Num(at), "-i", file, "-frames:v", "1",
                "-vf", "crop=200:200:440:860,scale=20:20,format=rgb24", "-f", "rawvideo", raw], default);
            var bytes = await File.ReadAllBytesAsync(raw);
            var count = 0;
            for (var i = 0; i + 2 < bytes.Length; i += 3)
                if (bytes[i] > 200 && bytes[i + 1] is > 70 and < 160 && bytes[i + 2] < 90)
                    count++;
            return count;
        }
        Assert.Equal(0, await OrangePixels(0.5));
        var late = 0;
        foreach (var t in new[] { 7.0, 7.1, 7.3 }) // nhấp nháy có lúc ẩn, nên lấy vài thời điểm
            late = Math.Max(late, await OrangePixels(t));
        Assert.True(late > 10, $"Không thấy mũi tên ({late})");
    }

    private static string Num(double v) => v.ToString(System.Globalization.CultureInfo.InvariantCulture);

    [Fact]
    public async Task Compose_WithWatermark_DrawsFaintMovingText()
    {
        if (!_ready) return;
        var project = await CreateAsync();
        var composer = new FfmpegVideoComposer(_paths, new ToneTts(_paths));

        async Task<byte[][]> Frames(bool watermark)
        {
            // Chữ có dấu và ký tự đặc biệt của bộ lọc (%, ', :, \) vẫn phải dựng được.
            project.Render = new RenderConfig { SubtitlesEnabled = false, SfxEnabled = false, StickerEnabled = false, Transition = TransitionMode.None,
                WatermarkEnabled = watermark, WatermarkText = "@Shop Tuấn Anh 100% 'thật': a\\b" };
            var file = await composer.ComposeAsync(project, project.Scripts[0], 0, new Progress<WorkProgress>(), default);
            var result = new List<byte[]>();
            foreach (var at in new[] { 1.0, 5.0 })
            {
                var raw = Path.Combine(_root, $"wm{watermark}{at}.gray");
                await ProcessRunner.RunCheckedAsync(_paths.Ffmpeg, ["-v", "error", "-y", "-ss", Num(at), "-i", file, "-frames:v", "1",
                    "-vf", "scale=270:480,format=gray", "-f", "rawvideo", raw], default);
                result.Add(await File.ReadAllBytesAsync(raw));
            }
            return [.. result];
        }

        var plain = await Frames(false);
        var marked = await Frames(true);
        // Cùng seed nên chỉ khác ở chỗ có chữ: một vùng nhỏ (chữ mờ), và vị trí đổi theo thời gian.
        int[] Changed(byte[] a, byte[] b) => [.. Enumerable.Range(0, a.Length).Where(i => Math.Abs(a[i] - b[i]) > 12)];
        var early = Changed(plain[0], marked[0]);
        var late = Changed(plain[1], marked[1]);
        Assert.InRange(early.Length, 30, 270 * 480 / 10);
        Assert.InRange(late.Length, 30, 270 * 480 / 10);
        Assert.NotEqual(early.Average() / 270, late.Average() / 270, 0); // chữ đã trôi sang chỗ khác
    }

    [Fact]
    public async Task StickerLibrary_ImportsAsTransparentPng_AndDeletes()
    {
        if (!_ready) return;
        var library = new StickerLibrary(_paths);
        var source = Path.Combine(_root, "mũi tên 'của tôi'.webp");
        await ProcessRunner.RunCheckedAsync(_paths.Ffmpeg, ["-v", "error", "-f", "lavfi", "-i", "color=c=red@0.5:s=1600x900,format=rgba", "-frames:v", "1", source], default);
        var sticker = await library.ImportAsync(source);
        Assert.True(sticker.IsCustom);
        Assert.Equal((800, 450), StickerLibrary.ReadPngSize(sticker.Path));
        Assert.Contains(await library.ListAsync(), s => s.Id == sticker.Id);
        await Assert.ThrowsAsync<UserException>(() => library.ImportAsync(Path.Combine(_root, "x.txt")));
        await library.DeleteAsync(sticker.Id);
        Assert.DoesNotContain(await library.ListAsync(), s => s.Id == sticker.Id);
        Assert.False(File.Exists(sticker.Path));
    }

    [Fact]
    public void Split_CoversWholeClip_WithinLimits()
    {
        var parts = FfmpegMediaService.Split(21.4, [0.3, 4, 4.5, 12, 21]);
        Assert.Equal(21.4, parts.Sum(p => p.Duration), 6);
        Assert.All(parts, p => Assert.InRange(p.Duration, 1, 5));
    }

    [Fact]
    public void Secret_RoundTripsEncrypted()
    {
        var store = new DpapiSecretStore(_paths);
        store.Write("sk-thử");
        Assert.Equal("sk-thử", store.Read());
        Assert.DoesNotContain("sk-th", File.ReadAllText(Path.Combine(_root, "claude.key")));
        store.Write("");
        Assert.Null(store.Read());
    }
}
