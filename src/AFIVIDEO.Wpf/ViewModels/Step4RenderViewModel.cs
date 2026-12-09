using System.Collections.ObjectModel;
using System.IO;
using System.Windows.Media;
using AFIVIDEO.Core.Editing;
using AFIVIDEO.Core.Interfaces;
using AFIVIDEO.Core.Models;
using AFIVIDEO.Infrastructure.Media;
using AFIVIDEO.Infrastructure.Storage;
using AFIVIDEO.Wpf.Services;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace AFIVIDEO.Wpf.ViewModels;

/// <summary>Một video đã dựng xong, hiển thị dạng thẻ có ảnh đầu và thời lượng.</summary>
public sealed partial class OutputFile(string filePath) : ObservableObject
{
    public string FilePath { get; } = filePath;
    public string Name => Path.GetFileName(FilePath);

    [ObservableProperty] private string? _thumbnail;
    [ObservableProperty] private string _durationText = "";
}

/// <summary>Một sound trong kho hiệu ứng, có ô tích để chọn.</summary>
public sealed partial class SoundItem(SoundEffect sound, string categoryLabel) : ObservableObject
{
    public SoundEffect Sound { get; } = sound;
    public string Name => Sound.Name;
    public string CategoryLabel { get; } = categoryLabel;
    public bool IsCustom => Sound.IsCustom;

    [ObservableProperty] private bool _isSelected;
}

/// <summary>Một nhãn dán trong kho, kèm kích thước ảnh để xem trước.</summary>
public sealed class StickerItem(Sticker sticker, int width, int height)
{
    public Sticker Sticker { get; } = sticker;
    public string Name => Sticker.Name;
    public string ImagePath => Sticker.Path;
    public bool IsCustom => Sticker.IsCustom;
    public int Width { get; } = width;
    public int Height { get; } = height;
}

