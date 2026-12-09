using System.IO;
using System.Collections.ObjectModel;
using System.Globalization;
using AFIVIDEO.Core.Interfaces;
using AFIVIDEO.Core.Models;
using AFIVIDEO.Infrastructure.Storage;
using AFIVIDEO.Wpf.Services;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace AFIVIDEO.Wpf.ViewModels;

/// <summary>Một dòng trong bảng thống kê; số video tính theo khoảng thời gian đang lọc.</summary>
public sealed class ProjectStatsRow(ProjectStats stats, StatsPeriod period, DateTime now)
{
    public ProjectStats Stats { get; } = stats;
    public string Name => Stats.Name;
    public int Clips => Stats.Clips;
    public int Scripts => Stats.Scripts;
    public int Videos { get; } = stats.Videos.Count(v => StatsPeriods.Contains(period, v.CreatedAt, now));
    public int TotalVideos => Stats.Videos.Count;
    public DateTime? LastRender => Stats.Videos.Count > 0 ? Stats.Videos.Max(v => v.CreatedAt) : null;
    public string LastRenderText => LastRender is { } at ? StatisticsViewModel.When(at, now) : "Chưa xào";
    public long Bytes => Stats.Videos.Sum(v => v.Bytes);
    public string SizeText => StatisticsViewModel.Size(Bytes);
}

