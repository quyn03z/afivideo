using System.Text.Json;
using System.Text.Json.Serialization;
using AFIVIDEO.Core.Interfaces;
using AFIVIDEO.Core.Models;

namespace AFIVIDEO.Infrastructure.Storage;

/// <summary>Lưu mỗi dự án thành một project.json: ghi file tạm rồi thay thế, giữ 5 bản sao lưu.</summary>
public sealed class JsonProjectRepository(AppPaths paths) : IProjectRepository
{
    private const int MaxBackups = 5;

    private static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        Converters = { new JsonStringEnumConverter() },
    };

    private readonly SemaphoreSlim _writeLock = new(1, 1);

    public async Task<IReadOnlyList<ProjectSummary>> ListAsync(CancellationToken ct = default)
    {
        if (!Directory.Exists(paths.Projects))
            return [];

        var result = new List<ProjectSummary>();
        foreach (var dir in Directory.EnumerateDirectories(paths.Projects))
        {
            if (!Guid.TryParseExact(Path.GetFileName(dir), "N", out var id) || !File.Exists(FileOf(id)))
                continue;
            try
            {
                var p = await LoadAsync(id, ct).ConfigureAwait(false);
                result.Add(new ProjectSummary(id, p.Name, p.UpdatedAt));
            }
            catch (Exception ex) when (ex is IOException or JsonException or InvalidDataException or UnauthorizedAccessException)
            {
                result.Add(new ProjectSummary(id, $"(Không đọc được) {id:N}", DateTimeOffset.MinValue, ex.Message));
            }
        }
        return result.OrderByDescending(p => p.UpdatedAt).ToList();
    }

    public async Task<Project> LoadAsync(Guid id, CancellationToken ct = default)
    {
        await using var stream = File.OpenRead(FileOf(id));
        var project = await JsonSerializer.DeserializeAsync<Project>(stream, Options, ct).ConfigureAwait(false)
            ?? throw new InvalidDataException("File dự án rỗng.");
        if (project.SchemaVersion > Project.CurrentSchemaVersion)
            throw new InvalidDataException("Dự án được tạo bởi phiên bản AFIVIDEO mới hơn.");
        if (project.Id != id)
            throw new InvalidDataException("Mã dự án không khớp với thư mục.");
        project.Migrate();
        return project;
    }

    public async Task SaveAsync(Project project, CancellationToken ct = default)
    {
        await _writeLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            project.UpdatedAt = DateTimeOffset.UtcNow;
            var file = FileOf(project.Id);
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);

            var temp = file + ".tmp";
            await using (var stream = File.Create(temp))
                await JsonSerializer.SerializeAsync(stream, project, Options, ct).ConfigureAwait(false);

            if (File.Exists(file))
                Backup(file);
            File.Move(temp, file, overwrite: true);
        }
        finally
        {
            _writeLock.Release();
        }
    }

    private static void Backup(string file)
    {
        var dir = Path.Combine(Path.GetDirectoryName(file)!, "backups");
        Directory.CreateDirectory(dir);
        File.Copy(file, Path.Combine(dir, $"project-{DateTime.UtcNow:yyyyMMdd-HHmmss-fffffff}.json"), overwrite: true);
        foreach (var old in Directory.GetFiles(dir, "project-*.json").OrderDescending(StringComparer.Ordinal).Skip(MaxBackups))
            File.Delete(old);
    }

    private string FileOf(Guid id) => Path.Combine(paths.Projects, id.ToString("N"), "project.json");
}
