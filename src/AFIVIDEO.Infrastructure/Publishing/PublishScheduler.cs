using AFIVIDEO.Core.Interfaces;
using AFIVIDEO.Core.Models;
using AFIVIDEO.Core.Publishing;

namespace AFIVIDEO.Infrastructure.Publishing;

/// <summary>
/// Chạy nền khi app mở: cứ mỗi 15 giây đăng một bài đã đến giờ. Lỗi tạm thời thì thử lại tối đa 3 lần,
/// cách 5 phút. Lỗi ở bước đăng cuối (không rõ đã đăng chưa) thì dừng để tránh đăng trùng.
/// Nền tảng tự hẹn giờ được (Facebook) thì gửi bài ngay, bài chuyển sang Scheduled và tự thành Posted khi tới giờ.
/// </summary>
public sealed class PublishScheduler(IPublishQueue queue, IPostPublisher publisher, Action<Exception>? log = null)
{
    public const int MaxAttempts = 3;
    public static readonly TimeSpan RetryDelay = TimeSpan.FromMinutes(5);
    private static readonly TimeSpan Tick = TimeSpan.FromSeconds(15);

    private readonly SemaphoreSlim _busy = new(1, 1);
    private readonly SemaphoreSlim _wake = new(0, 1);

    /// <summary>Thông báo ngắn cho thanh trạng thái (gọi từ luồng nền).</summary>
    public event Action<string>? Activity;

    public Func<DateTimeOffset> Clock { get; init; } = () => DateTimeOffset.Now;

    /// <summary>Thời gian giả lập một lần đăng ở chế độ chạy thử.</summary>
    public TimeSpan DryRunDelay { get; init; } = TimeSpan.FromSeconds(2);

