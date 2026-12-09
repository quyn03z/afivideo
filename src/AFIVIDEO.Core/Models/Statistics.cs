namespace AFIVIDEO.Core.Models;

/// <summary>Khoảng thời gian để lọc thống kê, và mốc giữ lại khi dọn video cũ.</summary>
public enum StatsPeriod { Today, Days7, Days30, All }

public static class StatsPeriods
{
    /// <summary>Mốc bắt đầu của khoảng (theo giờ máy); null = mọi thời điểm. "7 ngày" gồm cả hôm nay.</summary>
    public static DateTime? Since(StatsPeriod period, DateTime now) => period switch
    {
        StatsPeriod.Today => now.Date,
        StatsPeriod.Days7 => now.Date.AddDays(-6),
        StatsPeriod.Days30 => now.Date.AddDays(-29),
        _ => null,
    };

    public static bool Contains(StatsPeriod period, DateTime at, DateTime now) =>
        Since(period, now) is not { } since || at >= since;
}

/// <summary>Một video đã xào nằm trong thư mục của app.</summary>
public sealed record RenderedVideo(string Path, DateTime CreatedAt, long Bytes, double Seconds);

/// <summary>Số liệu của một công thức: nguyên liệu, kịch bản và mọi video đã xào.</summary>
public sealed record ProjectStats(Guid Id, string Name, int Clips, int Scripts, IReadOnlyList<RenderedVideo> Videos);

/// <summary>Các video sẽ bị xóa khi dọn, và số video được giữ lại vì đang chờ đăng.</summary>
public sealed record CleanupPlan(IReadOnlyList<RenderedVideo> Videos, int SkippedPending)
{
    public long Bytes => Videos.Sum(v => v.Bytes);

    /// <summary>
    /// Chọn video làm trước mốc <paramref name="keepSince"/> (null = tất cả), bỏ qua video đang chờ đăng.
    /// </summary>
    public static CleanupPlan Create(IEnumerable<ProjectStats> projects, Guid? project, DateTime? keepSince,
        IReadOnlySet<string> pending)
    {
        var candidates = projects
            .Where(p => project is null || p.Id == project)
            .SelectMany(p => p.Videos)
            .Where(v => keepSince is not { } since || v.CreatedAt < since)
            .ToList();
        var delete = candidates.Where(v => !pending.Contains(v.Path)).ToList();
        return new CleanupPlan(delete, candidates.Count - delete.Count);
    }
}

public sealed record CleanupResult(int Deleted, long Bytes, int Failed);
