using System.Collections.ObjectModel;
using System.IO;
using System.Text.Json;
using AFIVIDEO.Core.Interfaces;
using AFIVIDEO.Core.Models;
using AFIVIDEO.Wpf.Services;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace AFIVIDEO.Wpf.ViewModels;

public sealed record NavItem(string Number, string Icon, string Title, object Page)
{
    public string FullTitle => $"{Number} {Title}".Trim();
}

/// <summary>Một mục trên thanh bên trái. Page = null là phần Tạo video (có các bước ở thanh trên).</summary>
public sealed record SectionItem(string Icon, string Title, object? Page);

public sealed partial class MainViewModel : ObservableObject
{
    private readonly IProjectRepository _repository;
    private readonly IDialogService _dialogs;
    private readonly SettingsViewModel _settings;
    private readonly Step1ProjectViewModel _step1;
    private readonly PublishViewModel _publish;
    private readonly FacebookPublishViewModel _facebook;
    private readonly Step4RenderViewModel _step4;
    private readonly IProjectStep[] _steps;
    private Project _project = new();
    private bool _persisted;

    public MainViewModel(IProjectRepository repository, IDialogService dialogs, Workspace workspace,
        Step1ProjectViewModel step1, Step2SourceViewModel step2, Step3ScriptViewModel step3,
        Step4RenderViewModel step4, SettingsViewModel settings, PublishViewModel publish, FacebookPublishViewModel facebook,
        StatisticsViewModel statistics)
    {
        _repository = repository;
        _dialogs = dialogs;
        _settings = settings;
        _step1 = step1;
        _publish = publish;
        _facebook = facebook;
        _step4 = step4;
        _steps = [step1, step2, step3, step4];
        NavItems =
        [
            new("1.", "📋", "Công Thức", step1),
            new("2.", "🎬", "Nguyên Liệu", step2),
            new("3.", "✍", "Nêm Kịch Bản", step3),
            new("4.", "🔥", "Xào & Ra Lò", step4),
        ];
        _selectedNav = NavItems[0];
        _videoSection = new("🎬", "Tạo video", null);
        _settingsSection = new("⚙", "Cài đặt", settings);
        _statistics = statistics;
        Sections = [new("📊", "Thống kê", statistics), _videoSection, new("📅", "Đăng TikTok", publish), new("📘", "Đăng Facebook", facebook), _settingsSection];
        statistics.OpenProject = async id =>
        {
            await OpenAsync(id);
            SelectedSection = _videoSection;
            SelectedNav = NavItems[0];
        };
        statistics.VideosDeleted = step4.RemoveMissingOutputs;
        _selectedSection = _videoSection;
        workspace.OpenSettings = () => SelectedSection = _settingsSection;
        workspace.ProductName = () => step1.ProductName;
        workspace.SaveAsync = async () => await TrySaveAsync(force: true) ? _project : null;
        workspace.GoTo = i =>
        {
            SelectedSection = _videoSection;
            SelectedNav = NavItems[i];
        };
        workspace.SetStatus = s => Status = s;
        step1.OpenRequested = OpenAsync;
        Show(_project);
    }

    private readonly SectionItem _videoSection;
    private readonly StatisticsViewModel _statistics;

    /// <summary>Mở trang Thống kê thì đọc lại số liệu mới nhất; mở trang Đăng thì lưu dự án đang sửa rồi quét lại video.</summary>
    partial void OnSelectedSectionChanged(SectionItem value)
    {
        if (value.Page == _statistics)
            _ = _statistics.RefreshAsync();
        else if (value.Page is PublishPageViewModel publish)
            _ = RescanAsync(publish);
    }

    private async Task RescanAsync(PublishPageViewModel publish)
    {
        if (await TrySaveAsync() && publish.ScanCommand.CanExecute(null))
            await publish.ScanCommand.ExecuteAsync(null);
    }
    private readonly SectionItem _settingsSection;

