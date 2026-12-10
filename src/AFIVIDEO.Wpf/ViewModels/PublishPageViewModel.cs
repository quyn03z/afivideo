using System.Collections.ObjectModel;
using System.Globalization;
using System.Windows;
using AFIVIDEO.Core.Interfaces;
using AFIVIDEO.Core.Models;
using AFIVIDEO.Core.Publishing;
using AFIVIDEO.Infrastructure.Publishing;
using AFIVIDEO.Wpf.Services;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace AFIVIDEO.Wpf.ViewModels;

/// <summary>
/// Phần chung của trang Đăng TikTok và Đăng Facebook: quét video đã ra lò, ra lệnh lên lịch bằng lời,
/// xếp giờ, và quản lý danh sách lịch đăng.
/// </summary>
public abstract partial class PublishPageViewModel : ObservableObject
{
    protected readonly IPublishQueue Queue;
    protected readonly IVideoScanner Scanner;
    protected readonly IMediaService Media;
    protected readonly PublishScheduler Scheduler;
    protected readonly IDialogService Dialogs;
    protected readonly Workspace Workspace;
    private CancellationTokenSource _thumbs = new();
    private bool _parsing;

    protected PublishPageViewModel(IPublishQueue queue, IVideoScanner scanner, IMediaService media,
        PublishScheduler scheduler, IDialogService dialogs, Workspace workspace)
    {
        Queue = queue;
        Scanner = scanner;
        Media = media;
        Scheduler = scheduler;
        Dialogs = dialogs;
        Workspace = workspace;
        var start = DateTime.Now.AddMinutes(30);
        _startDate = start.Date;
        _startTime = start.ToString("HH:mm", CultureInfo.InvariantCulture);
        queue.Changed += () => Application.Current?.Dispatcher.InvokeAsync(RefreshQueueAsync);
    }

    public ObservableCollection<VideoRow> Videos { get; } = [];
    public ObservableCollection<PostRow> Posts { get; } = [];

    /// <summary>"TikTok" hoặc "Facebook".</summary>
    protected abstract string Platform { get; }

    protected bool IsFacebook => Platform == "Facebook";

    public abstract bool DryRun { get; set; }

    [ObservableProperty] private bool _isConnected;

    /// <summary>Số bài tối đa nền tảng cho đăng qua API trong 24 giờ.</summary>
    protected abstract int DailyLimit { get; }

    /// <summary>Tạo caption, link... mặc định cho video mới quét được.</summary>
    protected abstract void InitRow(VideoRow row);

    /// <summary>Sau khi quét (TikTok: tự khớp sản phẩm).</summary>
    protected virtual void AfterScan() { }

    /// <summary>Trước khi thực hiện lệnh (TikTok: tải sản phẩm trong giỏ).</summary>
    protected virtual Task BeforeRunAsync() => Task.CompletedTask;

    /// <summary>Lọc video thiếu thông tin (sản phẩm, link); trả về null nếu người dùng hủy.</summary>
    protected abstract List<VideoRow>? CheckRows(List<VideoRow> rows);

    /// <summary>Mô tả ngắn một video trong hộp xác nhận.</summary>
    protected abstract string Describe(VideoRow row);

    /// <summary>Ghi thông tin riêng của nền tảng vào bài đăng.</summary>
    protected abstract void Fill(ScheduledPost post, VideoRow row);

    /// <summary>Báo khi chưa liên kết tài khoản (đã nhập cấu hình app vẫn phải đăng nhập tài khoản).</summary>
    protected virtual string NotConnectedMessage =>
        $"Chưa liên kết tài khoản {Platform}. Kéo lên đầu trang và bấm nút Liên kết để đăng nhập, hoặc bật chế độ chạy thử.";

    /// <summary>Lời nhắc sau khi lên lịch.</summary>
    protected abstract string ScheduledMessage(int count, DateTimeOffset first);

    [RelayCommand]
    private void OpenSettings() => Workspace.OpenSettings();

    // ================= Video đã tạo =================

    [ObservableProperty] private string _videosText = "Bấm \"Quét video\" để tìm các video đã ra lò trong mọi dự án.";
    [ObservableProperty] private bool _showQueued;

