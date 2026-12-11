using System.Collections.ObjectModel;
using AFIVIDEO.Core.Models;
using AFIVIDEO.Core.Publishing;
using AFIVIDEO.Wpf.Services;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace AFIVIDEO.Wpf.ViewModels;

public sealed record ProjectChoice(Guid? Id, string Label);

public sealed partial class Step1ProjectViewModel(IDialogService dialogs, Workspace workspace) : ObservableObject, IProjectStep
{
    private bool _updating;

    public Func<Guid?, Task>? OpenRequested { get; set; }
    public IReadOnlyList<ProjectSummary> SavedProjects { get; private set; } = [];
    public ObservableCollection<ProjectChoice> Projects { get; } = [];
    public ObservableCollection<string> ReferenceImages { get; } = [];
    public string[] Angles { get; } =
        ["Review chân thực, bóc hộp", "Nêu vấn đề - giải pháp", "So sánh trước và sau", "Hướng dẫn sử dụng", "Kể chuyện tình huống", "Săn ưu đãi, chốt nhanh"];
    public string[] Languages { get; } = ["Tiếng Việt"];

    [ObservableProperty] private ProjectChoice? _selectedProject;
    [ObservableProperty] private string _name = "";
    [ObservableProperty] private string _productName = "";
    [ObservableProperty] private string _industry = "";
    [ObservableProperty] private string _audience = "";
    [ObservableProperty] private string _info = "";
    [ObservableProperty] private string _angle = "";
    [ObservableProperty] private string _language = "";
    [ObservableProperty] private string _affiliateLink = "";
    [ObservableProperty] private string _postText = "";
    [ObservableProperty] private string _hashtags = "";

    /// <summary>Gợi ý hiện trong ô hashtag khi để trống: đúng các hashtag app sẽ tự điền.</summary>
    public string HashtagsHint => ProductName.Trim().Length > 0
        ? $"Để trống sẽ tự điền: {CaptionBuilder.DefaultTags(ProductName)}"
        : "Để trống sẽ tự điền theo tên sản phẩm. VD: #tatnam #review";

    partial void OnProductNameChanged(string value) => OnPropertyChanged(nameof(HashtagsHint));

    async partial void OnSelectedProjectChanged(ProjectChoice? value)
    {
        if (!_updating && value is not null && OpenRequested is { } open)
            await open(value.Id);
    }

    [RelayCommand]
    private void AddImages()
    {
        foreach (var file in dialogs.PickFiles("Chọn ảnh sản phẩm", "Ảnh|*.jpg;*.jpeg;*.png;*.webp"))
            if (!ReferenceImages.Contains(file, StringComparer.OrdinalIgnoreCase))
                ReferenceImages.Add(file);
    }

    [RelayCommand]
    private void RemoveImage(string? path)
    {
        if (path is not null)
            ReferenceImages.Remove(path);
    }

    [RelayCommand]
    private async Task SaveAndContinueAsync()
    {
        if (string.IsNullOrWhiteSpace(ProductName))
        {
            dialogs.ShowError("Hãy nhập tên sản phẩm.");
            return;
        }
        if (await workspace.SaveAsync() is not null)
            workspace.GoTo(1);
    }

    public void SetProjects(IReadOnlyList<ProjectSummary> projects, Guid? current)
    {
        _updating = true;
        SavedProjects = projects;
        Projects.Clear();
        Projects.Add(new ProjectChoice(null, "-- Tạo dự án mới --"));
        foreach (var p in projects.Where(p => p.Error is null))
            Projects.Add(new ProjectChoice(p.Id, $"{p.Name} ({p.UpdatedAt.LocalDateTime:dd/MM HH:mm})"));
        SelectedProject = Projects.FirstOrDefault(p => p.Id == current) ?? Projects[0];
        _updating = false;
    }

    public void Load(Project project)
    {
        Name = project.Name;
        ProductName = project.Product.Name;
        Industry = project.Product.Industry;
        Audience = project.Product.Audience;
        Info = project.Product.Info;
        Angle = Angles.Contains(project.Product.Angle) ? project.Product.Angle : Angles[0];
        Language = Languages.Contains(project.Product.Language) ? project.Product.Language : Languages[0];
        AffiliateLink = project.Product.AffiliateLink;
        PostText = project.Product.PostText;
        Hashtags = project.Product.Hashtags;
        ReferenceImages.Clear();
        foreach (var image in project.Product.ReferenceImages)
            ReferenceImages.Add(image);
    }

    public void Apply(Project project)
    {
        project.Name = string.IsNullOrWhiteSpace(Name) ? "Dự án chưa đặt tên" : Name.Trim();
        project.Product = new ProductInfo
        {
            Name = ProductName.Trim(),
            Industry = Industry,
            Audience = Audience,
            Info = Info,
            Angle = Angle,
            Language = Language,
            ReferenceImages = [.. ReferenceImages],
            AffiliateLink = AffiliateLink.Trim(),
            PostText = PostText.Trim(),
            Hashtags = CaptionBuilder.NormalizeTags(Hashtags),
        };
    }
}
