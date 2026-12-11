using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Security.Cryptography;
using AFIVIDEO.Core.Interfaces;
using AFIVIDEO.Core.Models;
using AFIVIDEO.Core.Publishing;
using AFIVIDEO.Infrastructure.Media;
using AFIVIDEO.Infrastructure.Publishing;
using AFIVIDEO.Wpf.Services;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace AFIVIDEO.Wpf.ViewModels;

/// <summary>Trang Đăng TikTok: liên kết TikTok Shop, tự chọn sản phẩm trong giỏ hàng cho từng video.</summary>
public sealed partial class PublishViewModel : PublishPageViewModel
{
    private readonly ITikTokShop _tiktok;
    private readonly CoverMaker _covers;
    private readonly SemaphoreSlim _coverGate = new(2, 2);

    public PublishViewModel(ITikTokShop tiktok, IPublishQueue queue, IVideoScanner scanner, IMediaService media,
        PublishScheduler scheduler, IDialogService dialogs, Workspace workspace, CoverMaker covers)
        : base(queue, scanner, media, scheduler, dialogs, workspace)
    {
        _tiktok = tiktok;
        _covers = covers;
        RefreshAccount();
    }

    // ================= Ảnh bìa có nhãn =================

    /// <summary>Tự làm ảnh bìa có nhãn tên sản phẩm khi đăng (lưu trong cấu hình TikTok).</summary>
    public bool UseCover
    {
        get => _tiktok.Settings.UseCover;
        set
        {
            var settings = _tiktok.Settings;
            settings.UseCover = value;
            _tiktok.SaveSettings(settings, null);
            OnPropertyChanged();
            foreach (var row in Videos)
            {
                row.ShowCover = value;
                if (value)
                    _ = UpdateCoverAsync(row);
            }
        }
    }

    /// <summary>Dựng lại ảnh xem trước sau khi người dùng ngừng gõ một chút.</summary>
    private async Task UpdateCoverAsync(VideoRow row, int delayMs = 0)
    {
        var label = CoverMaker.Clean(row.CoverLabel);
        try
        {
            if (delayMs > 0)
                await Task.Delay(delayMs);
            if (!UseCover || label != CoverMaker.Clean(row.CoverLabel))
                return; // đã tắt hoặc người dùng còn đang gõ
            if (label.Length == 0)
            {
                row.CoverPreview = null;
                return;
            }
            await _coverGate.WaitAsync();
            try
            {
                var path = await Task.Run(() => _covers.MakeAsync(row.Video.Path, label, CancellationToken.None));
                if (label == CoverMaker.Clean(row.CoverLabel))
                    row.CoverPreview = path;
            }
            finally { _coverGate.Release(); }
        }
        catch (Exception ex)
        {
            Workspace.Log(ex);
            row.CoverPreview = null;
        }
    }

    protected override string Platform => "TikTok";
    protected override int DailyLimit => PostPlanner.DailyLimit;

    public ObservableCollection<ShowcaseProduct> Products { get; } = [];

    // ================= Tài khoản =================

    [ObservableProperty] private string _accountText = "";
    [ObservableProperty] private bool _isConfigured;
    [ObservableProperty] private string _manualCode = "";

    /// <summary>TikTok luôn đăng thật (đã bỏ chế độ chạy thử).</summary>
    public override bool DryRun
    {
        get => false;
        set { }
    }

    public void RefreshAccount()
    {
        IsConfigured = _tiktok.IsConfigured;
        IsConnected = _tiktok.Account is not null;
        AccountText = !IsConfigured
            ? "Chưa cấu hình TikTok Shop. Vào ⚙ Cài đặt để nhập App Key, App Secret và link ủy quyền."
            : _tiktok.Account is { } a
                ? $"✔ Đã liên kết: {a.Name}" + (a.RefreshExpiresAt > DateTimeOffset.MinValue ? $" (hết hạn liên kết {a.RefreshExpiresAt.ToLocalTime():dd/MM/yyyy})" : "")
                : "Chưa liên kết tài khoản TikTok.";
    }

