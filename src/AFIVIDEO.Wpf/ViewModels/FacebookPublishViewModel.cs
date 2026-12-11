using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Security.Cryptography;
using AFIVIDEO.Core.Interfaces;
using AFIVIDEO.Core.Models;
using AFIVIDEO.Core.Publishing;
using AFIVIDEO.Infrastructure.Publishing;
using AFIVIDEO.Wpf.Services;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace AFIVIDEO.Wpf.ViewModels;

/// <summary>
/// Trang Đăng Facebook: liên kết tài khoản Meta, chọn Trang, lên lịch Reels kèm link affiliate.
/// Bài hẹn từ 15 phút tới 28 ngày được gửi ngay để Facebook tự đăng (tắt app vẫn đăng).
/// </summary>
public sealed partial class FacebookPublishViewModel : PublishPageViewModel
{
    private readonly IFacebookPages _facebook;
    private bool _loadingPages;

    public FacebookPublishViewModel(IFacebookPages facebook, IPublishQueue queue, IVideoScanner scanner, IMediaService media,
        PublishScheduler scheduler, IDialogService dialogs, Workspace workspace)
        : base(queue, scanner, media, scheduler, dialogs, workspace)
    {
        _facebook = facebook;
        RefreshAccount();
    }

    protected override string Platform => "Facebook";

    protected override string NotConnectedMessage => IsConfigured
        ? "Đã có App ID và App Secret, nhưng CHƯA LIÊN KẾT tài khoản Facebook.\n\n"
          + "Kéo lên đầu trang này, bấm \"🔑 Mở Graph API Explorer\", tạo User Token có đủ quyền, dán vào ô token rồi bấm Xác nhận."
        : "Chưa cấu hình app Meta. Vào ⚙ Cài đặt → mục Facebook, nhập App ID và App Secret rồi bấm \"Lưu cấu hình Facebook\".";

    protected override int DailyLimit => FacebookClient.DailyLimit;

    public ObservableCollection<FacebookPage> Pages { get; } = [];

    [ObservableProperty] private string _accountText = "";
    [ObservableProperty] private bool _isConfigured;
    [ObservableProperty] private string _manualCode = "";
    [ObservableProperty] private FacebookPage? _selectedPage;

    partial void OnSelectedPageChanged(FacebookPage? value)
    {
        if (!_loadingPages && value is not null)
        {
            _facebook.SelectPage(value.Id);
            Workspace.SetStatus($"Sẽ đăng Reels lên Trang: {value.Name}");
        }
    }

    /// <summary>Facebook luôn đăng thật (không có chế độ chạy thử).</summary>
    public override bool DryRun
    {
        get => false;
        set { }
    }

    public bool LabelAi
    {
        get => _facebook.Settings.LabelAi;
        set
        {
            var settings = _facebook.Settings;
            settings.LabelAi = value;
            _facebook.SaveSettings(settings, null);
            OnPropertyChanged();
        }
    }

    /// <summary>Tự bình luận link sản phẩm vào reel sau khi đăng (mô tả sẽ mời xem link ở bình luận).</summary>
    public bool CommentLink
    {
        get => _facebook.Settings.CommentLink;
        set
        {
            var settings = _facebook.Settings;
            settings.CommentLink = value;
            _facebook.SaveSettings(settings, null);
            OnPropertyChanged();
            foreach (var row in Videos)
                row.Caption = CaptionFor(row);
        }
    }

    private string CaptionFor(VideoRow row) =>
        CaptionBuilder.BuildFacebook(row.Video.ProductName, row.Video.ScriptText, row.AffiliateLink, linkInComment: CommentLink,
            postText: row.Video.PostText, hashtags: row.Video.Hashtags);

    public void RefreshAccount()
    {
        IsConfigured = _facebook.IsConfigured;
        var account = _facebook.Account;
        IsConnected = account?.SelectedPage is not null;
        _loadingPages = true;
        Pages.Clear();
        foreach (var page in account?.Pages ?? [])
            Pages.Add(page);
        SelectedPage = account?.SelectedPage is { } selected ? Pages.FirstOrDefault(p => p.Id == selected.Id) : null;
        _loadingPages = false;
        AccountText = !IsConfigured
            ? "Chưa cấu hình Facebook. Vào ⚙ Cài đặt để nhập App ID và App Secret của app Meta."
            : account is not null
                ? $"✔ Đã liên kết: {account.UserName} · {account.Pages.Count} Trang có quyền đăng"
                : "Chưa liên kết tài khoản Facebook.";
        OnPropertyChanged(nameof(LabelAi));
        OnPropertyChanged(nameof(CommentLink));
    }

    /// <summary>Mở Graph API Explorer (đúng app Meta) để tạo user token.</summary>
    [RelayCommand]
    private void OpenExplorer()
    {
        try { Process.Start(new ProcessStartInfo(_facebook.ExplorerUrl) { UseShellExecute = true })?.Dispose(); }
        catch (Exception ex) { ShowError(ex); }
    }

