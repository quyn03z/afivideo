using System.Collections.ObjectModel;
using System.IO;
using AFIVIDEO.Core.Interfaces;
using AFIVIDEO.Core.Models;
using AFIVIDEO.Wpf.Services;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace AFIVIDEO.Wpf.ViewModels;

public sealed partial class ClipItem(MediaClip clip) : ObservableObject
{
    public MediaClip Clip { get; } = clip;
    public string FileName { get; } = Path.GetFileName(clip.Path);
    public bool CanSplit => !Clip.IsScene && Clip.Duration >= 2;
    public string DurationText => Error ?? (Clip.Duration > 0 ? $"⏱ {Clip.Duration:0.0}s" : "Đang quét...");

    [ObservableProperty] private string? _thumbnail;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(DurationText))]
    private string? _error;

    public ClipRole Role
    {
        get => Clip.Role is ClipRole.ARoll or ClipRole.BRoll ? ClipRole.Raw : Clip.Role;
        set
        {
            Clip.Role = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(Badge));
        }
    }

    public string Badge => Role switch { ClipRole.Hook => "HOOK", ClipRole.Body => "THÂN", ClipRole.Cta => "CTA", _ => "CHUNG" };

    public void Scanned(MediaInfo info)
    {
        Clip.Duration = info.Duration;
        Clip.IsHdr = info.IsHdr;
        OnPropertyChanged(nameof(DurationText));
        OnPropertyChanged(nameof(CanSplit));
    }
}

public sealed partial class Step2SourceViewModel : ObservableObject, IProjectStep
{
    private static readonly string[] Extensions = [".mp4", ".mov", ".webm"];
    private readonly IDialogService _dialogs;
    private readonly IMediaService _media;
    private readonly Workspace _workspace;
    private CancellationTokenSource _scan = new();

    public Step2SourceViewModel(IDialogService dialogs, IMediaService media, Workspace workspace)
    {
        (_dialogs, _media, _workspace) = (dialogs, media, workspace);
        Clips.CollectionChanged += (_, _) => OnPropertyChanged(nameof(Header));
    }

    public ObservableCollection<ClipItem> Clips { get; } = [];
    public string Header => $"Nguyên liệu đã nhập ({Clips.Count})";

    public Option[] Roles { get; } =
        [new(ClipRole.Raw, "Chung"), new(ClipRole.Hook, "Hook"), new(ClipRole.Body, "Thân bài"), new(ClipRole.Cta, "CTA")];

    [ObservableProperty] private bool _useBaskets;

    [RelayCommand]
    private void PickFiles() => AddFiles(_dialogs.PickFiles("Chọn video nguồn", "Video|*.mp4;*.mov;*.webm"));

    [RelayCommand]
    private void PickFolder()
    {
        if (_dialogs.PickFolder("Chọn thư mục video") is { } folder)
            AddFiles([folder]);
    }

    [RelayCommand]
    private void Remove(ClipItem? item)
    {
        if (item is not null)
            Clips.Remove(item);
    }

    [RelayCommand]
    private void Next() => _workspace.GoTo(2);

    [RelayCommand]
    private void Rescan()
    {
        foreach (var item in Clips.Where(c => c.Error is not null))
        {
            item.Error = null;
            _ = ScanAsync(item, _scan.Token);
        }
    }

    [RelayCommand(AllowConcurrentExecutions = true)]
    private async Task SplitAsync(ClipItem? item)
    {
        if (item is not { CanSplit: true })
            return;
        var token = _scan.Token;
        try
        {
            _workspace.SetStatus($"Đang tách cảnh {item.FileName}...");
            var scenes = await _media.SplitScenesAsync(item.Clip, token);
            var index = Clips.IndexOf(item);
            if (token.IsCancellationRequested || index < 0)
                return;
            if (scenes.Count < 2)
            {
                _workspace.SetStatus($"{item.FileName}: chỉ có 1 cảnh ngắn, không cần tách.");
                return;
            }
            Clips.RemoveAt(index);
            foreach (var scene in scenes)
            {
                var added = new ClipItem(scene);
                Clips.Insert(index++, added);
                _ = ScanAsync(added, token);
            }
            _workspace.SetStatus($"Đã tách {item.FileName} thành {scenes.Count} cảnh.");
        }
        catch (OperationCanceledException) { }
        catch (UserException ex) { _dialogs.ShowError(ex.Message); }
        catch (Exception ex) when (ex is InvalidOperationException or IOException)
        {
            _workspace.Log(ex);
            _dialogs.ShowError($"Không tách được cảnh: {ex.Message}");
        }
    }

    public void AddFiles(IEnumerable<string> inputs)
    {
        var known = Clips.Select(c => c.Clip.Path).ToHashSet(StringComparer.OrdinalIgnoreCase);
        try
        {
            foreach (var file in inputs.SelectMany(i => Directory.Exists(i) ? Directory.GetFiles(i).Order().ToArray() : [i]))
                if (Extensions.Contains(Path.GetExtension(file), StringComparer.OrdinalIgnoreCase) && known.Add(file))
                {
                    var item = new ClipItem(new MediaClip { Path = file });
                    Clips.Add(item);
                    _ = ScanAsync(item, _scan.Token);
                }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _dialogs.ShowError($"Không đọc được thư mục: {ex.Message}");
        }
    }

    private async Task ScanAsync(ClipItem item, CancellationToken ct)
    {
        try
        {
            if (!File.Exists(item.Clip.Path))
            {
                item.Error = "⚠ Mất file";
                return;
            }
            if (item.Clip.Duration <= 0)
                item.Scanned(await _media.ProbeAsync(item.Clip.Path, ct));
            item.Thumbnail = await _media.ThumbnailAsync(item.Clip.Path,
                item.Clip.Start + Math.Min(1, item.Clip.Duration / 2), item.Clip.IsHdr, ct);
        }
        catch (OperationCanceledException) { }
        catch (UserException) { item.Error = "⚠ Cần cài FFmpeg"; }
        catch (Exception ex)
        {
            _workspace.Log(ex);
            item.Error = "⚠ Không đọc được";
        }
    }

    public void Load(Project project)
    {
        _scan.Cancel();
        _scan = new CancellationTokenSource();
        UseBaskets = project.UseBaskets;
        Clips.Clear();
        foreach (var clip in project.Clips)
        {
            var item = new ClipItem(clip);
            Clips.Add(item);
            _ = ScanAsync(item, _scan.Token);
        }
    }

    public void Apply(Project project)
    {
        project.UseBaskets = UseBaskets;
        project.Clips = [.. Clips.Select(c => c.Clip)];
    }
}
