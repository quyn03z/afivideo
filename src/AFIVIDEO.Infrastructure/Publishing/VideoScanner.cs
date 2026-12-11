using System.Text.Json;
using AFIVIDEO.Core.Interfaces;
using AFIVIDEO.Core.Models;
using AFIVIDEO.Infrastructure.Storage;

namespace AFIVIDEO.Infrastructure.Publishing;

/// <summary>
/// Quét thư mục renders của mọi dự án. Video dựng từ bản này có file .json đi kèm cho biết kịch bản đã dùng;
/// video cũ không có thì lấy kịch bản đầu tiên của dự án.
/// </summary>
public sealed class VideoScanner(AppPaths paths, IProjectRepository projects) : IVideoScanner
{
    public async Task<IReadOnlyList<VideoCandidate>> ScanAsync(CancellationToken ct)
    {
        var result = new List<VideoCandidate>();
        foreach (var summary in await projects.ListAsync(ct).ConfigureAwait(false))
        {
            if (summary.Error is not null)
                continue;
            var folder = paths.Renders(summary.Id);
            if (!Directory.Exists(folder))
                continue;
            Project project;
            try { project = await projects.LoadAsync(summary.Id, ct).ConfigureAwait(false); }
            catch (Exception ex) when (ex is IOException or JsonException or InvalidDataException or UnauthorizedAccessException) { continue; }

            foreach (var file in Directory.EnumerateFiles(folder, "*.mp4"))
            {
                var info = ReadInfo(Path.ChangeExtension(file, ".json"));
                // Tên sản phẩm hiện tại của dự án thắng tên ghi lúc dựng: người dùng sửa tên ở bước 1 thì video cũ cũng theo.
                var product = project.Product.Name.Trim() is { Length: > 0 } current ? current
                    : info?.ProductName is { Length: > 0 } p ? p : project.Name;
                var script = info?.ScriptText ?? project.Scripts.FirstOrDefault(s => !string.IsNullOrWhiteSpace(s.Text))?.Text ?? "";
                result.Add(new VideoCandidate(file, project.Id, project.Name, product, script, File.GetLastWriteTime(file),
                    project.Product.AffiliateLink.Trim(), project.Product.PostText.Trim(), project.Product.Hashtags.Trim()));
            }
        }
        return [.. result.OrderByDescending(v => v.CreatedAt)];
    }

    private static RenderInfo? ReadInfo(string file)
    {
        try { return File.Exists(file) ? JsonSerializer.Deserialize<RenderInfo>(File.ReadAllText(file)) : null; }
        catch (Exception ex) when (ex is IOException or JsonException) { return null; }
    }
}