    /// <summary>Dán access token lấy từ Graph API Explorer.</summary>
    [RelayCommand]
    private async Task ConnectManualAsync()
    {
        try
        {
            await FinishConnectAsync(ManualCode, CancellationToken.None);
            ManualCode = "";
        }
        catch (Exception ex) { RefreshAccount(); ShowError(ex); }
    }

    private async Task FinishConnectAsync(string code, CancellationToken ct)
    {
        var account = await Task.Run(() => _facebook.ConnectAsync(code, ct), ct);
        RefreshAccount();
        // Vừa liên kết lại (có thể đã cấp thêm quyền): thử bình luận lại các reel chưa có link.
        await Queue.UpdateAsync(list => list.Where(NeedsComment).Select(ResetComment).Count() > 0);
        Scheduler.Wake();
        Workspace.SetStatus($"Đã liên kết Facebook: {account.UserName}, đăng lên Trang {account.SelectedPage?.Name}");
    }

    [RelayCommand]
    private void Disconnect()
    {
        if (!Dialogs.Confirm("Hủy liên kết Facebook? Bài đã hẹn giờ trên Facebook vẫn sẽ được Facebook đăng; bài đang chờ app gửi sẽ không đăng được cho tới khi liên kết lại."))
            return;
        _facebook.Disconnect();
        RefreshAccount();
    }

    // ================= Bình luận link =================

    private static bool NeedsComment(ScheduledPost p) => p.Status == PostStatus.Posted && !p.DryRun && p.CommentId is null
        && !string.IsNullOrEmpty(p.AffiliateLink) && !string.IsNullOrEmpty(p.FacebookVideoId);

    private static bool ResetComment(ScheduledPost p)
    {
        p.FollowUpAttempts = 0;
        p.NextFollowUpAt = null;
        p.Error = "Đang chờ bình luận lại link...";
        return true;
    }

    [RelayCommand]
    private async Task RetryCommentAsync(PostRow? row)
    {
        if (row is null)
            return;
        var id = row.Post.Id;
        await Queue.UpdateAsync(list => list.FirstOrDefault(p => p.Id == id) is { } post && NeedsComment(post) && ResetComment(post));
        Scheduler.Wake();
        Workspace.SetStatus("💬 Sẽ bình luận lại link trong vài giây.");
    }

    // ================= Phần riêng khi lên lịch =================

    protected override void InitRow(VideoRow row)
    {
        row.AffiliateLink = row.Video.AffiliateLink;
        row.Caption = CaptionFor(row);
        row.PropertyChanged += (_, e) =>
        {
            // Đổi link thì cập nhật link trong caption (nếu caption còn chứa link cũ).
            if (e.PropertyName == nameof(VideoRow.AffiliateLink))
                row.Caption = CaptionFor(row);
        };
    }

    protected override List<VideoRow>? CheckRows(List<VideoRow> rows)
    {
        if (SelectedPage is null)
            throw new UserException("Chưa chọn Trang Facebook để đăng.");
        var tooLong = rows.Where(r => r.Video.ScriptText.Length > 0 && Core.Editing.ScriptText.EstimateSeconds(r.Video.ScriptText) > 88).ToList();
        if (tooLong.Count > 0 && !Dialogs.Confirm($"{tooLong.Count} video có thể dài hơn 90 giây – Facebook chỉ nhận Reels 3–90 giây và sẽ báo lỗi các video này. Vẫn tiếp tục?"))
            return null;
        var noLink = rows.Count(r => r.AffiliateLink.Trim().Length == 0);
        if (noLink > 0 && !Dialogs.Confirm($"{noLink} video chưa có link affiliate (nhập ở bước 1 của dự án hoặc ngay trong danh sách video). Đăng không kèm link?"))
            return null;
        return rows;
    }

    protected override string Describe(VideoRow row) => row.AffiliateLink.Trim().Length == 0 ? "(không link)"
        : CommentLink ? "💬 tự bình luận link sản phẩm" : "🔗 link trong mô tả";

    protected override void Fill(ScheduledPost post, VideoRow row)
    {
        var link = row.AffiliateLink.Trim();
        post.AffiliateLink = link.Length > 0 ? link : null;
        post.ProductTitle = row.Video.ProductName;
    }

    protected override string ScheduledMessage(int count, DateTimeOffset first) =>
        $"📅 Đã lên lịch {count} reel, bài đầu lúc {first:HH:mm dd/MM}. Bài hẹn trước từ 15 phút trở lên sẽ được gửi ngay để Facebook tự đăng đúng giờ.";

    protected override async Task<bool> CancelRemoteAsync(ScheduledPost post)
    {
        if (!Dialogs.Confirm("Bài này đã được hẹn giờ trên Facebook. Hủy sẽ xóa reel đã hẹn khỏi Trang. Tiếp tục?"))
            return false;
        if (!post.DryRun && post.FacebookVideoId is { Length: > 0 } id)
            await Task.Run(() => _facebook.DeleteVideoAsync(id, CancellationToken.None));
        return true;
    }
}