    partial void OnShowQueuedChanged(bool value) => _ = ScanAsync();

    [RelayCommand]
    private async Task ScanAsync()
    {
        try
        {
            VideosText = "Đang quét...";
            var found = await Task.Run(() => Scanner.ScanAsync(CancellationToken.None));
            var queued = (await Queue.LoadAsync()).Where(p => p.Status is not PostStatus.Canceled and not PostStatus.Failed)
                .GroupBy(p => p.VideoPath, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.Last(), StringComparer.OrdinalIgnoreCase);

            _thumbs.Cancel();
            _thumbs = new CancellationTokenSource();
            var old = Videos.ToDictionary(v => v.Video.Path, StringComparer.OrdinalIgnoreCase);
            Videos.Clear();
            foreach (var video in found)
            {
                // Giữ dòng cũ (caption, sản phẩm đã chọn) chỉ khi thông tin video không đổi; đổi tên sản phẩm ở bước 1 thì dựng lại.
                var row = old.GetValueOrDefault(video.Path);
                if (row is not null && row.Video != video)
                    row = null;
                if (row is null)
                {
                    row = new VideoRow(video);
                    InitRow(row);
                    row.PropertyChanged += (_, e) =>
                    {
                        if (e.PropertyName == nameof(VideoRow.IsSelected))
                            OnPropertyChanged(nameof(PreviewText));
                    };
                }
                row.QueueText = queued.TryGetValue(video.Path, out var post) ? QueueLabel(post) : "";
                if (row.IsQueued && !ShowQueued)
                    continue;
                Videos.Add(row);
                if (row.Thumbnail is null)
                    _ = LoadThumbnailAsync(row, _thumbs.Token);
            }
            AfterScan();
            OnPropertyChanged(nameof(PreviewText));
            var hidden = found.Count - Videos.Count;
            VideosText = found.Count == 0
                ? "Chưa có video nào. Vào 🎬 Tạo video để xào video trước."
                : $"🎞 {Videos.Count} video chưa lên lịch" + (hidden > 0 ? $" (ẩn {hidden} video đã có trong lịch)" : "");
        }
        catch (Exception ex)
        {
            VideosText = "Quét video bị lỗi.";
            ShowError(ex);
        }
    }

    protected static string QueueLabel(ScheduledPost post) => post.Status switch
    {
        PostStatus.Posted => post.DryRun ? "🧪 Đã chạy thử" : "✅ Đã đăng",
        PostStatus.Posting => "📤 Đang đăng",
        PostStatus.Scheduled => $"📅 Đã hẹn {post.ScheduledAt.ToLocalTime():dd/MM HH:mm}",
        _ => $"⏳ Lịch {post.ScheduledAt.ToLocalTime():dd/MM HH:mm}",
    };

    private async Task LoadThumbnailAsync(VideoRow row, CancellationToken ct)
    {
        try { row.Thumbnail = await Task.Run(() => Media.ThumbnailAsync(row.Video.Path, 1.0, false, ct), ct); }
        catch (Exception ex) when (ex is not OutOfMemoryException) { /* Không có ảnh xem trước vẫn đăng được. */ }
    }

    [RelayCommand]
    private void SelectAll()
    {
        var target = !Videos.All(v => v.IsSelected);
        foreach (var v in Videos.Where(v => !v.IsQueued))
            v.IsSelected = target;
    }

    [RelayCommand]
    private void OpenVideo(VideoRow? row)
    {
        if (row is not null)
            Dialogs.Open(row.Video.Path);
    }

    // ================= Lên lịch =================

