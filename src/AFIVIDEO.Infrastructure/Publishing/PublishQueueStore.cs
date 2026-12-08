using System.Text.Json;
using System.Text.Json.Serialization;
using AFIVIDEO.Core.Interfaces;
using AFIVIDEO.Core.Models;
using AFIVIDEO.Infrastructure.Storage;

namespace AFIVIDEO.Infrastructure.Publishing;

/// <summary>
/// Lịch đăng lưu ở publishing/queue.json (TikTok) hoặc file khác (facebook-queue.json);
/// ghi file tạm rồi thay thế để không hỏng khi tắt đột ngột.
/// </summary>
public sealed class PublishQueueStore(AppPaths paths, string fileName = "queue.json") : IPublishQueue
{
    private static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        Converters = { new JsonStringEnumConverter() },
    };

    private readonly SemaphoreSlim _gate = new(1, 1);

    public event Action? Changed;

    private string FilePath => Path.Combine(paths.Publishing, fileName);

    public async Task<List<ScheduledPost>> LoadAsync(CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try { return await ReadAsync(ct).ConfigureAwait(false); }
        finally { _gate.Release(); }
    }

    public async Task UpdateAsync(Func<List<ScheduledPost>, bool> change, CancellationToken ct = default)
    {
        bool changed;
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var list = await ReadAsync(ct).ConfigureAwait(false);
            changed = change(list);
            if (changed)
            {
                Directory.CreateDirectory(paths.Publishing);
                var temp = FilePath + ".tmp";
                await File.WriteAllTextAsync(temp, JsonSerializer.Serialize(list, Options), ct).ConfigureAwait(false);
                File.Move(temp, FilePath, overwrite: true);
            }
        }
        finally { _gate.Release(); }
        if (changed)
            Changed?.Invoke();
    }

    private async Task<List<ScheduledPost>> ReadAsync(CancellationToken ct)
    {
        if (!File.Exists(FilePath))
            return [];
        try
        {
            await using var stream = File.OpenRead(FilePath);
            return await JsonSerializer.DeserializeAsync<List<ScheduledPost>>(stream, Options, ct).ConfigureAwait(false) ?? [];
        }
        catch (JsonException)
        {
            // Giữ lại file hỏng để còn cứu, bắt đầu danh sách mới.
            File.Move(FilePath, FilePath + $".broken-{DateTime.Now:yyyyMMddHHmmss}", overwrite: true);
            return [];
        }
    }
}
