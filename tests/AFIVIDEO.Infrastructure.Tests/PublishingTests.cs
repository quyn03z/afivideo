using System.Net;
using System.Text;
using AFIVIDEO.Core.Interfaces;
using AFIVIDEO.Core.Models;
using AFIVIDEO.Infrastructure.Publishing;
using AFIVIDEO.Infrastructure.Storage;

namespace AFIVIDEO.Infrastructure.Tests;

public sealed class PublishingTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "AFI đăng " + Guid.NewGuid().ToString("N")[..8]);
    private readonly AppPaths _paths;
    private readonly string _video;
    private DateTimeOffset _now = new(2026, 12, 4, 20, 0, 0, TimeSpan.FromHours(7));

    public PublishingTests()
    {
        Directory.CreateDirectory(_root);
        Environment.SetEnvironmentVariable("AFIVIDEO_DEPS", new AppPaths().Dependencies);
        _paths = new AppPaths(_root);
        _video = Path.Combine(_root, "video-01.mp4");
        File.WriteAllBytes(_video, [0, 0, 0, 24, 102, 116, 121, 112]);
    }

    public void Dispose() => Directory.Delete(_root, true);

    /// <summary>TikTok giả: đếm số lần đăng, ném lỗi theo kịch bản.</summary>
    private sealed class FakeTikTok : ITikTokShop
    {
        public Queue<Exception?> Results { get; } = new();
        public int Calls { get; private set; }
        public TikTokSettings Settings { get; } = new();
        public bool DryRunMode { get; set; }
        bool IPostPublisher.DryRun => DryRunMode;
        public bool HasAppSecret => true;
        public bool IsConfigured => true;
        public TikTokAccount? Account => new();
        public void SaveSettings(TikTokSettings settings, string? appSecret) { }
        public string BuildAuthorizeUrl(string state) => "";
        public Task<string> WaitForCallbackAsync(string state, CancellationToken ct) => Task.FromResult("");
        public Task<TikTokAccount> ConnectAsync(string codeOrUrl, CancellationToken ct) => Task.FromResult(new TikTokAccount());
        public void Disconnect() { }
        public Task<IReadOnlyList<ShowcaseProduct>> ListShowcaseAsync(CancellationToken ct) => Task.FromResult<IReadOnlyList<ShowcaseProduct>>([]);

        public Task<string> PublishAsync(ScheduledPost post, IProgress<string>? progress, CancellationToken ct)
        {
            Calls++;
            return Results.TryDequeue(out var error) && error is not null ? Task.FromException<string>(error) : Task.FromResult("v123");
        }
    }

    private (PublishScheduler, PublishQueueStore, FakeTikTok) Create()
    {
        var queue = new PublishQueueStore(_paths);
        var tiktok = new FakeTikTok();
        return (new PublishScheduler(queue, tiktok) { Clock = () => _now, DryRunDelay = TimeSpan.Zero }, queue, tiktok);
    }

    private ScheduledPost Post(int minutes) => new() { VideoPath = _video, ProductId = "p1", ProductTitle = "Áo thun", ScheduledAt = _now.AddMinutes(minutes) };

    [Fact]
    public async Task Scheduler_PostsOnlyDue_OnePerTick_InOrder()
    {
        var (scheduler, queue, tiktok) = Create();
        var first = Post(-1);
        var second = Post(0);
        var later = Post(15);
        await queue.UpdateAsync(l => { l.AddRange([later, second, first]); return true; });

        Assert.True(await scheduler.RunDueAsync(default));
        var list = await queue.LoadAsync();
        Assert.Equal(PostStatus.Posted, list.Single(p => p.Id == first.Id).Status);
        Assert.Equal("v123", list.Single(p => p.Id == first.Id).TikTokVideoId);
        Assert.Equal(PostStatus.Waiting, list.Single(p => p.Id == second.Id).Status);

        Assert.True(await scheduler.RunDueAsync(default));
        Assert.False(await scheduler.RunDueAsync(default)); // bài 15 phút sau chưa tới giờ
        Assert.Equal(2, tiktok.Calls);

        _now = _now.AddMinutes(15);
        Assert.True(await scheduler.RunDueAsync(default));
        Assert.All(await queue.LoadAsync(), p => Assert.Equal(PostStatus.Posted, p.Status));
    }

    [Fact]
    public async Task Scheduler_RetriesTemporaryErrors_ThenFails()
    {
        var (scheduler, queue, tiktok) = Create();
        var post = Post(0);
        await queue.UpdateAsync(l => { l.Add(post); return true; });
        for (var i = 0; i < PublishScheduler.MaxAttempts; i++)
            tiktok.Results.Enqueue(new HttpRequestException("mất mạng"));

        for (var i = 1; i <= PublishScheduler.MaxAttempts; i++)
        {
            Assert.True(await scheduler.RunDueAsync(default));
            var saved = (await queue.LoadAsync()).Single();
            if (i < PublishScheduler.MaxAttempts)
            {
                Assert.Equal(PostStatus.Waiting, saved.Status);
                Assert.Equal(_now + PublishScheduler.RetryDelay, saved.ScheduledAt);
                Assert.False(await scheduler.RunDueAsync(default)); // chưa tới giờ thử lại
                _now += PublishScheduler.RetryDelay;
            }
            else
            {
                Assert.Equal(PostStatus.Failed, saved.Status);
                Assert.Contains("mất mạng", saved.Error);
            }
        }
    }

    [Fact]
    public async Task Scheduler_NeverRetries_WhenPostMayHaveGoneThrough()
    {
        var (scheduler, queue, tiktok) = Create();
        await queue.UpdateAsync(l => { l.Add(Post(0)); return true; });
        tiktok.Results.Enqueue(new PostUncertainException("không rõ"));
        await scheduler.RunDueAsync(default);
        Assert.Equal(PostStatus.Failed, (await queue.LoadAsync()).Single().Status);
        _now = _now.AddHours(1);
        Assert.False(await scheduler.RunDueAsync(default));
        Assert.Equal(1, tiktok.Calls);
    }

    [Fact]
    public async Task Scheduler_DryRun_DoesNotCallTikTok()
    {
        var (scheduler, queue, tiktok) = Create();
        tiktok.DryRunMode = true;
        await queue.UpdateAsync(l => { l.Add(Post(0)); return true; });
        await scheduler.RunDueAsync(default);
        var saved = (await queue.LoadAsync()).Single();
        Assert.Equal(PostStatus.Posted, saved.Status);
        Assert.True(saved.DryRun);
        Assert.Equal(0, tiktok.Calls);
    }

    [Fact]
    public async Task Scheduler_Recover_FlagsInterruptedPost_AndShiftsMissedOnes()
    {
        var (scheduler, queue, _) = Create();
        var interrupted = Post(-120);
        interrupted.Status = PostStatus.Posting;
        var missed = Post(-60);
        var next = Post(-45);
        await queue.UpdateAsync(l => { l.AddRange([interrupted, missed, next]); return true; });

        await scheduler.RecoverAsync(default);
        var list = await queue.LoadAsync();
        Assert.Equal(PostStatus.Failed, list.Single(p => p.Id == interrupted.Id).Status);
        Assert.Equal(_now.AddMinutes(1), list.Single(p => p.Id == missed.Id).ScheduledAt);
        Assert.Equal(_now.AddMinutes(16), list.Single(p => p.Id == next.Id).ScheduledAt);
    }

    // ---------- Client TikTok Shop ----------

    /// <summary>Trả lời theo đường dẫn, ghi lại các request đã nhận.</summary>
    private sealed class FakeHandler(Func<HttpRequestMessage, string> reply) : HttpMessageHandler
    {
        public List<(HttpMethod Method, Uri Uri, string? Body)> Requests { get; } = [];
        public string ReplyFor(HttpRequestMessage request) => reply(request);

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var body = request.Content is StringContent ? await request.Content.ReadAsStringAsync(ct) : null;
            Requests.Add((request.Method, request.RequestUri!, body));
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(reply(request), Encoding.UTF8, "application/json") };
        }
    }

    private static string Ok(string data) => $$"""{"code":0,"message":"Success","data":{{data}}}""";

    private TikTokShopClient Client(FakeHandler handler)
    {
        var client = new TikTokShopClient(_paths, new HttpClient(handler));
        client.SaveSettings(new TikTokSettings { AppKey = "key1", AuthorizeUrl = "https://services.tiktokshop.com/open/authorize?service_id=9" }, "secret1");
        return client;
    }

    [Fact]
    public async Task Client_Connects_StoresAccountEncrypted_AndPublishesWithProduct()
    {
        var expires = DateTimeOffset.UtcNow.AddDays(7).ToUnixTimeSeconds();
        var handler = new FakeHandler(r => r.RequestUri!.AbsolutePath switch
        {
            "/api/v2/token/get" => Ok($$"""{"access_token":"AT","access_token_expire_in":{{expires}},"refresh_token":"RT","refresh_token_expire_in":{{expires}},"open_id":"o1","user_name":"Shop Của Tôi"}"""),
            TikTokShopApi.UploadVideo => Ok("""{"video_file":{"id":"F1","md5":"X"}}"""),
            TikTokShopApi.PrecheckCreate => Ok("""{"precheck":{"task_id":"T1"}}"""),
            "/affiliate_creator/202601/videos/precheck_tasks/T1" => Ok("""{"precheck_task":{"id":"T1","violation_check_result":{"status":"SUCCESS"}}}"""),
            TikTokShopApi.PostVideo => Ok("""{"video":{"id":"V9"}}"""),
            "/affiliate_creator/202509/videos/V9/status" => Ok("""{"video":{"id":"V9","post_status":"SUCCESS"}}"""),
            _ => """{"code":40001,"message":"not found"}""",
        });
        var client = Client(handler);
        Assert.StartsWith("https://services.tiktokshop.com/open/authorize?service_id=9&state=abc", client.BuildAuthorizeUrl("abc"));

        var account = await client.ConnectAsync("http://localhost:53682/callback?code=C%2B1&state=abc", default);
        Assert.Equal("Shop Của Tôi", account.Name);
        Assert.Contains("auth_code=C%2B1", handler.Requests[0].Uri.Query);
        // Token và secret không được lưu dạng chữ thường.
        Assert.DoesNotContain("AT", File.ReadAllText(Path.Combine(_root, "tiktok-account.key")));
        Assert.DoesNotContain("secret1", File.ReadAllText(Path.Combine(_root, "tiktok-secret.key")));
        Assert.Equal("Shop Của Tôi", new TikTokShopClient(_paths).Account?.Name); // đọc lại sau khi mở app

        var post = new ScheduledPost { VideoPath = _video, ProductId = "P7", ProductTitle = "Áo Thun Unisex Premium Cotton 100% Form Rộng", Caption = "Mua ngay" };
        Assert.Equal("V9", await client.PublishAsync(post, null, default));

        var paths = handler.Requests.Select(r => r.Uri.AbsolutePath).ToList();
        Assert.Equal([TikTokShopApi.TokenGet, TikTokShopApi.UploadVideo, TikTokShopApi.PrecheckCreate,
            TikTokShopApi.PrecheckResult("T1"), TikTokShopApi.PostVideo, TikTokShopApi.VideoStatus("V9")], paths);
        var precheck = System.Text.Json.Nodes.JsonNode.Parse(handler.Requests[2].Body!)!;
        Assert.Equal("F1", (string?)precheck["video_info"]!["file_id"]);
        Assert.Equal("P7", (string?)precheck["product_link_info"]!["product_id"]);
        var final = handler.Requests[^2];
        var body = System.Text.Json.Nodes.JsonNode.Parse(final.Body!)!;
        Assert.Equal("P7", (string?)body["product_link_info"]!["product_id"]);
        Assert.Equal("Áo Thun Unisex Premium Cotton", (string?)body["product_link_info"]!["title"]); // tối đa 29 ký tự
        Assert.Equal("F1", (string?)body["video_info"]!["file_id"]);
        Assert.Equal("Mua ngay", (string?)body["video_info"]!["title"]);
        Assert.Contains("sign=", final.Uri.Query);
        Assert.Contains("app_key=key1", final.Uri.Query);
    }

    [Fact]
    public async Task Client_ReportsTikTokErrors_AndRefusesPostWithoutProduct()
    {
        var expires = DateTimeOffset.UtcNow.AddDays(7).ToUnixTimeSeconds();
        var handler = new FakeHandler(r => r.RequestUri!.AbsolutePath == "/api/v2/token/get"
            ? Ok($$"""{"access_token":"AT","access_token_expire_in":{{expires}},"refresh_token":"RT","refresh_token_expire_in":{{expires}}}""")
            : """{"code":16014001,"message":"product not in showcase"}""");
        var client = Client(handler);
        await client.ConnectAsync("C1", default);

        var error = await Assert.ThrowsAsync<UserException>(() => client.ListShowcaseAsync(default));
        Assert.Contains("product not in showcase", error.Message);
        // Lỗi lúc đăng ghi kèm bước đang chạy.
        var failed = await Assert.ThrowsAsync<UserException>(() => client.PublishAsync(
            new ScheduledPost { VideoPath = _video, ProductId = "P1", ProductTitle = "Áo" }, null, default));
        Assert.Contains("(bước: Tải video lên TikTok)", failed.Message);
        await Assert.ThrowsAsync<UserException>(() => client.PublishAsync(new ScheduledPost { VideoPath = _video }, null, default));
    }

    private FakeHandler PostingHandler(string? photoReply) => new(r =>
    {
        var expires = DateTimeOffset.UtcNow.AddDays(7).ToUnixTimeSeconds();
        return r.RequestUri!.AbsolutePath switch
        {
            "/api/v2/token/get" => Ok($$"""{"access_token":"AT","access_token_expire_in":{{expires}},"refresh_token":"RT","refresh_token_expire_in":{{expires}}}"""),
            TikTokShopApi.UploadVideo => Ok("""{"video_file":{"id":"F1"}}"""),
            TikTokShopApi.UploadPhoto => photoReply ?? """{"code":12052,"message":"photo rejected"}""",
            TikTokShopApi.PrecheckCreate => Ok("""{"precheck":{"task_id":"T1"}}"""),
            "/affiliate_creator/202601/videos/precheck_tasks/T1" => Ok("""{"precheck_task":{"violation_check_result":{"status":"SUCCESS"}}}"""),
            TikTokShopApi.PostVideo => Ok("""{"video":{"id":"V9"}}"""),
            _ => Ok("""{"video":{"post_status":"SUCCESS"}}"""),
        };
    });

    /// <summary>Video thật 2 giây (FFmpeg tạo) để dựng ảnh bìa.</summary>
    private async Task<string> RealVideoAsync()
    {
        var file = Path.Combine(_root, "thật.mp4");
        await AFIVIDEO.Infrastructure.Processes.ProcessRunner.RunCheckedAsync(_paths.Ffmpeg,
            ["-v", "error", "-y", "-f", "lavfi", "-i", "testsrc2=s=540x960:r=30:d=2", "-pix_fmt", "yuv420p", file], default);
        return file;
    }

    [Fact]
    public async Task Client_UploadsLabelledCover_AndSendsCoverUri()
    {
        var handler = PostingHandler(Ok("""{"photo_file":{"photo_uri":"tos-cover-1"}}"""));
        var client = Client(handler);
        await client.ConnectAsync("C1", default);
        var post = new ScheduledPost { VideoPath = await RealVideoAsync(), ProductId = "P7", ProductTitle = "Hub", Caption = "c", CoverLabel = "Phục hồi nhựa: Noma 250's" };

        Assert.Equal("V9", await client.PublishAsync(post, null, default));
        var final = handler.Requests.Last(r => r.Uri.AbsolutePath == TikTokShopApi.PostVideo);
        Assert.Equal("tos-cover-1", (string?)System.Text.Json.Nodes.JsonNode.Parse(final.Body!)!["video_info"]!["cover_uri"]);
    }

    [Fact]
    public async Task Client_PostsWithoutCover_WhenCoverFails()
    {
        var handler = PostingHandler(photoReply: null); // TikTok từ chối ảnh bìa
        var client = Client(handler);
        await client.ConnectAsync("C1", default);
        var messages = new List<string>();
        var post = new ScheduledPost { VideoPath = await RealVideoAsync(), ProductId = "P7", ProductTitle = "Hub", Caption = "c", CoverLabel = "Hub Type C" };

        Assert.Equal("V9", await client.PublishAsync(post, new SyncProgress(messages.Add), default));
        var final = handler.Requests.Last(r => r.Uri.AbsolutePath == TikTokShopApi.PostVideo);
        Assert.Null(System.Text.Json.Nodes.JsonNode.Parse(final.Body!)!["video_info"]!["cover_uri"]);
        Assert.Contains(messages, m => m.Contains("dùng bìa mặc định"));
    }

    [Theory]
    [InlineData("""{"code":36009003,"message":"Internal error. Please try again."}""", true)]
    [InlineData("""{"code":0,"message":"ok","data":{"precheck_task":{"violation_check_result":{"status":"FAIL","issues":[{"risk":"Hàng cấm","suggestions":["Đổi video"]}]}}}}""", false)]
    public async Task Client_PostsDespitePrecheckError_ButStopsOnViolation(string precheckReply, bool posts)
    {
        var inner = PostingHandler(Ok("""{"photo_file":{"photo_uri":"c"}}"""));
        var handler = new FakeHandler(r => r.RequestUri!.AbsolutePath == "/affiliate_creator/202601/videos/precheck_tasks/T1"
            ? precheckReply : InnerReply(inner, r));
        var client = Client(handler);
        await client.ConnectAsync("C1", default);
        var post = new ScheduledPost { VideoPath = _video, ProductId = "P7", ProductTitle = "Hub", Caption = "c" };

        if (posts)
            Assert.Equal("V9", await client.PublishAsync(post, null, default));
        else
            Assert.Contains("Hàng cấm", (await Assert.ThrowsAsync<UserException>(() => client.PublishAsync(post, null, default))).Message);
        Assert.Equal(posts, handler.Requests.Any(r => r.Uri.AbsolutePath == TikTokShopApi.PostVideo));
    }

    private static string InnerReply(FakeHandler inner, HttpRequestMessage request) => inner.ReplyFor(request);

    private sealed class SyncProgress(Action<string> report) : IProgress<string>
    {
        public void Report(string value) => report(value);
    }

    [Fact]
    public async Task CoverMaker_MakesPortraitJpeg_AndCachesByLabel()
    {
        var maker = new AFIVIDEO.Infrastructure.Media.CoverMaker(_paths);
        var video = await RealVideoAsync();
        var a = await maker.MakeAsync(video, "  Phục hồi nhựa\nNoma 250  ", default);
        Assert.Equal(a, await maker.MakeAsync(video, "Phục hồi nhựa Noma 250", default)); // cùng nhãn sau khi làm sạch
        Assert.NotEqual(a, await maker.MakeAsync(video, "Nhãn khác", default));
        var bytes = await File.ReadAllBytesAsync(a);
        Assert.Equal([0xFF, 0xD8], bytes[..2]); // JPEG
        Assert.Equal(30, AFIVIDEO.Infrastructure.Media.CoverMaker.Clean(new string('x', 40)).Length);
    }

    [Fact]
    public async Task Client_ListsShowcase_WithOrigin_AndReadsPriceAndImage()
    {
        var expires = DateTimeOffset.UtcNow.AddDays(7).ToUnixTimeSeconds();
        var handler = new FakeHandler(r => r.RequestUri!.AbsolutePath == "/api/v2/token/get"
            ? Ok($$"""{"access_token":"AT","access_token_expire_in":{{expires}},"refresh_token":"RT","refresh_token_expire_in":{{expires}}}""")
            : r.RequestUri.Query.Contains("page_token=N2")
                ? Ok("""{"products":[{"id":"2","title":"Nồi chiên 5L"}],"next_page_token":""}""")
                : Ok("""{"products":[{"id":"1","title":"Áo thun","price":{"original_price":{"minimum_amount":"199000","currency":"VND"}},"main_images":[{"url":"https://img/1.jpg"}]}],"next_page_token":"N2"}"""));
        var client = Client(handler);
        await client.ConnectAsync("C1", default);

        var list = await client.ListShowcaseAsync(default);
        Assert.Equal(["1", "2"], list.Select(p => p.Id));
        Assert.Equal("199000 VND", list[0].Price);
        Assert.Equal("https://img/1.jpg", list[0].ImageUrl);
        Assert.Contains("origin=SHOWCASE", handler.Requests[1].Uri.Query);
        Assert.Contains("page_size=20", handler.Requests[1].Uri.Query);
    }

    [Fact]
    public void Client_BuildsCreatorAuthorizeUrl_WhenLinkEmpty()
    {
        var client = new TikTokShopClient(_paths, new HttpClient(new FakeHandler(_ => "")));
        client.SaveSettings(new TikTokSettings { AppKey = "key1" }, "secret1");
        Assert.True(client.IsConfigured);
        Assert.Equal("https://shop.tiktok.com/alliance/creator/auth?app_key=key1&state=s1", client.BuildAuthorizeUrl("s1"));
    }

    [Fact]
    public void Sign_IsStable_AndIgnoresSignAndAccessToken()
    {
        var a = TikTokShopApi.Sign("/x", [new("timestamp", "1"), new("app_key", "k")], "{}", "s");
        var b = TikTokShopApi.Sign("/x", [new("app_key", "k"), new("timestamp", "1"), new("sign", "old"), new("access_token", "t")], "{}", "s");
        Assert.Equal(a, b);
        Assert.Matches("^[0-9a-f]{64}$", a);
        Assert.NotEqual(a, TikTokShopApi.Sign("/x", [new("app_key", "k"), new("timestamp", "1")], "{\"a\":1}", "s"));
    }

    [Theory]
    [InlineData("ABC123", "ABC123")]
    [InlineData("  http://localhost:53682/callback?code=XYZ&state=1 ", "XYZ")]
    [InlineData("https://x.com/cb?state=1&code=a%2Fb#frag", "a/b")]
    public void ExtractCode_AcceptsCodeOrUrl(string input, string expected)
    {
        Assert.Equal(expected, TikTokShopClient.ExtractCode(input));
    }
}