    [ObservableProperty] private string _command = "";
    [ObservableProperty] private string _commandText = "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(PreviewText))]
    private DateTime? _startDate;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(PreviewText))]
    private string _startTime;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(PreviewText))]
    private int _intervalMinutes = 15;

    /// <summary>Số video lệnh yêu cầu (null = mọi video đã tích, hoặc mọi video nếu chưa tích cái nào).</summary>
    private int? _count;

    partial void OnCommandChanged(string value)
    {
        _parsing = true;
        try
        {
            var request = ScheduleCommand.Parse(value, DateTimeOffset.Now);
            var parts = new List<string>();
            if (request.Interval is { } interval)
            {
                IntervalMinutes = (int)Math.Round(interval.TotalMinutes);
                parts.Add($"cách nhau {Duration(interval)}");
            }
            if (request.Start is { } start)
            {
                StartDate = start.Date;
                StartTime = start.ToString("HH:mm", CultureInfo.InvariantCulture);
                parts.Add($"bắt đầu {start:HH:mm dd/MM}");
            }
            _count = request.Count;
            if (request.Count is { } n)
                parts.Add($"{n} video");
            CommandText = value.Trim().Length == 0 ? ""
                : parts.Count == 0 ? "Chưa hiểu lệnh. Ví dụ: \"đăng mỗi video cách nhau 15 phút, bắt đầu lúc 20h\""
                : "Đã hiểu: " + string.Join(", ", parts);
        }
        finally { _parsing = false; }
        OnPropertyChanged(nameof(PreviewText));
    }

    private static string Duration(TimeSpan t) =>
        t.TotalMinutes < 60 ? $"{t.TotalMinutes:0} phút"
        : t.Minutes == 0 ? $"{t.TotalHours:0} tiếng" : $"{(int)t.TotalHours} tiếng {t.Minutes} phút";

    private DateTimeOffset? Start
    {
        get
        {
            // Nhận "20:00", "20h", "20h30", "8:5".
            var text = (StartTime ?? "").Trim().ToLowerInvariant().Replace('h', ':');
            if (!text.Contains(':'))
                text += ":";
            if (text.EndsWith(':'))
                text += "00";
            var parts = text.Split(':');
            return StartDate is { } date && parts.Length == 2
                && int.TryParse(parts[0], out var h) && int.TryParse(parts[1], out var m) && h is >= 0 and < 24 && m is >= 0 and < 60
                ? new DateTimeOffset(date.Date.AddHours(h).AddMinutes(m))
                : null;
        }
    }

    public string PreviewText
    {
        get
        {
            if (_parsing)
                return "";
            if (Start is not { } start)
                return "⚠ Giờ bắt đầu chưa đúng, nhập dạng 20:00.";
            var count = PickVideos().Count;
            if (count == 0)
                return "Chưa có video nào để lên lịch. Bấm \"Quét video\" trước.";
            var times = PostPlanner.Times(count, start, TimeSpan.FromMinutes(IntervalMinutes));
            var text = $"Sẽ đăng {count} video: " + string.Join(", ", times.Take(6).Select(t => t.ToString("HH:mm"))) + (count > 6 ? $" ... {times[^1]:HH:mm dd/MM}" : "");
            if (start < DateTimeOffset.Now.AddMinutes(-1))
                text += "\n⚠ Giờ bắt đầu đã qua: bài đầu sẽ đăng ngay.";
            return text;
        }
    }

    /// <summary>Video sẽ được lên lịch: đã tích; chưa tích cái nào thì lấy mọi video chưa lên lịch; lệnh có số lượng thì cắt theo đó.</summary>
    private List<VideoRow> PickVideos()
    {
        var pool = Videos.Where(v => !v.IsQueued).ToList();
        var chosen = pool.Any(v => v.IsSelected) ? pool.Where(v => v.IsSelected).ToList() : pool;
        // Đăng video cũ trước, đúng thứ tự đã xào.
        chosen = [.. chosen.OrderBy(v => v.Video.CreatedAt)];
        return _count is { } n ? [.. chosen.Take(n)] : chosen;
    }

    /// <summary>"Thực hiện lệnh": tự quét video rồi lên lịch theo lệnh vừa gõ.</summary>
    [RelayCommand]
    private async Task RunCommandAsync()
    {
        if (Command.Trim().Length > 0 && ScheduleCommand.Parse(Command, DateTimeOffset.Now) is { Interval: null, Start: null, Count: null })
        {
            Dialogs.ShowError("Chưa hiểu lệnh. Ví dụ: \"đăng mỗi video cách nhau 15 phút, bắt đầu lúc 20h\".");
            return;
        }
        await ScanAsync();
        await BeforeRunAsync();
        await ScheduleSelectedAsync();
    }

    [RelayCommand]
    private async Task ScheduleSelectedAsync()
    {
        try
        {
            if (Start is not { } start)
                throw new UserException("Giờ bắt đầu chưa đúng, nhập dạng 20:00.");
            var rows = PickVideos();
            if (rows.Count == 0)
                throw new UserException("Không có video nào để lên lịch. Bấm \"Quét video\" trước.");
            if (!DryRun && !IsConnected)
                throw new UserException(NotConnectedMessage);
            if (CheckRows(rows) is not { } checkedRows)
                return;
            rows = checkedRows;

            var interval = TimeSpan.FromMinutes(Math.Max(1, IntervalMinutes));
            var times = PostPlanner.Times(rows.Count, start, interval);
            var waiting = (await Queue.LoadAsync()).Where(p => p.Status is PostStatus.Waiting or PostStatus.Scheduled).Select(p => p.ScheduledAt);
            if (PostPlanner.MaxPerDay(waiting.Concat(times)) > DailyLimit
                && !Dialogs.Confirm($"Lịch này có hơn {DailyLimit} bài trong 24 giờ. {Platform} giới hạn số bài đăng qua API mỗi ngày, các bài vượt có thể bị lỗi. Vẫn lên lịch?"))
                return;

            var summary = string.Join("\n", rows.Zip(times).Take(10).Select(p => $"• {p.Second:HH:mm dd/MM}  {p.First.FileName}  →  {Describe(p.First)}"));
            if (!Dialogs.Confirm($"Lên lịch {rows.Count} video lên {Platform}{(DryRun ? " (CHẠY THỬ)" : "")}:\n{summary}{(rows.Count > 10 ? "\n..." : "")}"))
                return;

            await AddPostsAsync(rows, times, p => { });
            Workspace.SetStatus(ScheduledMessage(rows.Count, times[0]));
        }
        catch (Exception ex) { ShowError(ex); }
    }

    /// <summary>Đăng ngay một video đã chọn (không cần lệnh hay lịch).</summary>
    [RelayCommand]
    private async Task PostVideoNowAsync(VideoRow? row)
    {
        if (row is null || row.IsQueued)
            return;
        try
        {
            if (!DryRun && !IsConnected)
                throw new UserException(NotConnectedMessage);
            if (CheckRows([row]) is not { Count: 1 })
                return;
            if (!Dialogs.Confirm($"Đăng ngay {row.FileName} lên {Platform}{(DryRun ? " (CHẠY THỬ)" : "")}?\n→ {Describe(row)}"))
                return;
            await AddPostsAsync([row], [DateTimeOffset.Now], p => { });
            Workspace.SetStatus($"📤 Đang gửi {row.FileName} lên {Platform}...");
        }
        catch (Exception ex) { ShowError(ex); }
    }

    /// <summary>Đưa video vào danh sách (đã đăng tay, hoặc chờ đăng) và cập nhật danh sách video.</summary>
    protected async Task AddPostsAsync(List<VideoRow> rows, IReadOnlyList<DateTimeOffset> times, Action<ScheduledPost> extra)
    {
        var posts = rows.Zip(times).Select(p =>
        {
            var post = new ScheduledPost
            {
                VideoPath = p.First.Video.Path,
                ProjectId = p.First.Video.ProjectId,
                ProjectName = p.First.Video.ProjectName,
                Caption = p.First.Caption,
                ScheduledAt = p.Second,
            };
            Fill(post, p.First);
            extra(post);
            return post;
        }).ToList();
        await Queue.UpdateAsync(list =>
        {
            list.AddRange(posts);
            return true;
        });
        foreach (var (row, post) in rows.Zip(posts))
        {
            row.IsSelected = false;
            row.QueueText = QueueLabel(post);
        }
        if (!ShowQueued)
            foreach (var row in rows)
                Videos.Remove(row);
        Scheduler.Wake();
        OnPropertyChanged(nameof(PreviewText));
    }

    // ================= Lịch đăng =================

    [ObservableProperty] private string _queueSummary = "";

    public async Task RefreshQueueAsync()
    {
        var list = await Queue.LoadAsync();
        Posts.Clear();
        static bool Pending(ScheduledPost p) => p.Status is PostStatus.Waiting or PostStatus.Posting or PostStatus.Scheduled;
        // Bài sắp đăng lên đầu, rồi tới bài đã xử lý gần nhất.
        foreach (var post in list.Where(Pending).OrderBy(p => p.ScheduledAt)
                     .Concat(list.Where(p => !Pending(p)).OrderByDescending(p => p.PostedAt ?? p.ScheduledAt).Take(50)))
            Posts.Add(new PostRow(post, IsFacebook));
        var waiting = list.Count(p => p.Status == PostStatus.Waiting);
        var remote = list.Count(p => p.Status == PostStatus.Scheduled);
        var next = list.Where(p => p.Status == PostStatus.Waiting).OrderBy(p => p.ScheduledAt).FirstOrDefault();
        QueueSummary = waiting + remote == 0 ? "Không có bài nào đang chờ."
            : string.Join(" · ", new[]
            {
                waiting > 0 ? $"{waiting} bài chờ app gửi (bài tiếp theo lúc {next!.ScheduledAt.ToLocalTime():HH:mm dd/MM})" : null,
                remote > 0 ? $"{remote} bài {Platform} đã nhận hẹn giờ" : null,
            }.Where(t => t is not null));
    }

    /// <summary>Số bài app còn phải tự gửi (chưa giao cho nền tảng), để hỏi trước khi đóng app.</summary>
    public async Task<int> CountWaitingAsync() => (await Queue.LoadAsync()).Count(p => p.Status is PostStatus.Waiting or PostStatus.Posting);

    [RelayCommand]
    private Task PostNowAsync(PostRow? row) => ChangeAsync(row, p =>
    {
        if (p.Status != PostStatus.Waiting)
            return false;
        p.ScheduledAt = DateTimeOffset.Now;
        return true;
    });

    [RelayCommand]
    private async Task CancelPostAsync(PostRow? row)
    {
        if (row is null)
            return;
        try
        {
            if (row.Post.Status == PostStatus.Scheduled && !await CancelRemoteAsync(row.Post))
                return;
            await ChangeAsync(row, p =>
            {
                if (p.Status is not (PostStatus.Waiting or PostStatus.Scheduled))
                    return false;
                p.Status = PostStatus.Canceled;
                return true;
            });
        }
        catch (Exception ex) { ShowError(ex); }
    }

    /// <summary>Hủy bài đã giao cho nền tảng hẹn giờ; trả về false nếu người dùng thôi.</summary>
    protected virtual Task<bool> CancelRemoteAsync(ScheduledPost post) => Task.FromResult(true);

    [RelayCommand]
    private Task RetryPostAsync(PostRow? row)
    {
        if (row?.Post.Status == PostStatus.Failed && row.Post.Error?.Contains("Kiểm tra", StringComparison.OrdinalIgnoreCase) == true
            && !Dialogs.Confirm($"Bài này có thể đã lên {Platform}. Bạn đã kiểm tra và chắc chắn muốn đăng lại?"))
            return Task.CompletedTask;
        return ChangeAsync(row, p =>
        {
            p.Status = PostStatus.Waiting;
            p.ScheduledAt = DateTimeOffset.Now;
            p.Attempts = 0;
            p.Error = null;
            return true;
        });
    }

    [RelayCommand]
    private async Task ClearDoneAsync()
    {
        if (!Dialogs.Confirm($"Xóa khỏi danh sách các bài đã đăng, đã hủy và bị lỗi? (Không ảnh hưởng tới video trên {Platform}.)"))
            return;
        await Queue.UpdateAsync(list => list.RemoveAll(p => p.Status is PostStatus.Posted or PostStatus.Canceled or PostStatus.Failed) > 0);
    }

    private async Task ChangeAsync(PostRow? row, Func<ScheduledPost, bool> change)
    {
        if (row is null)
            return;
        var id = row.Post.Id;
        await Queue.UpdateAsync(list => list.FirstOrDefault(p => p.Id == id) is { } post && change(post));
        Scheduler.Wake();
    }

    protected void ShowError(Exception ex)
    {
        if (ex is not UserException)
            Workspace.Log(ex);
        Dialogs.ShowError(ex.Message);
    }
}
