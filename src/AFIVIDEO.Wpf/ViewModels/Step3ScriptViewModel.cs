using System.Collections.ObjectModel;
using AFIVIDEO.Core.Editing;
using AFIVIDEO.Core.Interfaces;
using AFIVIDEO.Core.Models;
using AFIVIDEO.Wpf.Services;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace AFIVIDEO.Wpf.ViewModels;

public sealed partial class ScriptItem : ObservableObject
{
    public ScriptItem(ScriptVariant script)
    {
        Id = script.Id;
        _text = script.Text;
    }

    public Guid Id { get; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Title))]
    private int _number;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Stats))]
    private string _text;

    public string Title => $"Kịch bản video {Number}";
    public string Stats => $"({ScriptText.CountWords(Text)} từ ~ {ScriptText.EstimateSeconds(Text):0.0}s)";
}

public sealed partial class Step3ScriptViewModel : ObservableObject, IProjectStep
{
    private readonly IScriptAi _ai;
    private readonly IDialogService _dialogs;
    private readonly Workspace _workspace;
    private decimal _cost;

    public Step3ScriptViewModel(IScriptAi ai, IDialogService dialogs, Workspace workspace)
    {
        (_ai, _dialogs, _workspace) = (ai, dialogs, workspace);
        _provider = ai.Provider;
        RefreshKey();
        Scripts.CollectionChanged += (_, _) =>
        {
            for (var i = 0; i < Scripts.Count; i++)
                Scripts[i].Number = i + 1;
            OnPropertyChanged(nameof(ClearText));
            ClearCommand.NotifyCanExecuteChanged();
        };
    }

    public ObservableCollection<ScriptItem> Scripts { get; } = [];

    public Option[] Providers { get; } =
    [
        new(AiProvider.Claude, "Claude (Anthropic)"),
        new(AiProvider.Gemini, "Gemini (Google) – có gói miễn phí"),
    ];

    /// <summary>AI viết kịch bản; lựa chọn được nhớ cho mọi công thức.</summary>
    [ObservableProperty] private AiProvider _provider;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasKeyWarning))]
    private string _keyWarning = "";

    public bool HasKeyWarning => KeyWarning.Length > 0;

    partial void OnProviderChanged(AiProvider value)
    {
        _ai.Provider = value;
        RefreshKey();
    }

    /// <summary>Gọi khi trang hiện ra, vì key có thể vừa được nhập ở Cài đặt.</summary>
    public void RefreshKey() =>
        KeyWarning = _ai.HasKey(Provider) ? "" : $"⚠ Chưa nhập API key {Provider}. Vào ⚙ Cài đặt để nhập, hoặc chọn AI khác.";

    [RelayCommand]
    private void OpenSettings() => _workspace.OpenSettings();
    public Option[] Targets { get; } = [new(15, "15s"), new(30, "30s"), new(45, "45s"), new(60, "60s"), new(90, "90s")];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(VariantText))]
    private int _variantCount = 3;

    [ObservableProperty] private int _targetSeconds = 30;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SampleStats))]
    private string _samples = "";

    [ObservableProperty] private string _extraPrompt = "";
    [ObservableProperty] private string _aiStatus = "";
    [ObservableProperty] private string _costText = "$0.00";

    public string VariantText => $"{VariantCount} biến thể";
    public string SampleStats => $"{Samples.Length} ký tự   •   {ScriptText.CountWords(Samples)} từ";
    public string ClearText => $"🗑 Xóa tất cả ({Scripts.Count})";

    [RelayCommand(IncludeCancelCommand = true)]
    private async Task GenerateAsync(CancellationToken ct)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(_workspace.ProductName()))
                throw new UserException("Hãy nhập tên sản phẩm ở bước 1 trước.");
            var project = await _workspace.SaveAsync();
            if (project is null)
                return;
            var result = await _ai.GenerateAsync(project, new Progress<WorkProgress>(p => AiStatus = p.Message), ct);
            foreach (var text in result.Scripts)
                Scripts.Add(new ScriptItem(new ScriptVariant { Text = text }));
            _cost += result.CostUsd;
            CostText = $"${_cost:0.00}";
            AiStatus = $"Đã tạo {result.Scripts.Count} kịch bản (${result.CostUsd:0.000})";
            await _workspace.SaveAsync();
        }
        catch (OperationCanceledException) { AiStatus = "Đã hủy"; }
        catch (Exception ex)
        {
            AiStatus = "";
            if (ex is not UserException)
                _workspace.Log(ex);
            _dialogs.ShowError(ex.Message);
        }
    }

    [RelayCommand]
    private void Add() => Scripts.Add(new ScriptItem(new ScriptVariant()));

    [RelayCommand]
    private void Remove(ScriptItem? item)
    {
        if (item is not null)
            Scripts.Remove(item);
    }

    private bool HasScripts => Scripts.Count > 0;

    [RelayCommand(CanExecute = nameof(HasScripts))]
    private void Clear()
    {
        if (_dialogs.Confirm($"Xóa cả {Scripts.Count} kịch bản?", "Xóa", danger: true))
            Scripts.Clear();
    }

    [RelayCommand]
    private void Next() => _workspace.GoTo(3);

    public void Load(Project project)
    {
        VariantCount = project.ScriptOptions.VariantCount;
        TargetSeconds = project.ScriptOptions.TargetSeconds;
        Samples = project.ScriptOptions.Samples;
        ExtraPrompt = project.ScriptOptions.ExtraPrompt;
        Scripts.Clear();
        foreach (var script in project.Scripts)
            Scripts.Add(new ScriptItem(script));
    }

    public void Apply(Project project)
    {
        project.ScriptOptions = new ScriptOptions
        {
            VariantCount = VariantCount,
            TargetSeconds = TargetSeconds,
            Samples = Samples,
            ExtraPrompt = ExtraPrompt,
        };
        project.Scripts = [.. Scripts.Select(s => new ScriptVariant { Id = s.Id, Text = s.Text })];
    }
}
