using AFIVIDEO.Core.Models;

namespace AFIVIDEO.Wpf.ViewModels;

/// <summary>Một bước làm việc trên dự án đang mở.</summary>
public interface IProjectStep
{
    void Load(Project project);
    void Apply(Project project);
}
