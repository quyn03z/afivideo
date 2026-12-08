using AFIVIDEO.Core.Models;

namespace AFIVIDEO.Core.Publishing;

public static class PostPlanner
{
    /// <summary>TikTok giới hạn số bài đăng qua API mỗi ngày (khoảng 15, tùy tài khoản).</summary>
    public const int DailyLimit = 15;

    public static readonly TimeSpan MinInterval = TimeSpan.FromMinutes(1);

    /// <summary>Giờ đăng cho <paramref name="count"/> video: bắt đầu từ <paramref name="start"/>, cách đều nhau.</summary>
    public static IReadOnlyList<DateTimeOffset> Times(int count, DateTimeOffset start, TimeSpan interval)
    {
        if (interval < MinInterval)
            interval = MinInterval;
        return [.. Enumerable.Range(0, Math.Max(0, count)).Select(i => start + interval * i)];
    }

    /// <summary>Số bài nhiều nhất rơi vào cùng một khoảng 24 giờ, để cảnh báo vượt giới hạn của TikTok.</summary>
    public static int MaxPerDay(IEnumerable<DateTimeOffset> times)
    {
        var sorted = times.Order().ToList();
        var best = 0;
        for (int i = 0, j = 0; i < sorted.Count; i++)
        {
            while (sorted[i] - sorted[j] >= TimeSpan.FromDays(1))
                j++;
            best = Math.Max(best, i - j + 1);
        }
        return best;
    }

    /// <summary>
    /// App bị tắt qua giờ đăng: dời các bài đang chờ sao cho bài trễ nhất đăng sau <paramref name="now"/> một chút,
    /// giữ nguyên khoảng cách giữa các bài, thay vì đăng dồn một lúc. Trả về true nếu có dời.
    /// </summary>
    public static bool Reflow(IList<ScheduledPost> posts, DateTimeOffset now)
    {
        var waiting = posts.Where(p => p.Status == PostStatus.Waiting).OrderBy(p => p.ScheduledAt).ToList();
        if (waiting.Count == 0 || waiting[0].ScheduledAt >= now - TimeSpan.FromMinutes(2))
            return false;
        var shift = now + MinInterval - waiting[0].ScheduledAt;
        foreach (var post in waiting)
            post.ScheduledAt += shift;
        return true;
    }
}