    public ObservableCollection<NavItem> NavItems { get; }
    public ObservableCollection<SectionItem> Sections { get; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CurrentPage), nameof(IsVideoSection))]
    private SectionItem _selectedSection;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CurrentPage))]
    private NavItem _selectedNav;

    public bool IsVideoSection => SelectedSection == _videoSection;
    public object CurrentPage => SelectedSection.Page ?? SelectedNav.Page;
    [ObservableProperty] private string _status = "Sẵn sàng";

    public async Task InitializeAsync()
    {
        await RefreshListAsync();
        await InheritRenderSettingsAsync();
        await _settings.RefreshAsync();
        if (!_settings.IsReady)
            Status = "Chưa đủ thư viện: vào ⚙ Cài đặt và bấm Tải thư viện.";
    }

    /// <summary>Số bài TikTok đang chờ đăng; app phải mở thì mới đăng được.</summary>
    public async Task<int> CountWaitingPostsAsync() => await _publish.CountWaitingAsync() + await _facebook.CountWaitingAsync();

    [RelayCommand]
    private Task SaveAsync() => TrySaveAsync(force: true);

    /// <summary>Trả về false nếu lưu lỗi, khi đó không được bỏ dữ liệu đang sửa.</summary>
    public async Task<bool> TrySaveAsync(bool force = false)
    {
        try
        {
            foreach (var step in _steps)
                step.Apply(_project);
            if (!force && !_persisted && IsBlank(_project))
                return true; // Không tạo file cho dự án trống.
            await _repository.SaveAsync(_project);
            _persisted = true;
            Status = $"Đã lưu \"{_project.Name}\" lúc {DateTime.Now:HH:mm:ss}";
            await RefreshListAsync();
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _dialogs.ShowError($"Không lưu được dự án: {ex.Message}");
            return false;
        }
    }

    private static bool IsBlank(Project p) => p.Product.Name.Length == 0 && p.Product.Info.Length == 0
        && p.Clips.Count == 0 && p.Scripts.Count == 0 && p.Product.ReferenceImages.Count == 0;

    private async Task OpenAsync(Guid? id)
    {
        if (!await TrySaveAsync())
        {
            _step1.SetProjects(_step1.SavedProjects, _project.Id);
            return;
        }
        try
        {
            // Công thức mới giữ nguyên cài đặt bước 4 (giọng, phụ đề, nhãn dán, sound...) của công thức đang mở.
            var project = id is { } value ? await _repository.LoadAsync(value) : new Project { Render = _project.Render.Clone() };
            _persisted = id is not null;
            Show(project);
            Status = id is null ? "Dự án mới" : $"Đã mở \"{project.Name}\"";
        }
        catch (Exception ex) when (ex is IOException or JsonException or InvalidDataException or UnauthorizedAccessException)
        {
            _dialogs.ShowError($"Không mở được dự án: {ex.Message}");
        }
        await RefreshListAsync();
    }

    /// <summary>
    /// Mở app với công thức trống: lấy cài đặt bước 4 của công thức sửa gần nhất,
    /// để không phải chỉnh lại giọng, phụ đề, nhãn dán... mỗi lần.
    /// </summary>
    private async Task InheritRenderSettingsAsync()
    {
        foreach (var step in _steps)
            step.Apply(_project);
        if (_persisted || !IsBlank(_project))
            return;
        foreach (var summary in await _repository.ListAsync())
        {
            if (summary.Error is not null)
                continue;
            try
            {
                var latest = await _repository.LoadAsync(summary.Id);
                if (_persisted)
                    return; // Người dùng đã mở công thức khác trong lúc đọc.
                _project.Render = latest.Render.Clone();
                _step4.Load(_project);
            }
            catch (Exception ex) when (ex is IOException or JsonException or InvalidDataException or UnauthorizedAccessException)
            {
                continue;
            }
            return;
        }
    }

    private void Show(Project project)
    {
        _project = project;
        foreach (var step in _steps)
            step.Load(project);
    }

    private async Task RefreshListAsync() =>
        _step1.SetProjects(await _repository.ListAsync(), _persisted ? _project.Id : null);
}