public sealed partial class StatisticsViewModel(RenderLibrary library, IPublishQueue tikTokQueue, IPublishQueue facebookQueue,
    IDialogService dialogs, Workspace workspace) : ObservableObject
{
    private static readonly CultureInfo Vi = CultureInfo.GetCultureInfo("vi-VN");
    private IReadOnlyList<ProjectStats> _stats = [];

    /// <summary>Do MainViewModel gán: mở công thức ở bước 1.</summary>
    public Func<Guid, Task>? OpenProject { get; set; }

    /// <summary>Do MainViewModel gán: báo bước 4 bỏ các video đã bị xóa khỏi danh sách.</summary>
    public Action? VideosDeleted { get; set; }

    public Option[] Periods { get; } =
    [
        new(StatsPeriod.Today, "Hôm nay"), new(StatsPeriod.Days7, "7 ngày qua"),
        new(StatsPeriod.Days30, "30 ngày qua"), new(StatsPeriod.All, "Tất cả"),
    ];

    public Option[] CleanupChoices { get; } =
    [
        new(StatsPeriod.Today, "Giữ video hôm nay, xóa video cũ hơn"),
        new(StatsPeriod.Days7, "Giữ video 7 ngày gần nhất, xóa video cũ hơn"),
        new(StatsPeriod.Days30, "Giữ video 30 ngày gần nhất, xóa video cũ hơn"),
        new(StatsPeriod.All, "Xóa tất cả video"),
    ];

    [ObservableProperty] private StatsPeriod _period = StatsPeriod.All;
    [ObservableProperty] private StatsPeriod _cleanupKeep = StatsPeriod.Days7;
    [ObservableProperty] private bool _busy;
    [ObservableProperty] private string _projectCount = "–";
    [ObservableProperty] private string _videoCount = "–";
    [ObservableProperty] private string _videoSubtitle = "";
    [ObservableProperty] private string _durationText = "–";
    [ObservableProperty] private string _sizeText = "–";
    [ObservableProperty] private string _sizeSubtitle = "";
    [ObservableProperty] private string _updatedText = "";

    public ObservableCollection<ProjectStatsRow> Rows { get; } = [];
    public bool IsEmpty => Rows.Count == 0 && !Busy;

    partial void OnPeriodChanged(StatsPeriod value) => Show();
    partial void OnBusyChanged(bool value) => OnPropertyChanged(nameof(IsEmpty));

    [RelayCommand]
    public async Task RefreshAsync()
    {
        if (Busy)
            return;
        Busy = true;
        try
        {
            _stats = await Task.Run(() => library.ScanAsync(CancellationToken.None));
            Show();
            UpdatedText = $"Cập nhật lúc {DateTime.Now:HH:mm:ss}";
        }
        catch (Exception ex)
        {
            workspace.Log(ex);
            dialogs.ShowError($"Không đọc được thống kê: {ex.Message}");
        }
        finally { Busy = false; }
    }

    private void Show()
    {
        var now = DateTime.Now;
        var videos = _stats.SelectMany(s => s.Videos).ToList();
        var inPeriod = videos.Where(v => StatsPeriods.Contains(Period, v.CreatedAt, now)).ToList();
        ProjectCount = _stats.Count.ToString("N0", Vi);
        VideoCount = inPeriod.Count.ToString("N0", Vi);
        VideoSubtitle = Period == StatsPeriod.All
            ? $"Hôm nay: {videos.Count(v => v.CreatedAt >= now.Date):N0}"
            : $"{Label(Period)} • Tổng: {videos.Count:N0}";
        DurationText = Duration(inPeriod.Sum(v => v.Seconds));
        SizeText = Size(videos.Sum(v => v.Bytes));
        SizeSubtitle = "Video trong thư mục của app";

        Rows.Clear();
        foreach (var row in _stats.Select(s => new ProjectStatsRow(s, Period, now))
                     .OrderByDescending(r => r.LastRender ?? DateTime.MinValue))
            Rows.Add(row);
        OnPropertyChanged(nameof(IsEmpty));
    }

    private string Label(StatsPeriod period) => Periods.First(p => (StatsPeriod)p.Value == period).Label;

    [RelayCommand]
    private async Task OpenAsync(ProjectStatsRow? row)
    {
        if (row is not null && OpenProject is { } open)
            await open(row.Stats.Id);
    }

    [RelayCommand]
    private Task CleanupAllAsync() => CleanupAsync(null);

    [RelayCommand]
    private Task CleanupProjectAsync(ProjectStatsRow? row) => row is null ? Task.CompletedTask : CleanupAsync(row);

    private async Task CleanupAsync(ProjectStatsRow? row)
    {
        if (Busy)
            return;
        Busy = true;
        try
        {
            _stats = await Task.Run(() => library.ScanAsync(CancellationToken.None)); // Số liệu mới nhất trước khi xóa.
            var pending = await PendingVideosAsync();
            var keepSince = StatsPeriods.Since(CleanupKeep, DateTime.Now);
            var plan = CleanupPlan.Create(_stats, row?.Stats.Id, keepSince, pending);
            var scope = row is null ? "tất cả công thức" : $"công thức \"{row.Name}\"";
            if (plan.Videos.Count == 0)
            {
                // Báo rõ bằng hộp thoại: chỉ ghi ở thanh trạng thái thì dễ tưởng nút không chạy.
                var oldest = _stats.Where(s => row is null || s.Id == row.Stats.Id).SelectMany(s => s.Videos)
                    .Select(v => (DateTime?)v.CreatedAt).Min();
                var info = oldest is null
                    ? $"Không có video nào ở {scope}."
                    : $"Không có video nào cần dọn ở {scope}: video cũ nhất làm ngày {oldest:dd/MM/yyyy}, "
                      + (keepSince is { } keep && oldest >= keep
                          ? $"vẫn nằm trong khoảng được giữ lại (từ {keep:dd/MM/yyyy} đến nay)."
                          : "các video cũ hơn đều đang chờ đăng nên được giữ lại.")
                      + (plan.SkippedPending > 0 ? $"\n\n{plan.SkippedPending} video đang chờ đăng TikTok/Facebook nên được giữ lại." : "")
                      + "\n\nMuốn dọn bớt thì chọn \"Giữ video hôm nay\" hoặc \"Xóa tất cả video\" rồi bấm lại.";
                dialogs.ShowInfo(info);
                return;
            }

            var when = keepSince is { } since ? $"làm trước {since:dd/MM/yyyy}" : "(tất cả)";
            var message = $"Xóa vĩnh viễn {plan.Videos.Count:N0} video {when} của {scope}, giải phóng {Size(plan.Bytes)}?\n\n"
                + (plan.SkippedPending > 0 ? $"• Giữ lại {plan.SkippedPending} video đang chờ đăng TikTok/Facebook.\n" : "")
                + "• Video đã xóa sẽ không còn trong danh sách lên lịch đăng.\n\nKhông thể hoàn tác.";
            if (!dialogs.Confirm(message, "Xóa video", danger: true))
                return;

            var result = await Task.Run(() => RenderLibrary.Delete(plan.Videos));
            workspace.SetStatus($"Đã xóa {result.Deleted:N0} video, giải phóng {Size(result.Bytes)}."
                + (result.Failed > 0 ? $" {result.Failed} video đang được mở ở chỗ khác nên chưa xóa được." : ""));
            VideosDeleted?.Invoke();
            _stats = await Task.Run(() => library.ScanAsync(CancellationToken.None));
            Show();
        }
        catch (Exception ex)
        {
            workspace.Log(ex);
            dialogs.ShowError($"Dọn video bị lỗi: {ex.Message}");
        }
        finally { Busy = false; }
    }

    /// <summary>Video đang chờ đăng (chưa lên nền tảng) thì không được xóa.</summary>
    private async Task<IReadOnlySet<string>> PendingVideosAsync()
    {
        var pending = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var queue in new[] { tikTokQueue, facebookQueue })
            foreach (var post in await queue.LoadAsync())
                if (post.Status is PostStatus.Waiting or PostStatus.Posting or PostStatus.Scheduled)
                    pending.Add(Path.GetFullPath(post.VideoPath));
        return pending;
    }

    internal static string Size(long bytes) => bytes switch
    {
        >= 1L << 30 => $"{bytes / (double)(1L << 30):0.0} GB",
        >= 1L << 20 => $"{bytes / (double)(1L << 20):0} MB",
        > 0 => $"{Math.Max(1, bytes / 1024):0} KB",
        _ => "0 MB",
    };

    internal static string Duration(double seconds)
    {
        var t = TimeSpan.FromSeconds(Math.Round(seconds));
        return t.TotalHours >= 1 ? $"{(int)t.TotalHours}g {t.Minutes:00}p" : t.TotalMinutes >= 1 ? $"{t.Minutes}p {t.Seconds:00}s" : $"{t.Seconds}s";
    }

    internal static string When(DateTime at, DateTime now) =>
        at.Date == now.Date ? $"Hôm nay {at:HH:mm}"
        : at.Date == now.Date.AddDays(-1) ? $"Hôm qua {at:HH:mm}"
        : at.ToString("dd/MM/yyyy HH:mm", Vi);
}
