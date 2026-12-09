using System.IO;
using System.Collections.ObjectModel;
using AFIVIDEO.Core.Interfaces;
using AFIVIDEO.Core.Models;
using AFIVIDEO.Infrastructure.Publishing;
using AFIVIDEO.Infrastructure.Storage;
using AFIVIDEO.Wpf.Services;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace AFIVIDEO.Wpf.ViewModels;

public sealed partial class SettingsViewModel(IBootstrapService bootstrap, IScriptAi ai, IDialogService dialogs,
    Workspace workspace, AppPaths paths, ITikTokShop tiktok, IFacebookPages facebook, IElevenLabs elevenLabs) : ObservableObject
{
    // ----- ElevenLabs (giọng đọc) -----
    [ObservableProperty] private string _elevenLabsKeyStatus = "";

    public async Task SaveElevenLabsKeyAsync(string key)
    {
        try
        {
            elevenLabs.SaveKey(key);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.Cryptography.CryptographicException)
        {
            dialogs.ShowError($"Không lưu được key: {ex.Message}");
            return;
        }
        if (key.Length == 0)
        {
            RefreshElevenLabs();
            workspace.SetStatus("Đã xóa API key ElevenLabs.");
            return;
        }
        ElevenLabsKeyStatus = "Đang kiểm tra key...";
        try
        {
            var voices = await elevenLabs.ListVoicesAsync(CancellationToken.None);
            ElevenLabsKeyStatus = $"✔ Đã lưu và kiểm tra (mã hóa theo tài khoản Windows) — tài khoản có {voices.Count} giọng";
            workspace.SetStatus("Đã lưu API key ElevenLabs. Vào bước 4 tích \"Dùng giọng ElevenLabs\" để chọn giọng.");
        }
        catch (UserException ex)
        {
            ElevenLabsKeyStatus = "⚠ Đã lưu nhưng chưa dùng được: " + ex.Message;
        }
    }

    private void RefreshElevenLabs() =>
        ElevenLabsKeyStatus = elevenLabs.HasKey ? "✔ Đã lưu (mã hóa theo tài khoản Windows)" : "Chưa nhập";

    // ----- Facebook (app Meta) -----
    [ObservableProperty] private string _facebookAppId = facebook.Settings.AppId;

    [ObservableProperty] private string _facebookStatus = "";


    public void SaveFacebook(string? appSecret)
    {
        if (FacebookAppId.Trim().Length > 0 && !FacebookAppId.Trim().All(char.IsAsciiDigit))
        {
            dialogs.ShowError("App ID của Meta chỉ gồm chữ số (xem ở trang App settings → Basic).");
            return;
        }
        var settings = facebook.Settings;
        settings.AppId = FacebookAppId;
        try
        {
            facebook.SaveSettings(settings, appSecret);
            RefreshFacebook();
            workspace.SetStatus("Đã lưu cấu hình Facebook.");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            dialogs.ShowError($"Không lưu được cấu hình: {ex.Message}");
        }
    }

    private void RefreshFacebook() =>
        FacebookStatus = facebook.IsConfigured
            ? "✔ Đã cấu hình (App Secret đã mã hóa theo tài khoản Windows)"
            : "Chưa đủ: cần App ID và App Secret." + (facebook.HasAppSecret ? " App Secret đã lưu." : "");

    // ----- TikTok Shop -----
    [ObservableProperty] private string _tikTokAppKey = tiktok.Settings.AppKey;
    [ObservableProperty] private string _tikTokAuthorizeUrl = tiktok.Settings.AuthorizeUrl;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(TikTokRedirectUrl))]
    private int _tikTokPort = tiktok.Settings.CallbackPort;

    [ObservableProperty] private string _tikTokStatus = "";

    /// <summary>Địa chỉ cần khai báo làm Redirect URL của app trên Partner Center.</summary>
    public string TikTokRedirectUrl => $"http://localhost:{TikTokPort}/callback";

    public void SaveTikTok(string? appSecret)
    {
        if (TikTokPort is < 1024 or > 65535)
        {
            dialogs.ShowError("Cổng phải trong khoảng 1024 – 65535.");
            return;
        }
        if (TikTokAuthorizeUrl.Trim().Length > 0 && !TikTokAuthorizeUrl.Trim().StartsWith("https://", StringComparison.OrdinalIgnoreCase))
        {
            dialogs.ShowError("Link ủy quyền phải bắt đầu bằng https:// (copy từ trang app trên TikTok Shop Partner Center).");
            return;
        }
        var settings = tiktok.Settings;
        settings.AppKey = TikTokAppKey;
        settings.AuthorizeUrl = TikTokAuthorizeUrl;
        settings.CallbackPort = TikTokPort;
        try
        {
            tiktok.SaveSettings(settings, appSecret);
            RefreshTikTok();
            workspace.SetStatus("Đã lưu cấu hình TikTok Shop.");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            dialogs.ShowError($"Không lưu được cấu hình: {ex.Message}");
        }
    }

    private void RefreshTikTok() =>
        TikTokStatus = tiktok.IsConfigured
            ? "✔ Đã cấu hình" + (tiktok.HasAppSecret ? " (App Secret đã mã hóa theo tài khoản Windows)" : "")
            : "Chưa đủ: cần App Key, App Secret và link ủy quyền." + (tiktok.HasAppSecret ? " App Secret đã lưu." : "");

    public string DataFolder => paths.Root;
    public ObservableCollection<DependencyStatus> Dependencies { get; } = [];
    public bool IsReady => Dependencies.Count > 0 && Dependencies.All(d => d.IsInstalled);

    [ObservableProperty] private string _keyStatus = "";
    [ObservableProperty] private string _geminiKeyStatus = "";
    [ObservableProperty] private string _installText = "";
    [ObservableProperty] private double _installPercent;
    [ObservableProperty] private bool _installIndeterminate;

    public async Task RefreshAsync()
    {
        var found = await bootstrap.CheckAsync();
        Dependencies.Clear();
        foreach (var item in found)
            Dependencies.Add(item);
        OnPropertyChanged(nameof(IsReady));
        RefreshTikTok();
        RefreshFacebook();
        RefreshElevenLabs();
        KeyStatus = KeyText(AiProvider.Claude);
        GeminiKeyStatus = KeyText(AiProvider.Gemini);
    }

    private string KeyText(AiProvider provider) =>
        ai.HasKey(provider) ? "✔ Đã lưu (mã hóa theo tài khoản Windows)" : "Chưa nhập";

    public async Task SaveKeyAsync(AiProvider provider, string key)
    {
        try
        {
            ai.SaveKey(provider, key);
            // Mới nhập key Gemini mà Claude chưa có key thì chuyển luôn sang Gemini.
            if (key.Length > 0 && !ai.HasKey(ai.Provider))
                ai.Provider = provider;
            workspace.SetStatus(key.Length > 0 ? $"Đã lưu API key {provider}." : $"Đã xóa API key {provider}.");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.Cryptography.CryptographicException)
        {
            dialogs.ShowError($"Không lưu được key: {ex.Message}");
        }
        await RefreshAsync();
    }

    [RelayCommand(IncludeCancelCommand = true)]
    private async Task InstallAsync(CancellationToken ct)
    {
        var progress = new Progress<WorkProgress>(p =>
        {
            InstallIndeterminate = p.Percent < 0;
            if (p.Percent >= 0)
                InstallPercent = p.Percent;
            InstallText = p.Message;
        });
        try
        {
            await Task.Run(() => bootstrap.InstallAsync(progress, ct), ct);
            workspace.SetStatus("Đã cài đủ thư viện. Bấm \"Quét lại\" ở bước 2 nếu clip chưa có ảnh.");
        }
        catch (OperationCanceledException) { InstallText = "Đã dừng, lần sau sẽ tải tiếp."; }
        catch (Exception ex)
        {
            InstallText = "Tải thư viện bị lỗi";
            if (ex is not UserException)
                workspace.Log(ex);
            dialogs.ShowError(ex.Message);
        }
        finally
        {
            InstallIndeterminate = false;
            await RefreshAsync();
        }
    }
}
