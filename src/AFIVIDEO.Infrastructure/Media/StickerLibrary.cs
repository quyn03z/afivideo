using System.Buffers.Binary;
using System.Text.Json;
using AFIVIDEO.Core.Interfaces;
using AFIVIDEO.Core.Models;
using AFIVIDEO.Infrastructure.Processes;
using AFIVIDEO.Infrastructure.Storage;

namespace AFIVIDEO.Infrastructure.Media;

/// <summary>
/// Kho nhãn dán: mẫu có sẵn (CC0, đi kèm app trong assets/stickers, đều chỉ xuống) và ảnh người dùng tải lên
/// (chuyển thành PNG nền trong suốt, tối đa 800px, lưu ở thư mục dữ liệu).
/// </summary>
public sealed class StickerLibrary(AppPaths paths) : IStickerLibrary
{
    public static readonly string[] Extensions = [".png", ".webp", ".gif", ".jpg", ".jpeg"];
    private static readonly JsonSerializerOptions Options = new() { WriteIndented = true };
    private readonly SemaphoreSlim _gate = new(1, 1);

    private sealed record Entry(string Id, string Name, string File);

    private string CustomCatalog => Path.Combine(paths.StickersCustom, "custom.json");

    public async Task<IReadOnlyList<Sticker>> ListAsync(CancellationToken ct = default)
    {
        var result = new List<Sticker>();
        foreach (var e in await ReadAsync(Path.Combine(paths.StickersBuiltIn, "stickers.json"), ct).ConfigureAwait(false))
        {
            var file = Path.Combine(paths.StickersBuiltIn, e.File);
            if (File.Exists(file))
                result.Add(new Sticker(e.Id, e.Name, file, false));
        }
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            foreach (var e in await ReadAsync(CustomCatalog, ct).ConfigureAwait(false))
            {
                var file = Path.Combine(paths.StickersCustom, e.File);
                if (File.Exists(file))
                    result.Add(new Sticker(e.Id, e.Name, file, true));
            }
        }
        finally { _gate.Release(); }
        return result;
    }

    public async Task<Sticker> ImportAsync(string file, CancellationToken ct = default)
    {
        if (!Extensions.Contains(Path.GetExtension(file), StringComparer.OrdinalIgnoreCase))
            throw new UserException("Chỉ nhận ảnh .png, .webp, .gif, .jpg. Nên dùng PNG nền trong suốt.");
        if (!File.Exists(paths.Ffmpeg))
            throw new UserException("Cần cài FFmpeg trước. Vào ⚙ Cài đặt và bấm Tải thư viện.");

        Directory.CreateDirectory(paths.StickersCustom);
        var id = "my-" + Guid.NewGuid().ToString("N")[..10];
        var target = Path.Combine(paths.StickersCustom, id + ".png");
        try
        {
            await ProcessRunner.RunCheckedAsync(paths.Ffmpeg,
                ["-v", "error", "-y", "-i", file, "-frames:v", "1",
                 "-vf", "scale=w='min(800,iw)':h='min(800,ih)':force_original_aspect_ratio=decrease,format=rgba", target], ct).ConfigureAwait(false);
            _ = ReadPngSize(target);
        }
        catch (Exception ex) when (ex is InvalidOperationException or InvalidDataException or IOException)
        {
            File.Delete(target);
            throw new UserException("Không đọc được ảnh này.", ex);
        }

        var name = Path.GetFileNameWithoutExtension(file);
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var list = (await ReadAsync(CustomCatalog, ct).ConfigureAwait(false)).ToList();
            list.Add(new Entry(id, name, id + ".png"));
            var temp = CustomCatalog + ".tmp";
            await File.WriteAllTextAsync(temp, JsonSerializer.Serialize(list, Options), ct).ConfigureAwait(false);
            File.Move(temp, CustomCatalog, overwrite: true);
        }
        finally { _gate.Release(); }
        return new Sticker(id, name, target, true);
    }

    public async Task DeleteAsync(string id, CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var list = (await ReadAsync(CustomCatalog, ct).ConfigureAwait(false)).ToList();
            var entry = list.FirstOrDefault(e => e.Id == id);
            if (entry is null)
                return;
            list.Remove(entry);
            var temp = CustomCatalog + ".tmp";
            await File.WriteAllTextAsync(temp, JsonSerializer.Serialize(list, Options), ct).ConfigureAwait(false);
            File.Move(temp, CustomCatalog, overwrite: true);
            File.Delete(Path.Combine(paths.StickersCustom, entry.File));
        }
        finally { _gate.Release(); }
    }

    /// <summary>Đọc kích thước từ phần đầu file PNG (khối IHDR), không cần thư viện ảnh.</summary>
    public static (int Width, int Height) ReadPngSize(string file)
    {
        Span<byte> header = stackalloc byte[24];
        using var stream = File.OpenRead(file);
        stream.ReadExactly(header);
        if (header[1] != 'P' || header[2] != 'N' || header[3] != 'G')
            throw new InvalidDataException("Không phải file PNG.");
        return (BinaryPrimitives.ReadInt32BigEndian(header[16..20]), BinaryPrimitives.ReadInt32BigEndian(header[20..24]));
    }

    private static async Task<IReadOnlyList<Entry>> ReadAsync(string file, CancellationToken ct)
    {
        if (!File.Exists(file))
            return [];
        try
        {
            await using var stream = File.OpenRead(file);
            return await JsonSerializer.DeserializeAsync<List<Entry>>(stream, Options, ct).ConfigureAwait(false) ?? [];
        }
        catch (JsonException)
        {
            return [];
        }
    }
}
