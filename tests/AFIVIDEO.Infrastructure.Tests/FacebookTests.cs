using System.Net;
using System.Text;
using AFIVIDEO.Core.Interfaces;
using AFIVIDEO.Core.Models;
using AFIVIDEO.Core.Publishing;
using AFIVIDEO.Infrastructure.Publishing;
using AFIVIDEO.Infrastructure.Storage;

namespace AFIVIDEO.Infrastructure.Tests;

/// <summary>Đăng Facebook Reels qua Graph API giả: không gọi Facebook thật.</summary>
public sealed class FacebookTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "AFI facebook " + Guid.NewGuid().ToString("N")[..8]);
    private readonly AppPaths _paths;
    private readonly string _video;
    private DateTimeOffset _now = new(2026, 12, 7, 20, 0, 0, TimeSpan.FromHours(7));

    public FacebookTests()
    {
        Directory.CreateDirectory(_root);
        _paths = new AppPaths(_root);
        _video = Path.Combine(_root, "video-01.mp4");
        File.WriteAllBytes(_video, [0, 0, 0, 24, 102, 116, 121, 112, 1, 2, 3]);
    }

    public void Dispose() => Directory.Delete(_root, true);

    private sealed record Seen(HttpMethod Method, Uri Uri, string Body, Dictionary<string, string> Headers);

    private sealed class FakeGraph(Func<HttpRequestMessage, string, (HttpStatusCode, string)> reply) : HttpMessageHandler
    {
        public List<Seen> Requests { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var body = request.Content is null ? "" : request.Content is StreamContent ? $"<{(await request.Content.ReadAsByteArrayAsync(ct)).Length} bytes>" : await request.Content.ReadAsStringAsync(ct);
            var headers = request.Headers.ToDictionary(h => h.Key, h => string.Join(",", h.Value), StringComparer.OrdinalIgnoreCase);
            Requests.Add(new(request.Method, request.RequestUri!, body, headers));
            var (status, json) = reply(request, body);
            return new HttpResponseMessage(status) { Content = new StringContent(json, Encoding.UTF8, "application/json") };
        }
    }

    private FacebookClient Client(FakeGraph graph, bool connected = true)
    {
        var client = new FacebookClient(_paths, new HttpClient(graph))
        {
            GraphHost = "https://graph.test", UploadHost = "https://upload.test", PollDelay = TimeSpan.Zero, Clock = () => _now,
        };
        client.SaveSettings(new FacebookSettings { AppId = "123456" }, "fbsecret");
        if (connected)
            client.ConnectAsync("EAAuser", default).GetAwaiter().GetResult();
        return client;
    }

    private static (HttpStatusCode, string) Graph(HttpRequestMessage r, string body)
    {
        var path = r.RequestUri!.AbsolutePath;
        return path switch
        {
            "/v27.0/oauth/access_token" => (HttpStatusCode.OK, """{"access_token":"EAAlong","token_type":"bearer","expires_in":5184000}"""),
            "/v27.0/me" => (HttpStatusCode.OK, """{"name":"Quyền Mỹ","id":"u1"}"""),
            "/v27.0/me/accounts" => (HttpStatusCode.OK, """{"data":[{"id":"p1","name":"Shop Gia Dụng","access_token":"PAGETOKEN","tasks":["ANALYZE","ADVERTISE","MODERATE","CREATE_CONTENT","MANAGE"]},{"id":"p2","name":"Trang chỉ xem","access_token":"X","tasks":["ANALYZE"]}]}"""),
            "/v27.0/p1/video_reels" when body.Contains("upload_phase=start") => (HttpStatusCode.OK, """{"video_id":"V77","upload_url":"https://rupload.facebook.com/video-upload/v27.0/V77"}"""),
            "/v27.0/p1/video_reels" => (HttpStatusCode.OK, """{"success":true}"""),
            "/v27.0/video-upload/v27.0/V77" or "/video-upload/v27.0/V77" => (HttpStatusCode.OK, """{"success":true}"""),
            "/v27.0/V77/comments" => (HttpStatusCode.OK, """{"id":"V77_C1"}"""),
            "/v27.0/V77" when r.Method == HttpMethod.Delete => (HttpStatusCode.OK, """{"success":true}"""),
            "/v27.0/V77" => (HttpStatusCode.OK, """{"id":"V77","status":{"video_status":"ready","publishing_phase":{"status":"complete","publish_status":"published"}}}"""),
            _ => (HttpStatusCode.NotFound, """{"error":{"message":"Unknown path","type":"OAuthException","code":803}}"""),
        };
    }

    [Fact]
    public async Task Connect_KeepsPagesWithCreateContent_AndStoresEncrypted()
    {
        var graph = new FakeGraph(Graph);
        var client = Client(graph);
        var account = client.Account!;
        Assert.Equal("Quyền Mỹ", account.UserName);
        Assert.Equal(["p1"], account.Pages.Select(p => p.Id));
        Assert.Equal("p1", account.SelectedPage!.Id);
        // Đổi token ngắn hạn sang dài hạn bằng App Secret.
        Assert.Contains("grant_type=fb_exchange_token", graph.Requests[0].Uri.Query);
        Assert.Contains("fb_exchange_token=EAAuser", graph.Requests[0].Uri.Query);
        Assert.Contains("appsecret_proof=", graph.Requests[1].Uri.Query);
        Assert.DoesNotContain("PAGETOKEN", File.ReadAllText(Path.Combine(_root, "facebook-account.key")));
        Assert.DoesNotContain("fbsecret", File.ReadAllText(Path.Combine(_root, "facebook-secret.key")));
        Assert.Equal("Shop Gia Dụng", new FacebookClient(_paths).Account?.SelectedPage?.Name); // đọc lại sau khi mở app

        Assert.Equal("https://developers.facebook.com/tools/explorer/?app_id=123456", client.ExplorerUrl);
    }

    [Fact]
    public async Task Connect_RejectsWhatIsNotAToken()
    {
        var graph = new FakeGraph(Graph);
        var client = Client(graph, connected: false);
        foreach (var bad in new[] { "", "https://www.facebook.com/connect/blank.html#_=_", "abc123" })
            await Assert.ThrowsAsync<UserException>(() => client.ConnectAsync(bad, default));
        Assert.Empty(graph.Requests);
        var account = await client.ConnectAsync("  EAAtoken123  ", default);
        Assert.Equal("Quyền Mỹ", account.UserName);
        Assert.Contains("fb_exchange_token=EAAtoken123", graph.Requests[0].Uri.Query);
    }

    [Fact]
    public async Task Publish_Now_UploadsThenPublishes()
    {
        var graph = new FakeGraph(Graph);
        var client = Client(graph);
        graph.Requests.Clear();
        var post = new ScheduledPost { VideoPath = _video, Caption = "Hay quá!\n🛒 Mua tại đây 👉 https://s.shopee.vn/abc", ScheduledAt = _now };

        Assert.Equal("V77", await client.PublishAsync(post, null, default));
        Assert.Contains("upload_phase=start", graph.Requests[0].Body);
        var upload = graph.Requests[1];
        Assert.Equal("upload.test", upload.Uri.Host);
        Assert.Equal("OAuth PAGETOKEN", upload.Headers["Authorization"]);
        Assert.Equal("11", upload.Headers["file_size"]);
        Assert.Equal("0", upload.Headers["offset"]);
        var finish = Uri.UnescapeDataString(graph.Requests[2].Body.Replace('+', ' '));
        Assert.Contains("upload_phase=finish", finish);
        Assert.Contains("video_state=PUBLISHED", finish);
        Assert.Contains("https://s.shopee.vn/abc", finish);
        Assert.Contains("is_ai_generated=true", finish);
        Assert.DoesNotContain("scheduled_publish_time", finish);
    }

    [Fact]
    public async Task Publish_Later_IsScheduledOnFacebook()
    {
        var graph = new FakeGraph(Graph);
        var client = Client(graph);
        graph.Requests.Clear();
        var at = _now.AddHours(3);
        Assert.True(client.SchedulesRemotely(at, _now));
        Assert.False(client.SchedulesRemotely(_now.AddMinutes(5), _now)); // Facebook cần hơn 10 phút
        Assert.False(client.SchedulesRemotely(_now.AddDays(40), _now));  // quá 29 ngày

        await client.PublishAsync(new ScheduledPost { VideoPath = _video, Caption = "c", ScheduledAt = at }, null, default);
        var finish = graph.Requests[2].Body;
        Assert.Contains("video_state=SCHEDULED", finish);
        Assert.Contains($"scheduled_publish_time={at.ToUnixTimeSeconds()}", finish);

        await client.DeleteVideoAsync("V77", default);
        Assert.Equal(HttpMethod.Delete, graph.Requests[^1].Method);
    }

    [Theory]
    [InlineData(190, "hết hạn")]
    [InlineData(200, "từ chối quyền")]
    [InlineData(368, "giới hạn")]
    [InlineData(100, "Invalid parameter")]
    public async Task GraphErrors_AreExplained(int code, string expected)
    {
        var graph = new FakeGraph((r, b) => r.RequestUri!.AbsolutePath.EndsWith("video_reels", StringComparison.Ordinal)
            ? (HttpStatusCode.BadRequest, """{"error":{"message":"Invalid parameter","type":"OAuthException","code":""" + code + "}}")
            : Graph(r, b));
        var client = Client(graph);
        var error = await Assert.ThrowsAsync<UserException>(() => client.PublishAsync(new ScheduledPost { VideoPath = _video, ScheduledAt = _now }, null, default));
        Assert.Contains(expected, error.Message);
    }

    [Fact]
    public async Task NetworkErrorOnFinish_IsUncertain_NotRetried()
    {
        var graph = new FakeGraph((r, b) => r.RequestUri!.AbsolutePath.EndsWith("video_reels", StringComparison.Ordinal) && b.Contains("finish")
            ? throw new HttpRequestException("reset")
            : Graph(r, b));
        var client = Client(graph);
        await Assert.ThrowsAsync<PostUncertainException>(() => client.PublishAsync(new ScheduledPost { VideoPath = _video, ScheduledAt = _now }, null, default));
    }

    [Fact]
    public async Task ProcessingError_IsReported()
    {
        var graph = new FakeGraph((r, b) => r.Method == HttpMethod.Get && r.RequestUri!.AbsolutePath == "/v27.0/V77"
            ? (HttpStatusCode.OK, """{"status":{"video_status":"error","processing_phase":{"status":"error","error":{"message":"Video quá dài"}}}}""")
            : Graph(r, b));
        var client = Client(graph);
        var error = await Assert.ThrowsAsync<UserException>(() => client.PublishAsync(new ScheduledPost { VideoPath = _video, ScheduledAt = _now }, null, default));
        Assert.Contains("Video quá dài", error.Message);
    }

    // ---------- Bộ lên lịch với nền tảng tự hẹn giờ ----------

    private sealed class RemotePublisher : IPostPublisher
    {
        public string Platform => "Facebook";
        public bool DryRun => false;
        public List<DateTimeOffset> Sent { get; } = [];
        public bool SchedulesRemotely(DateTimeOffset at, DateTimeOffset now) => at - now >= TimeSpan.FromMinutes(15);

        public Task<string> PublishAsync(ScheduledPost post, IProgress<string>? progress, CancellationToken ct)
        {
            Sent.Add(post.ScheduledAt);
            return Task.FromResult("FB1");
        }
    }

    [Fact]
    public async Task Scheduler_HandsFarPostsToFacebook_AndWaitsForNearOnes()
    {
        var queue = new PublishQueueStore(_paths, "facebook-queue.json");
        var publisher = new RemotePublisher();
        var scheduler = new PublishScheduler(queue, publisher) { Clock = () => _now };
        var near = new ScheduledPost { VideoPath = _video, ScheduledAt = _now.AddMinutes(5) };
        var far = new ScheduledPost { VideoPath = _video, ScheduledAt = _now.AddHours(2) };
        await queue.UpdateAsync(l => { l.AddRange([near, far]); return true; });

        // Bài 2 tiếng nữa gửi ngay để Facebook hẹn giờ; bài 5 phút nữa thì chờ tới giờ.
        Assert.True(await scheduler.RunDueAsync(default));
        Assert.False(await scheduler.RunDueAsync(default));
        var list = await queue.LoadAsync();
        Assert.Equal(PostStatus.Scheduled, list.Single(p => p.Id == far.Id).Status);
        Assert.Equal("FB1", list.Single(p => p.Id == far.Id).FacebookVideoId);
        Assert.Equal(PostStatus.Waiting, list.Single(p => p.Id == near.Id).Status);
        Assert.True(File.Exists(Path.Combine(_paths.Publishing, "facebook-queue.json")));
        Assert.False(File.Exists(Path.Combine(_paths.Publishing, "queue.json"))); // không lẫn với lịch TikTok

        _now = _now.AddMinutes(5);
        Assert.True(await scheduler.RunDueAsync(default));
        Assert.Equal(PostStatus.Posted, (await queue.LoadAsync()).Single(p => p.Id == near.Id).Status);

        // Tới giờ hẹn thì bài đã giao cho Facebook được tính là đã đăng.
        _now = _now.AddHours(2);
        await scheduler.RunDueAsync(default);
        var done = (await queue.LoadAsync()).Single(p => p.Id == far.Id);
        Assert.Equal(PostStatus.Posted, done.Status);
        Assert.Equal(far.ScheduledAt, done.PostedAt);
        Assert.Equal(2, publisher.Sent.Count);
    }

    [Fact]
    public async Task Comment_PostsProductLinkOnReel()
    {
        var graph = new FakeGraph(Graph);
        var client = Client(graph);
        graph.Requests.Clear();
        var post = new ScheduledPost { VideoPath = _video, ProductTitle = "Xịt bảo dưỡng da", AffiliateLink = "https://s.shopee.vn/xyz", FacebookVideoId = "V77" };
        Assert.True(client.NeedsFollowUp(post));
        Assert.Equal("V77_C1", await client.FollowUpAsync(post, default));
        var body = Uri.UnescapeDataString(graph.Requests[0].Body.Replace('+', ' '));
        Assert.Equal("/v27.0/V77/comments", graph.Requests[0].Uri.AbsolutePath);
        Assert.Contains("message=🛒 Link mua Xịt bảo dưỡng da ở đây nhé 👉 https://s.shopee.vn/xyz", body);
        Assert.Contains("access_token=PAGETOKEN", body);

        post.CommentId = "V77_C1";
        Assert.False(client.NeedsFollowUp(post)); // đã bình luận rồi
        Assert.False(client.NeedsFollowUp(new ScheduledPost { FacebookVideoId = "V77" })); // không có link
        Assert.Contains("pages_read_user_content", FacebookClient.Scopes);
    }

    private sealed class CommentingPublisher : IPostPublisher
    {
        public string Platform => "Facebook";
        public bool DryRun => false;
        public Queue<Exception?> Comments { get; } = new();
        public int Calls { get; private set; }
        public bool SchedulesRemotely(DateTimeOffset at, DateTimeOffset now) => at - now >= TimeSpan.FromMinutes(15);
        public Task<string> PublishAsync(ScheduledPost post, IProgress<string>? progress, CancellationToken ct) => Task.FromResult("V1");
        public bool NeedsFollowUp(ScheduledPost post) => post.CommentId is null && post.AffiliateLink is not null;

        public Task<string> FollowUpAsync(ScheduledPost post, CancellationToken ct)
        {
            Calls++;
            return Comments.TryDequeue(out var error) && error is not null ? Task.FromException<string>(error) : Task.FromResult("C" + Calls);
        }
    }

    [Fact]
    public async Task Scheduler_CommentsAfterReelIsLive_AndRetries()
    {
        var queue = new PublishQueueStore(_paths, "facebook-queue.json");
        var publisher = new CommentingPublisher();
        publisher.Comments.Enqueue(new UserException("Reel chưa sẵn sàng"));
        var scheduler = new PublishScheduler(queue, publisher) { Clock = () => _now };
        var now = new ScheduledPost { VideoPath = _video, AffiliateLink = "https://s.shopee.vn/a", ScheduledAt = _now };
        var later = new ScheduledPost { VideoPath = _video, AffiliateLink = "https://s.shopee.vn/b", ScheduledAt = _now.AddHours(1) };
        await queue.UpdateAsync(l => { l.AddRange([now, later]); return true; });

        Assert.True(await scheduler.RunDueAsync(default));  // đăng ngay
        Assert.True(await scheduler.RunDueAsync(default));  // giao Facebook hẹn giờ
        Assert.False(await scheduler.RunFollowUpAsync(default)); // vừa đăng: đợi reel hiện đã

        _now = _now.AddSeconds(31);
        Assert.True(await scheduler.RunFollowUpAsync(default)); // lần 1 lỗi
        var first = (await queue.LoadAsync()).Single(p => p.Id == now.Id);
        Assert.Equal(PostStatus.Posted, first.Status); // lỗi bình luận không làm hỏng bài đã đăng
        Assert.Null(first.CommentId);
        Assert.Contains("chưa bình luận được link", first.Error);
        Assert.False(await scheduler.RunFollowUpAsync(default)); // chờ 2 phút mới thử lại

        _now = _now.AddMinutes(2);
        Assert.True(await scheduler.RunFollowUpAsync(default));
        first = (await queue.LoadAsync()).Single(p => p.Id == now.Id);
        Assert.Equal("C2", first.CommentId);
        Assert.Null(first.Error);
        // Bài hẹn giờ chưa tới giờ thì chưa bình luận.
        Assert.False(await scheduler.RunFollowUpAsync(default));
        Assert.Null((await queue.LoadAsync()).Single(p => p.Id == later.Id).CommentId);

        // Tới giờ: Facebook đã đăng → app bình luận.
        _now = _now.AddHours(1);
        await scheduler.RunDueAsync(default);
        _now = _now.AddMinutes(1);
        Assert.True(await scheduler.RunFollowUpAsync(default));
        Assert.Equal("C3", (await queue.LoadAsync()).Single(p => p.Id == later.Id).CommentId);
        Assert.Equal(3, publisher.Calls);
    }

    [Fact]
    public void Caption_IncludesAffiliateLink()
    {
        var caption = CaptionBuilder.BuildFacebook("Hub chuyển đổi", "Hôm nay mình bóc hộp hub chuyển đổi. Rất gọn.", "https://s.shopee.vn/abc");
        Assert.StartsWith("Hôm nay mình bóc hộp hub chuyển đổi.", caption);
        Assert.Contains("👉 https://s.shopee.vn/abc", caption);
        Assert.Contains("#hubchuyendoi", caption);
        Assert.DoesNotContain("http", CaptionBuilder.BuildFacebook("Hub", "Câu một.", ""));
        var commented = CaptionBuilder.BuildFacebook("Hub", "Câu một.", "https://s.shopee.vn/abc", linkInComment: true);
        Assert.Contains("👉 https://s.shopee.vn/abc", commented); // link vừa ở mô tả...
        Assert.Contains("Link cũng có ở bình luận 👇", commented); // ...vừa ở bình luận
    }
}