public sealed partial class Step4RenderViewModel(IVideoComposer composer, ITtsService tts, IMediaService media,
    ISoundLibrary soundLibrary, IStickerLibrary stickerLibrary, IDialogService dialogs, Workspace workspace, AppPaths paths,
    IElevenLabs elevenLabs, OutputFolderStore outputFolder)
    : ObservableObject, IProjectStep
{
    /// <summary>Khung xem trước nhãn dán: 1080x1920 thu nhỏ 1/5.</summary>
    public const double PreviewScale = 0.2;

    private string _stickerId = "mui-ten-cam";
    private bool _stickersLoaded;

    public ObservableCollection<StickerItem> Stickers { get; } = [];

    public Option[] StickerDirections { get; } =
    [
        new(StickerDirection.Down, "⬇ Chỉ xuống"), new(StickerDirection.DownLeft, "↙ Chéo trái xuống"),
        new(StickerDirection.DownRight, "↘ Chéo phải xuống"), new(StickerDirection.Left, "⬅ Sang trái"), new(StickerDirection.Right, "➡ Sang phải"),
    ];

    public Option[] StickerMotions { get; } =
    [
        new(StickerMotion.Bounce, "🦘 Nhảy nhảy về phía chỉ"), new(StickerMotion.Shake, "〰 Lắc lắc"),
        new(StickerMotion.Blink, "✨ Nhấp nháy"), new(StickerMotion.None, "⏸ Đứng yên"),
    ];

    public Option[] StickerTimings { get; } =
    [
        new(StickerTiming.Cta, "🛒 Đoạn chốt đơn (câu cuối)"), new(StickerTiming.Always, "🎬 Suốt video"),
    ];

    [ObservableProperty] private bool _stickerEnabled = true;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(StickerPreview))]
    private StickerItem? _selectedSticker;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(StickerPreview))]
    private double _stickerX = 16;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(StickerPreview))]
    private double _stickerY = 79;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(StickerPreview))]
    private int _stickerSize = 220;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(StickerPreview))]
    private StickerDirection _stickerDirection;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(StickerPreview))]
    private StickerMotion _stickerMotion;

    [ObservableProperty] private StickerTiming _stickerTiming;

    /// <summary>Vị trí, cỡ, góc nhãn dán trong khung xem trước; tính giống hệt lúc dựng video.</summary>
    public StickerPlan? StickerPreview => SelectedSticker is { } s
        ? StickerPlanner.Plan(CreateRenderConfig(), [], s.ImagePath, s.Width, s.Height)
        : null;

    [RelayCommand]
    private void StickerPreset(string? preset)
    {
        (StickerX, StickerY, StickerDirection) = preset switch
        {
            "center" => (50.0, 55.0, StickerDirection.Down),
            "right" => (80.0, 79.0, StickerDirection.DownLeft),
            _ => (16.0, 79.0, StickerDirection.Down), // ngay trên giỏ hàng TikTok (góc dưới trái, ~88% chiều cao)
        };
    }

    [RelayCommand]
    private async Task ImportStickersAsync()
    {
        var files = dialogs.PickFiles("Chọn ảnh nhãn dán (nên là PNG nền trong suốt, mũi tên chỉ xuống)", "Ảnh|*.png;*.webp;*.gif;*.jpg;*.jpeg");
        foreach (var file in files)
        {
            try
            {
                var sticker = await stickerLibrary.ImportAsync(file);
                var item = ToItem(sticker);
                Stickers.Add(item);
                SelectedSticker = item;
            }
            catch (Exception ex) { ShowError(ex); }
        }
    }

    [RelayCommand]
    private async Task DeleteStickerAsync(StickerItem? item)
    {
        if (item is not { IsCustom: true } || !dialogs.Confirm($"Xóa nhãn dán \"{item.Name}\" khỏi kho?"))
            return;
        try
        {
            await stickerLibrary.DeleteAsync(item.Sticker.Id);
            Stickers.Remove(item);
            if (SelectedSticker == item)
                SelectedSticker = Stickers.FirstOrDefault();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            dialogs.ShowError($"Không xóa được nhãn dán: {ex.Message}");
        }
    }

    private static StickerItem ToItem(Sticker sticker)
    {
        var (w, h) = StickerLibrary.ReadPngSize(sticker.Path);
        return new StickerItem(sticker, w, h);
    }

    private async Task LoadStickersAsync()
    {
        try
        {
            var list = await stickerLibrary.ListAsync();
            Stickers.Clear();
            foreach (var sticker in list)
            {
                try { Stickers.Add(ToItem(sticker)); }
                catch (Exception ex) when (ex is IOException or InvalidDataException) { workspace.Log(ex); }
            }
            _stickersLoaded = true;
            SelectedSticker = Stickers.FirstOrDefault(s => s.Sticker.Id == _stickerId) ?? Stickers.FirstOrDefault();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            workspace.Log(ex);
        }
    }

    private HashSet<string> _selectedSounds = [];
    private bool _soundsLoaded;
    private bool _soundsLoading;

    public ObservableCollection<SoundItem> Sounds { get; } = [];

    public Option[] SfxCategories { get; } =
    [
        new(SfxCategory.Whoosh, "💨 Chuyển cảnh"), new(SfxCategory.Pop, "✨ Nhấn mạnh"),
        new(SfxCategory.Ding, "🔔 Gây chú ý"), new(SfxCategory.Money, "💰 Giá / Ưu đãi"),
        new(SfxCategory.Click, "👆 Bấm mua"), new(SfxCategory.Success, "✅ Chốt đơn"),
    ];

    [ObservableProperty] private bool _sfxEnabled = true;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(UseAllSounds), nameof(UseSelectedSounds))]
    private SfxMode _sfxMode;

    [ObservableProperty] private int _sfxVolume = 50;
    [ObservableProperty] private SfxCategory _uploadCategory = SfxCategory.Pop;

    public bool UseAllSounds
    {
        get => SfxMode == SfxMode.All;
        set { if (value) SfxMode = SfxMode.All; }
    }

    public bool UseSelectedSounds
    {
        get => SfxMode == SfxMode.Selected;
        set { if (value) SfxMode = SfxMode.Selected; }
    }

    private readonly MediaPlayer _player = new();
    private Guid _projectId;
    private CancellationTokenSource _scan = new();

    public ObservableCollection<OutputFile> Outputs { get; } = [];
    public bool HasOutputs => Outputs.Count > 0;
    public string OutputsHeader => $"🎉 Video Đã Render Hoàn Tất ({Outputs.Count} video)";

    public Option[] Voices { get; } =
    [
        new("Hải Đăng", "⭐ Hải Đăng (mặc định)"), new("Adam bựa", "⭐ Adam bựa"), new("Trúc Ly", "⭐ Trúc Ly"),
        new("Thiện Minh", "⭐ Thiện Minh"), new("Mai Anh", "⭐ Mai Anh"), new("Thùy Dung", "⭐ Thùy Dung (miền Nam)"),
        new("Thiền Tâm Đức", "⭐ Thiền Tâm Đức"), new("Ngọc Huyền", "⭐ Ngọc Huyền"),
        new("Quang Sơn", "⭐ Quang Sơn (miền Trung)"), new("Ngọc Trân", "⭐ Ngọc Trân (miền Trung)"),
        new("Minh Đức", "Minh Đức (miền Bắc)"), new("Phạm Tuyên", "Phạm Tuyên (miền Bắc)"),
        new("Đoan Trang", "Đoan Trang (miền Bắc)"), new("Quỳnh Anh", "Quỳnh Anh (miền Bắc)"),
        new("Thái Sơn", "Thái Sơn (miền Nam)"), new("Mỹ Duyên", "Mỹ Duyên (miền Nam)"), new("Kim Thanh", "Kim Thanh (miền Nam)"),
    ];

    public Option[] Layouts { get; } =
    [
        new(VideoLayout.Fill, "📱 Tràn viền dọc 9:16 (Full màn hình)"),
        new(VideoLayout.BlurBackground, "🌫 Giữ nguyên khung, nền mờ"),
        new(VideoLayout.FitBlack, "⬛ Giữ nguyên khung, nền đen"),
    ];

    public Option[] SubtitleStyles { get; } =
    [
        new(SubtitleStyle.Viral, "🔥 TikTok Viral (Chữ to, vàng/trắng)"),
        new(SubtitleStyle.Clean, "✨ Tối giản (Chữ trắng viền mảnh)"),
        new(SubtitleStyle.Box, "🔲 Hộp nền đen"),
    ];

    public Option[] Transitions { get; } =
    [
        new(TransitionMode.Random, "🔀 Dùng tất cả (Ngẫu nhiên)"),
        new(TransitionMode.Fade, "Khói mờ (Crossfade)"),
        new(TransitionMode.Slide, "Trượt trái (Slide)"),
        new(TransitionMode.Circle, "Vòng tròn (Circle)"),
        new(TransitionMode.Pixelize, "Nhiễu hạt (Pixelize)"),
        new(TransitionMode.FadeBlack, "Chuyển đen (Fade to Black)"),
        new(TransitionMode.Zoom, "Phóng to (Zoom)"),
        new(TransitionMode.None, "❌ Tắt chuyển cảnh (Cắt cứng)"),
    ];

    [ObservableProperty] private string _voice = "Hải Đăng";
    [ObservableProperty] private double _voiceSpeed = 1.0;

    // ----- Giọng ElevenLabs -----
    public Option[] ElevenLabsModels { get; } =
    [
        new(ElevenLabsVoices.ModelV4, "Eleven v4 — mới nhất, chất lượng cao nhất"),
        new(ElevenLabsVoices.ModelV3, "Eleven v3 — thế hệ trước, tự nhiên"),
        new(ElevenLabsVoices.ModelFlash, "Flash v2.5 — nhanh, rẻ một nửa"),
    ];

    public ObservableCollection<ElevenLabsVoice> ElevenVoices { get; } = [];

    [ObservableProperty] private bool _useElevenLabs;
    [ObservableProperty] private string? _elevenLabsVoiceId;
    [ObservableProperty] private string _elevenLabsModel = ElevenLabsVoices.DefaultModel;
    [ObservableProperty] private string _elevenLabsStatus = "";
    [ObservableProperty] private bool _elevenLabsLoading;
    private string _elevenLabsVoiceName = "";
    private bool _elevenVoicesLoaded;

    partial void OnUseElevenLabsChanged(bool value)
    {
        if (value && !_elevenVoicesLoaded && !ElevenLabsLoading)
            _ = LoadElevenVoicesAsync();
    }

    [RelayCommand]
    private Task RefreshElevenVoicesAsync() => LoadElevenVoicesAsync();

    private async Task LoadElevenVoicesAsync()
    {
        if (!elevenLabs.HasKey)
        {
            ElevenLabsStatus = "Chưa nhập API key ElevenLabs — vào ⚙ Cài đặt để nhập.";
            return;
        }
        ElevenLabsLoading = true;
        ElevenLabsStatus = "Đang tải danh sách giọng...";
        try
        {
            var voices = await elevenLabs.ListVoicesAsync(CancellationToken.None);
            var keep = ElevenLabsVoiceId;
            ElevenVoices.Clear();
            foreach (var v in voices)
                ElevenVoices.Add(v);
            _elevenVoicesLoaded = true;
            ElevenLabsVoiceId = voices.Any(v => v.Id == keep) ? keep : voices.FirstOrDefault()?.Id;
            ElevenLabsStatus = voices.Count > 0
                ? $"{voices.Count} giọng trong tài khoản. Thêm giọng tiếng Việt từ Voice Library trên elevenlabs.io rồi bấm ⟳."
                : "Tài khoản chưa có giọng nào. Thêm giọng từ Voice Library trên elevenlabs.io rồi bấm ⟳.";
        }
        catch (UserException ex) { ElevenLabsStatus = "⚠ " + ex.Message; }
        finally { ElevenLabsLoading = false; }
    }

    /// <summary>Tên giọng gửi cho bộ đọc theo lựa chọn hiện tại.</summary>
    private string CurrentTtsVoice() => UseElevenLabs
        ? ElevenLabsVoices.Encode(ElevenLabsModel, ElevenLabsVoiceId ?? "")
        : Voice;

    private string VoiceName => UseElevenLabs
        ? ElevenVoices.FirstOrDefault(v => v.Id == ElevenLabsVoiceId)?.Name ?? _elevenLabsVoiceName
        : Voice;
    [ObservableProperty] private int _variety = 50;
    [ObservableProperty] private int _videoCount = 1;
    [ObservableProperty] private VideoLayout _layout;
    [ObservableProperty] private bool _subtitlesEnabled = true;
    [ObservableProperty] private SubtitleStyle _subtitleStyle;
    [ObservableProperty] private bool _kenBurns = true;
    [ObservableProperty] private TransitionMode _transition = TransitionMode.Random;
    [ObservableProperty] private bool _jumpCut;
    [ObservableProperty] private bool _watermarkEnabled;
    [ObservableProperty] private string _watermarkText = "";
    public int WatermarkMaxLength => FfmpegVideoComposer.WatermarkMaxLength;
    [ObservableProperty] private double _progress;

    // ----- Nơi lưu video -----
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SaveFolderText), nameof(HasSaveFolder), nameof(OutputsHint))]
    private string? _saveFolder = outputFolder.Folder;

    public bool HasSaveFolder => SaveFolder is not null;

    public string OutputsHint => SaveFolder is null
        ? "Toàn bộ video thành phẩm đã được lưu trong máy. Bạn có thể xem ngay, mở thư mục hoặc tải về chỗ khác."
        : $"Video dựng xong được lưu vào {SaveFolder}. Bạn có thể xem ngay hoặc mở thư mục.";

    public string SaveFolderText => SaveFolder ?? "Chưa chọn — video chỉ lưu trong thư mục của app";

    [RelayCommand]
    private void ChooseSaveFolder()
    {
        if (dialogs.PickFolder("Chọn thư mục lưu video thành phẩm") is not { } folder)
            return;
        try
        {
            outputFolder.Folder = folder;
            SaveFolder = outputFolder.Folder;
            workspace.SetStatus($"Từ giờ video thành phẩm sẽ được lưu vào {SaveFolder}");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            dialogs.ShowError($"Không lưu được lựa chọn: {ex.Message}");
        }
    }

    [RelayCommand]
    private void ClearSaveFolder()
    {
        try { outputFolder.Folder = null; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { dialogs.ShowError(ex.Message); return; }
        SaveFolder = null;
        workspace.SetStatus("Video thành phẩm chỉ lưu trong thư mục của app.");
    }

    /// <summary>Chép video vừa dựng ra thư mục người dùng chọn; lỗi thì báo nhưng không dừng đợt dựng.</summary>
    private string? CopyToSaveFolder(string file, string? folder)
    {
        if (folder is null)
            return null;
        try
        {
            return OutputFolderStore.CopyInto(file, folder);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException or ArgumentException)
        {
            workspace.Log(ex);
            _copyError ??= $"Không chép được video vào {folder}: {ex.Message}\nVideo vẫn có trong thư mục của app (bấm \"Mở Thư Mục Video\" hoặc \"Tải Video\").";
            return null;
        }
    }

    private string? _copyError;
    [ObservableProperty] private string _progressText = "";

    [RelayCommand]
    private async Task PreviewVoiceAsync(CancellationToken ct)
    {
        try
        {
            workspace.SetStatus("Đang tạo giọng nghe thử...");
            var file = await tts.SynthesizeAsync("Xin chào các bạn, đây là giọng đọc thử của mình.", CurrentTtsVoice(), ct);
            _player.Open(new Uri(file));
            _player.Play();
            workspace.SetStatus($"Đang phát giọng {VoiceName}");
        }
        catch (Exception ex) { ShowError(ex); }
    }

    [RelayCommand]
    private void PreviewSound(SoundItem? item)
    {
        if (item is null || !File.Exists(item.Sound.Path))
            return;
        _player.Open(new Uri(item.Sound.Path));
        _player.Volume = 1;
        _player.Play();
    }

    [RelayCommand]
    private void SelectAllSounds(bool? value)
    {
        foreach (var item in Sounds)
            item.IsSelected = value ?? true;
    }

    [RelayCommand]
    private async Task ImportSoundsAsync()
    {
        var files = dialogs.PickFiles("Chọn file âm thanh", "Âm thanh|*.mp3;*.wav;*.ogg;*.m4a;*.aac;*.flac");
        if (files.Count == 0)
            return;
        var added = 0;
        foreach (var file in files)
        {
            try
            {
                workspace.SetStatus($"Đang nhập {Path.GetFileName(file)}...");
                var sound = await soundLibrary.ImportAsync(file, UploadCategory);
                Sounds.Add(new SoundItem(sound, CategoryLabel(sound.Category)) { IsSelected = true });
                added++;
            }
            catch (Exception ex) { ShowError(ex); }
        }
        workspace.SetStatus($"Đã thêm {added} sound vào kho hiệu ứng.");
    }

    [RelayCommand]
    private async Task DeleteSoundAsync(SoundItem? item)
    {
        if (item is not { IsCustom: true } || !dialogs.Confirm($"Xóa sound \"{item.Name}\" khỏi kho?"))
            return;
        try
        {
            await soundLibrary.DeleteAsync(item.Sound.Id);
            Sounds.Remove(item);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            dialogs.ShowError($"Không xóa được sound: {ex.Message}");
        }
    }

    private string CategoryLabel(SfxCategory category) =>
        SfxCategories.FirstOrDefault(o => (SfxCategory)o.Value == category)?.Label ?? category.ToString();

    private async Task LoadSoundsAsync()
    {
        if (_soundsLoading)
            return;
        _soundsLoading = true;
        try
        {
            var list = await soundLibrary.ListAsync();
            Sounds.Clear();
            foreach (var sound in list)
                Sounds.Add(new SoundItem(sound, CategoryLabel(sound.Category)) { IsSelected = _selectedSounds.Contains(sound.Id) });
            _soundsLoaded = true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            workspace.Log(ex);
        }
        finally { _soundsLoading = false; }
    }

    [RelayCommand(IncludeCancelCommand = true)]
    private async Task RenderAsync(CancellationToken ct)
    {
        try
        {
            if (SfxEnabled && SfxMode == SfxMode.Selected && _soundsLoaded && !Sounds.Any(s => s.IsSelected))
                throw new UserException("Bạn đang chọn \"Chỉ dùng sound đã tích\" nhưng chưa tích sound nào. Tích ít nhất 1 sound hoặc chọn \"Dùng tất cả\".");
            if (WatermarkEnabled && WatermarkText.Trim().Length == 0)
                throw new UserException("Bạn đã tích \"Hiện tên chống lấy video\" nhưng chưa nhập tên. Nhập tên hoặc bỏ tích.");
            var project = await workspace.SaveAsync();
            if (project is null)
                return;
            // Chụp lại dữ liệu để việc sửa giao diện khi đang dựng không ảnh hưởng.
            var snapshot = new Project
            {
                Id = project.Id, Name = project.Name, Product = project.Product, UseBaskets = project.UseBaskets, Clips = [.. project.Clips], Render = project.Render,
            };
            var scripts = project.Scripts.Where(s => !string.IsNullOrWhiteSpace(s.Text)).ToList();
            if (scripts.Count == 0)
                throw new UserException("Chưa có kịch bản. Thêm kịch bản ở bước 3.");

            var count = snapshot.Render.VideoCount;
            var firstOfBatch = true;
            var saveFolder = SaveFolder;
            string? lastCopy = null;
            _copyError = null;
            for (var i = 0; i < count; i++)
            {
                var number = i;
                var finished = false;
                var report = new Progress<WorkProgress>(p =>
                {
                    if (ct.IsCancellationRequested || finished)
                        return;
                    Progress = (number * 100 + p.Percent) / count;
                    ProgressText = $"Video {number + 1}/{count}: {p.Message}";
                });
                var file = await Task.Run(() => composer.ComposeAsync(snapshot, scripts[number % scripts.Count], number, report, ct), ct);
                finished = true;
                lastCopy = CopyToSaveFolder(file, saveFolder) ?? lastCopy;
                if (snapshot.Id == _projectId)
                {
                    // Video đầu tiên của đợt mới xong thì ẩn các video đợt trước (file vẫn giữ trong thư mục).
                    if (firstOfBatch)
                        Outputs.Clear();
                    firstOfBatch = false;
                    AddOutput(file, atTop: false);
                }
            }
            Progress = 100;
            ProgressText = $"🔥 Đã ra lò {count} video" + (lastCopy is not null ? $" — đã lưu vào {saveFolder}" : "");
            if (lastCopy is not null)
                workspace.SetStatus($"Đã lưu video vào {saveFolder}");
            if (_copyError is not null)
                dialogs.ShowError(_copyError);
            if (snapshot.Id == _projectId)
                await workspace.SaveAsync(); // Ghi nhớ đợt mới để lần mở sau chỉ hiện đợt này.
        }
        catch (OperationCanceledException)
        {
            Progress = 0;
            ProgressText = "Đã hủy";
        }
        catch (Exception ex)
        {
            Progress = 0;
            ProgressText = "Lỗi khi dựng video";
            ShowError(ex);
        }
    }

    [RelayCommand]
    private void Open(OutputFile? file)
    {
        if (file is not null)
            dialogs.Open(file.FilePath);
    }

    [RelayCommand]
    private void SaveCopy(OutputFile? file)
    {
        if (file is null || !File.Exists(file.FilePath))
            return;
        if (dialogs.PickSaveFile("Tải video về", file.Name, "Video MP4|*.mp4") is not { } target)
            return;
        try
        {
            if (!string.Equals(Path.GetFullPath(target), Path.GetFullPath(file.FilePath), StringComparison.OrdinalIgnoreCase))
                File.Copy(file.FilePath, target, overwrite: true);
            workspace.SetStatus($"Đã lưu video vào {target}");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            dialogs.ShowError($"Không lưu được video: {ex.Message}");
        }
    }

    private void AddOutput(string path, bool atTop)
    {
        var item = new OutputFile(path);
        if (atTop)
            Outputs.Insert(0, item);
        else
            Outputs.Add(item);
        OnPropertyChanged(nameof(HasOutputs));
        OnPropertyChanged(nameof(OutputsHeader));
        _ = ScanOutputAsync(item, _scan.Token);
    }

    private async Task ScanOutputAsync(OutputFile item, CancellationToken ct)
    {
        try
        {
            var info = await media.ProbeAsync(item.FilePath, ct);
            item.DurationText = $"{info.Duration:0.0}s";
            item.Thumbnail = await media.ThumbnailAsync(item.FilePath, Math.Min(1.5, info.Duration / 2), false, ct);
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            workspace.Log(ex);
            item.DurationText = "⚠ Không đọc được";
        }
    }

    [RelayCommand]
    private void OpenFolder()
    {
        var folder = SaveFolder ?? paths.Renders(_projectId);
        try { Directory.CreateDirectory(folder); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            dialogs.ShowError($"Không mở được {folder}: {ex.Message}");
            return;
        }
        dialogs.Open(folder);
    }

    private void ShowError(Exception ex)
    {
        if (ex is OperationCanceledException)
            return;
        if (ex is not UserException)
            workspace.Log(ex);
        dialogs.ShowError(ex.Message);
    }

    public void Load(Project project)
    {
        _projectId = project.Id;
        var r = project.Render;
        Voice = Voices.Any(v => (string)v.Value == r.Voice) ? r.Voice : "Hải Đăng";
        VoiceSpeed = r.VoiceSpeed;
        ElevenLabsModel = ElevenLabsModels.Any(m => (string)m.Value == r.ElevenLabsModel) ? r.ElevenLabsModel : ElevenLabsVoices.DefaultModel;
        _elevenLabsVoiceName = r.ElevenLabsVoiceName;
        if (r.ElevenLabsVoiceId.Length > 0 && ElevenVoices.All(v => v.Id != r.ElevenLabsVoiceId))
            ElevenVoices.Add(new ElevenLabsVoice(r.ElevenLabsVoiceId, r.ElevenLabsVoiceName.Length > 0 ? r.ElevenLabsVoiceName : r.ElevenLabsVoiceId, ""));
        ElevenLabsVoiceId = r.ElevenLabsVoiceId.Length > 0 ? r.ElevenLabsVoiceId : null;
        UseElevenLabs = r.UseElevenLabs;
        Variety = r.Variety;
        VideoCount = r.VideoCount;
        Layout = r.Layout;
        SubtitlesEnabled = r.SubtitlesEnabled;
        SubtitleStyle = r.SubtitleStyle;
        KenBurns = r.KenBurns;
        Transition = r.Transition;
        JumpCut = r.JumpCut;
        WatermarkEnabled = r.WatermarkEnabled;
        WatermarkText = r.WatermarkText;
        StickerEnabled = r.StickerEnabled;
        StickerX = r.StickerX;
        StickerY = r.StickerY;
        StickerSize = r.StickerSize;
        StickerDirection = r.StickerDirection;
        StickerMotion = r.StickerMotion;
        StickerTiming = r.StickerTiming;
        _stickerId = r.StickerId;
        if (_stickersLoaded)
            SelectedSticker = Stickers.FirstOrDefault(s => s.Sticker.Id == _stickerId) ?? Stickers.FirstOrDefault();
        else
            _ = LoadStickersAsync();
        SfxEnabled = r.SfxEnabled;
        SfxMode = r.SfxMode;
        SfxVolume = r.SfxVolume;
        _selectedSounds = [.. r.SfxSelected];
        if (_soundsLoaded)
            foreach (var item in Sounds)
                item.IsSelected = _selectedSounds.Contains(item.Sound.Id);
        else
            _ = LoadSoundsAsync();
        _scan.Cancel();
        _scan = new CancellationTokenSource();
        Outputs.Clear();
        var folder = paths.Renders(project.Id);
        var last = project.LastRender.Select(n => Path.Combine(folder, Path.GetFileName(n))).Where(File.Exists).ToList();
        // Dự án cũ chưa ghi đợt dựng: chỉ hiện video mới nhất.
        if (last.Count == 0 && Directory.Exists(folder))
            last = [.. Directory.GetFiles(folder, "*.mp4").OrderDescending().Take(1)];
        foreach (var file in last)
            AddOutput(file, atTop: false);
        OnPropertyChanged(nameof(HasOutputs));
        OnPropertyChanged(nameof(OutputsHeader));
    }

    public void Apply(Project project)
    {
        project.LastRender = [.. Outputs.Select(o => o.Name)];
        project.Render = CreateRenderConfig();
    }

    private RenderConfig CreateRenderConfig() => new()
    {
        Voice = Voice,
        VoiceSpeed = VoiceSpeed,
        UseElevenLabs = UseElevenLabs,
        ElevenLabsVoiceId = ElevenLabsVoiceId ?? "",
        ElevenLabsVoiceName = ElevenLabsVoiceId is null ? "" : ElevenVoices.FirstOrDefault(v => v.Id == ElevenLabsVoiceId)?.Name ?? _elevenLabsVoiceName,
        ElevenLabsModel = ElevenLabsModel,
        Variety = Variety,
        VideoCount = Math.Clamp(VideoCount, 1, 50),
        Layout = Layout,
        SubtitlesEnabled = SubtitlesEnabled,
        SubtitleStyle = SubtitleStyle,
        KenBurns = KenBurns,
        Transition = Transition,
        JumpCut = JumpCut,
        WatermarkEnabled = WatermarkEnabled,
        WatermarkText = WatermarkText.Trim(),
        SfxEnabled = SfxEnabled,
        SfxMode = SfxMode,
        SfxVolume = Math.Clamp(SfxVolume, 0, 100),
        SfxSelected = _soundsLoaded ? [.. Sounds.Where(s => s.IsSelected).Select(s => s.Sound.Id)] : [.. _selectedSounds],
        StickerEnabled = StickerEnabled,
        StickerId = SelectedSticker?.Sticker.Id ?? _stickerId,
        StickerX = Math.Round(Math.Clamp(StickerX, 0, 100), 1),
        StickerY = Math.Round(Math.Clamp(StickerY, 0, 100), 1),
        StickerSize = Math.Clamp(StickerSize, 60, 700),
        StickerDirection = StickerDirection,
        StickerMotion = StickerMotion,
        StickerTiming = StickerTiming,
    };
}