    public async Task RunAsync(CancellationToken ct)
    {
        await RecoverAsync(ct).ConfigureAwait(false);
        while (!ct.IsCancellationRequested)
        {
            try
            {
                await RunDueAsync(ct).ConfigureAwait(false);
                await RunFollowUpAsync(ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { return; }
            catch (Exception ex) { log?.Invoke(ex); }
            try { await _wake.WaitAsync(Tick, ct).ConfigureAwait(false); }
            catch (OperationCanceledException) { return; }
        }
    }

    /// <summary>Đánh thức vòng chạy ngay (sau khi lên lịch hoặc bấm "Đăng ngay").</summary>
    public void Wake()
    {
        if (_wake.CurrentCount == 0)
            _wake.Release();
    }

    /// <summary>
    /// Lúc mở app: bài đang đăng dở khi app tắt thì không biết đã lên TikTok chưa, đánh dấu lỗi để người dùng kiểm tra;
    /// bài bị lỡ giờ vì app tắt thì dời lại, giữ khoảng cách giữa các bài.
    /// </summary>
    public async Task RecoverAsync(CancellationToken ct)
    {
        var moved = false;
        await queue.UpdateAsync(list =>
        {
            var changed = false;
            foreach (var post in list.Where(p => p.Status == PostStatus.Posting))
            {
                post.Status = PostStatus.Failed;
                post.Error = $"App bị tắt khi đang đăng. Kiểm tra trên {publisher.Platform} trước khi đăng lại.";
                changed = true;
            }
            moved = PostPlanner.Reflow(list, Clock());
            return changed || moved;
        }, ct).ConfigureAwait(false);
        if (moved)
            Activity?.Invoke("Có bài bị lỡ giờ khi app tắt, đã dời lịch và giữ nguyên khoảng cách giữa các bài.");
    }

    public const int MaxFollowUps = 5;

    /// <summary>Đợi sau khi bài lên rồi mới làm việc sau đăng (Facebook cần chút thời gian để reel hiện).</summary>
    public static readonly TimeSpan FollowUpDelay = TimeSpan.FromSeconds(30);
    public static readonly TimeSpan FollowUpRetry = TimeSpan.FromMinutes(2);

    /// <summary>
    /// Làm việc sau đăng cho tối đa một bài (Facebook: bình luận link sản phẩm). Lỗi không làm hỏng bài đã đăng:
    /// ghi chú lỗi, thử lại sau 2 phút, tối đa 5 lần. Trả về true nếu có xử lý.
    /// </summary>
    public async Task<bool> RunFollowUpAsync(CancellationToken ct)
    {
        if (!await _busy.WaitAsync(0, ct).ConfigureAwait(false))
            return false;
        try
        {
            var now = Clock();
            ScheduledPost? post = null;
            await queue.UpdateAsync(list =>
            {
                post = list.FirstOrDefault(p => p.Status == PostStatus.Posted && !p.DryRun
                    && p.PostedAt is { } at && at + FollowUpDelay <= now
                    && (p.NextFollowUpAt is null || p.NextFollowUpAt <= now)
                    && p.FollowUpAttempts < MaxFollowUps && publisher.NeedsFollowUp(p));
                return false;
            }, ct).ConfigureAwait(false);
            if (post is null)
                return false;

            var name = Path.GetFileName(post.VideoPath);
            string? result = null;
            Exception? error = null;
            try { result = await publisher.FollowUpAsync(post, ct).ConfigureAwait(false); }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
            catch (Exception ex)
            {
                error = ex;
                if (ex is not UserException)
                    log?.Invoke(ex);
            }

            var id = post.Id;
            await queue.UpdateAsync(list =>
            {
                if (list.FirstOrDefault(p => p.Id == id) is not { } item)
                    return false;
                item.FollowUpAttempts++;
                if (error is null)
                {
                    item.CommentId = result;
                    item.NextFollowUpAt = null;
                    item.Error = null;
                }
                else
                {
                    item.NextFollowUpAt = Clock() + FollowUpRetry;
                    item.Error = item.FollowUpAttempts < MaxFollowUps
                        ? $"Đã đăng, nhưng chưa bình luận được link (lần {item.FollowUpAttempts}, sẽ thử lại): {error.Message}"
                        : $"Đã đăng, nhưng không bình luận được link sau {MaxFollowUps} lần: {error.Message}";
                }
                return true;
            }, CancellationToken.None).ConfigureAwait(false);
            Activity?.Invoke(error is null ? $"💬 Đã bình luận link sản phẩm vào {name}" : $"Chưa bình luận được link vào {name}: {error.Message}");
            return true;
        }
        finally { _busy.Release(); }
    }

    /// <summary>Đăng tối đa một bài đã đến giờ. Trả về true nếu có xử lý.</summary>
    public async Task<bool> RunDueAsync(CancellationToken ct)
    {
        if (!await _busy.WaitAsync(0, ct).ConfigureAwait(false))
            return false;
        try
        {
            ScheduledPost? post = null;
            var dryRun = publisher.DryRun;
            var now = Clock();
            var remote = false;
            var finished = false;
            await queue.UpdateAsync(list =>
            {
                // Bài đã hẹn trên nền tảng mà tới giờ thì coi như đã đăng.
                foreach (var done in list.Where(p => p.Status == PostStatus.Scheduled && p.ScheduledAt <= now))
                {
                    done.Status = PostStatus.Posted;
                    done.PostedAt = done.ScheduledAt;
                    finished = true;
                }
                post = list.Where(p => p.Status == PostStatus.Waiting && (p.ScheduledAt <= now || publisher.SchedulesRemotely(p.ScheduledAt, now)))
                    .OrderBy(p => p.ScheduledAt).FirstOrDefault();
                if (post is null)
                    return finished;
                remote = post.ScheduledAt > now;
                post.Status = PostStatus.Posting;
                post.Attempts++;
                post.DryRun = dryRun;
                post.Error = null;
                return true;
            }, ct).ConfigureAwait(false);
            if (post is null)
                return false;

            var name = Path.GetFileName(post.VideoPath);
            Activity?.Invoke($"{(remote ? "Đang gửi hẹn giờ" : "Đang đăng")} {name} lên {publisher.Platform}{(dryRun ? " (chạy thử)" : "")}");
            string? videoId = null;
            Exception? error = null;
            try
            {
                if (dryRun)
                {
                    if (!File.Exists(post.VideoPath))
                        throw new UserException($"Không còn file video: {post.VideoPath}");
                    await Task.Delay(DryRunDelay, ct).ConfigureAwait(false);
                    videoId = "";
                }
                else
                {
                    videoId = await publisher.PublishAsync(post, new Progress<string>(m => Activity?.Invoke($"{name}: {m}")), ct).ConfigureAwait(false);
                }
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw; // App đóng: bài để ở trạng thái Posting, lần mở sau sẽ được đánh dấu cần kiểm tra.
            }
            catch (Exception ex)
            {
                error = ex;
                if (ex is not UserException and not PostUncertainException)
                    log?.Invoke(ex);
            }

            var id = post.Id;
            await queue.UpdateAsync(list =>
            {
                var item = list.FirstOrDefault(p => p.Id == id);
                if (item is null)
                    return false;
                if (error is null)
                {
                    if (publisher.Platform == "Facebook")
                        item.FacebookVideoId = videoId;
                    else
                        item.TikTokVideoId = videoId;
                    if (remote)
                        item.Status = PostStatus.Scheduled;
                    else
                    {
                        item.Status = PostStatus.Posted;
                        item.PostedAt = Clock();
                    }
                }
                else if (error is not PostUncertainException && item.Attempts < MaxAttempts)
                {
                    item.Status = PostStatus.Waiting;
                    item.ScheduledAt = Clock() + RetryDelay;
                    item.Error = $"Lần {item.Attempts} lỗi, sẽ thử lại lúc {item.ScheduledAt:HH:mm}: {error.Message}";
                }
                else
                {
                    item.Status = PostStatus.Failed;
                    item.Error = error.Message;
                }
                return true;
            }, CancellationToken.None).ConfigureAwait(false);

            Activity?.Invoke(error is null
                ? remote
                    ? $"📅 {publisher.Platform} sẽ tự đăng {name} lúc {post.ScheduledAt.ToLocalTime():HH:mm dd/MM}{(dryRun ? " (chạy thử, không gửi gì)" : "")}"
                    : $"✔ Đã đăng {name}{(dryRun ? $" (chạy thử, không gửi lên {publisher.Platform})" : "")}"
                : $"Đăng {name} lên {publisher.Platform} lỗi: {error.Message}");
            return true;
        }
        finally { _busy.Release(); }
    }
}