    [RelayCommand(IncludeCancelCommand = true)]
    private async Task ConnectAsync(CancellationToken ct)
    {
        try
        {
            var state = Convert.ToHexString(RandomNumberGenerator.GetBytes(12));
            var url = _tiktok.BuildAuthorizeUrl(state);
            Process.Start(new ProcessStartInfo(url) { UseShellExecute = true })?.Dispose();
            AccountText = "Đang chờ bạn đồng ý trên trình duyệt... (tối đa 5 phút)";
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromMinutes(5));
            var code = await Task.Run(() => _tiktok.WaitForCallbackAsync(state, timeout.Token), timeout.Token);
            await FinishConnectAsync(code, ct);
        }
        catch (OperationCanceledException) { RefreshAccount(); }
        catch (Exception ex) { RefreshAccount(); ShowError(ex); }
    }

    /// <summary>Khi trình duyệt không tự quay về được: dán mã hoặc cả URL sau khi đồng ý.</summary>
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
        var account = await Task.Run(() => _tiktok.ConnectAsync(code, ct), ct);
        RefreshAccount();
        Workspace.SetStatus($"Đã liên kết TikTok: {account.Name}");
        await LoadProductsAsync();
    }

    [RelayCommand]
    private void Disconnect()
    {
        if (!Dialogs.Confirm("Hủy liên kết tài khoản TikTok? Các bài đang chờ sẽ không đăng được cho tới khi liên kết lại."))
            return;
        _tiktok.Disconnect();
        Products.Clear();
        ProductsText = "";
        RefreshAccount();
    }

    // ================= Sản phẩm trong giỏ =================

    [ObservableProperty] private string _productsText = "";

    [RelayCommand]
    private async Task LoadProductsAsync()
    {
        try
        {
            ProductsText = "Đang tải sản phẩm trong giỏ hàng...";
            var list = await Task.Run(() => _tiktok.ListShowcaseAsync(CancellationToken.None));
            Products.Clear();
            foreach (var p in list)
                Products.Add(p);
            ProductsText = list.Count == 0
                ? "Giỏ hàng (showcase) đang trống. Thêm sản phẩm affiliate vào showcase trên TikTok rồi tải lại."
                : $"🛒 {list.Count} sản phẩm trong giỏ hàng";
            MatchProducts(force: false);
        }
        catch (Exception ex)
        {
            ProductsText = "Không tải được sản phẩm.";
            ShowError(ex);
        }
    }

    /// <summary>Tự chọn sản phẩm cho từng video theo tên sản phẩm của dự án.</summary>
    private void MatchProducts(bool force)
    {
        foreach (var row in Videos)
        {
            if (row.ManualProduct && !force)
                continue;
            var match = ProductMatcher.Best(row.Video.ProductName, Products);
            row.Product = match?.Product;
            row.ManualProduct = false;
            row.MatchText = Products.Count == 0 ? ""
                : match is null ? $"⚠ Không thấy \"{row.Video.ProductName}\" trong giỏ, hãy chọn tay"
                : $"Tự khớp {match.Score:P0}";
        }
    }

    /// <summary>Gọi từ giao diện khi người dùng tự đổi sản phẩm trên một video.</summary>
    public static void MarkManual(VideoRow row)
    {
        row.ManualProduct = true;
        row.MatchText = row.Product is null ? "" : "Đã chọn tay";
    }

    // ================= Phần riêng khi lên lịch =================

    protected override void InitRow(VideoRow row)
    {
        row.Caption = CaptionBuilder.Build(row.Video.ProductName, row.Video.ScriptText, row.Video.PostText, row.Video.Hashtags);
        // Tên trên nút giỏ hàng: mặc định là tên sản phẩm người dùng đặt ở bước 1 (ngắn, dễ đọc hơn tên trên Shop).
        row.AnchorTitle = ProductAnchor.Shorten(row.Video.ProductName);
        // Nhãn ảnh bìa: mặc định cũng là tên sản phẩm, sửa riêng được.
        row.CoverLabel = CoverMaker.Clean(row.Video.ProductName);
        row.ShowCover = UseCover;
        row.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(VideoRow.CoverLabel))
                _ = UpdateCoverAsync(row, delayMs: 600);
        };
        if (UseCover)
            _ = UpdateCoverAsync(row);
    }

    protected override void AfterScan() => MatchProducts(force: false);

    protected override async Task BeforeRunAsync()
    {
        if (IsConnected && Products.Count == 0)
            await LoadProductsAsync();
    }

    protected override List<VideoRow>? CheckRows(List<VideoRow> rows)
    {
        var missing = rows.Where(r => r.Product is null).ToList();
        if (DryRun || missing.Count == 0)
            return rows;
        if (missing.Count == rows.Count)
            throw new UserException("Chưa video nào được gắn sản phẩm trong giỏ hàng. Tải sản phẩm và chọn sản phẩm cho từng video.");
        if (!Dialogs.Confirm($"{missing.Count} video chưa gắn được sản phẩm và sẽ bị bỏ qua:\n{string.Join("\n", missing.Take(8).Select(m => "• " + m.FileName))}\n\nTiếp tục lên lịch {rows.Count - missing.Count} video còn lại?"))
            return null;
        return [.. rows.Except(missing)];
    }

    protected override string Describe(VideoRow row) => row.Product?.Title ?? "(không gắn sản phẩm)";

    protected override void Fill(ScheduledPost post, VideoRow row)
    {
        post.ProductId = row.Product?.Id;
        post.ProductTitle = row.Product?.Title;
        post.AnchorTitle = ProductAnchor.For(row.AnchorTitle, row.Product?.Title);
        post.CoverLabel = UseCover ? CoverMaker.Clean(row.CoverLabel) : null;
    }

    protected override string ScheduledMessage(int count, DateTimeOffset first) =>
        $"📅 Đã lên lịch {count} video, bài đầu lúc {first:HH:mm dd/MM}. Giữ app mở để đăng đúng giờ.";
}
