using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using AFIVIDEO.Core.Interfaces;
using AFIVIDEO.Core.Models;
using AFIVIDEO.Infrastructure.Processes;
using AFIVIDEO.Infrastructure.Storage;

namespace AFIVIDEO.Infrastructure.Media;

/// <summary>
/// Kho hiệu ứng âm thanh: sound mặc định của dự án (đi kèm app trong assets/sfx) và sound người dùng tải lên
/// (đã chuẩn hóa về WAV 48 kHz mono, lưu ở thư mục dữ liệu). Sound tải lên đã được đưa thành mặc định
/// (cùng Id) thì chỉ hiện một lần, dạng mặc định.
/// </summary>
public sealed partial class SoundLibrary(AppPaths paths) : ISoundLibrary
{
    public static readonly string[] Extensions = [".mp3", ".wav", ".ogg", ".m4a", ".aac", ".flac"];
    private const double MaxSeconds = 8;
    private static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() },
    };
    private readonly SemaphoreSlim _gate = new(1, 1);

    private sealed record Entry(string Id, string Name, SfxCategory Category, string File);

    private string CustomCatalog => Path.Combine(paths.SfxCustom, "custom.json");

    public async Task<IReadOnlyList<SoundEffect>> ListAsync(CancellationToken ct = default)
    {
        var result = new List<SoundEffect>();
        foreach (var e in await ReadAsync(Path.Combine(paths.SfxBuiltIn, "sfx.json"), ct).ConfigureAwait(false))
        {
            var file = Path.Combine(paths.SfxBuiltIn, e.File);
            if (File.Exists(file))
                result.Add(Measure(new SoundEffect(e.Id, e.Name, e.Category, file, false)));
        }
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            foreach (var e in await ReadAsync(CustomCatalog, ct).ConfigureAwait(false))
            {
                var file = Path.Combine(paths.SfxCustom, e.File);
                if (File.Exists(file) && !result.Any(s => s.Id == e.Id))
                    result.Add(Measure(new SoundEffect(e.Id, e.Name, e.Category, file, true)));
            }
        }
        finally { _gate.Release(); }
        return result;
    }

    public async Task<SoundEffect> ImportAsync(string file, SfxCategory category, CancellationToken ct = default)
    {
        if (!Extensions.Contains(Path.GetExtension(file), StringComparer.OrdinalIgnoreCase))
            throw new UserException("Chỉ nhận file âm thanh .mp3, .wav, .ogg, .m4a, .aac, .flac.");
        if (!File.Exists(paths.Ffmpeg))
            throw new UserException("Cần cài FFmpeg trước. Vào ⚙ Cài đặt và bấm Tải thư viện.");

        Directory.CreateDirectory(paths.SfxCustom);
        var id = "my-" + Guid.NewGuid().ToString("N")[..10];
        var target = Path.Combine(paths.SfxCustom, id + ".wav");
        var temp = target + ".tmp.wav";
        try
        {
            // Lượt 1: cắt khoảng lặng đầu, giới hạn độ dài, đo đỉnh âm lượng.
            const string trim = "silenceremove=start_periods=1:start_threshold=-50dB";
            var cut = $"{trim},atrim=0:{MaxSeconds.ToString(CultureInfo.InvariantCulture)}";
            await ProcessRunner.RunCheckedAsync(paths.Ffmpeg,
                ["-v", "error", "-y", "-i", file, "-vn", "-af", cut, "-ac", "1", "-ar", "48000", "-c:a", "pcm_s16le", temp], ct).ConfigureAwait(false);
            var stats = await ProcessRunner.RunCheckedAsync(paths.Ffmpeg,
                ["-hide_banner", "-nostats", "-i", temp, "-af", "volumedetect", "-f", "null", "-"], ct).ConfigureAwait(false);
            var peak = MaxVolume().Match(stats.Error) is { Success: true } m
                ? double.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture) : double.NaN;
            if (double.IsNaN(peak) || peak < -60)
                throw new UserException("File âm thanh im lặng hoặc không đọc được.");

            // Lượt 2: đưa đỉnh về -3 dB như các sound có sẵn, làm mềm đuôi.
            var gain = (-3 - peak).ToString("0.00", CultureInfo.InvariantCulture);
            await ProcessRunner.RunCheckedAsync(paths.Ffmpeg,
                ["-v", "error", "-y", "-i", temp, "-af", $"volume={gain}dB,areverse,afade=t=in:d=0.05,areverse",
                 "-c:a", "pcm_s16le", target], ct).ConfigureAwait(false);
        }
        catch (InvalidOperationException ex)
        {
            throw new UserException("Không đọc được file âm thanh này.", ex);
        }
        finally
        {
            File.Delete(temp);
        }

        var name = Path.GetFileNameWithoutExtension(file);
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var list = (await ReadAsync(CustomCatalog, ct).ConfigureAwait(false)).ToList();
            list.Add(new Entry(id, name, category, id + ".wav"));
            await WriteAsync(list, ct).ConfigureAwait(false);
        }
        finally { _gate.Release(); }
        return Measure(new SoundEffect(id, name, category, target, true));
    }

    /// <summary>
    /// Đọc PCM 16-bit trong WAV, tìm lúc tiếng kêu rõ nhất: khung 10 ms đầu tiên đạt 70% đỉnh.
    /// Ví dụ "tiền rơi" lăn lóc ~0,7 s rồi mới chạm đất, "bật lên" vút lên rồi mới bụp.
    /// File không đọc được thì coi như kêu ngay từ đầu.
    /// </summary>
    internal static SoundEffect Measure(SoundEffect sound)
    {
        try
        {
            var (samples, rate, channels) = ReadPcm16(sound.Path);
            if (samples.Length == 0 || rate <= 0)
                return sound;
            var window = Math.Max(1, rate / 100) * channels;
            var envelope = new List<int>();
            for (var i = 0; i < samples.Length; i += window)
            {
                var peak = 0;
                for (var j = i; j < Math.Min(samples.Length, i + window); j++)
                    peak = Math.Max(peak, Math.Abs((int)samples[j]));
                envelope.Add(peak);
            }
            var max = envelope.Max();
            var hit = max == 0 ? 0 : envelope.FindIndex(e => e >= max * 0.7);
            return sound with
            {
                HitSeconds = hit * 0.01,
                DurationSeconds = samples.Length / (double)channels / rate,
            };
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or EndOfStreamException or InvalidDataException)
        {
            return sound;
        }
    }

    private static string Tag(BinaryReader reader) => System.Text.Encoding.ASCII.GetString(reader.ReadBytes(4));

    private static (short[] Samples, int Rate, int Channels) ReadPcm16(string file)
    {
        using var reader = new BinaryReader(File.OpenRead(file));
        if (Tag(reader) != "RIFF")
            throw new InvalidDataException();
        reader.ReadInt32();
        if (Tag(reader) != "WAVE")
            throw new InvalidDataException();
        int rate = 0, channels = 0, bits = 0, format = 0;
        while (reader.BaseStream.Position + 8 <= reader.BaseStream.Length)
        {
            var id = Tag(reader);
            var size = reader.ReadInt32();
            var next = reader.BaseStream.Position + size + (size & 1);
            if (id == "fmt ")
            {
                format = reader.ReadInt16();
                channels = reader.ReadInt16();
                rate = reader.ReadInt32();
                reader.ReadInt32();
                reader.ReadInt16();
                bits = reader.ReadInt16();
            }
            else if (id == "data")
            {
                if (format != 1 || bits != 16 || channels <= 0)
                    throw new InvalidDataException();
                var count = (int)Math.Min(size, reader.BaseStream.Length - reader.BaseStream.Position) / 2;
                var samples = new short[count];
                for (var i = 0; i < count; i++)
                    samples[i] = reader.ReadInt16();
                return (samples, rate, channels);
            }
            reader.BaseStream.Position = next;
        }
        throw new InvalidDataException();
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
            await WriteAsync(list, ct).ConfigureAwait(false);
            File.Delete(Path.Combine(paths.SfxCustom, entry.File));
        }
        finally { _gate.Release(); }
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
            return []; // Danh mục hỏng thì coi như trống, không làm hỏng việc dựng video.
        }
    }

    private async Task WriteAsync(List<Entry> list, CancellationToken ct)
    {
        var temp = CustomCatalog + ".tmp";
        await File.WriteAllTextAsync(temp, JsonSerializer.Serialize(list, Options), ct).ConfigureAwait(false);
        File.Move(temp, CustomCatalog, overwrite: true);
    }

    [GeneratedRegex(@"max_volume:\s*(-?[\d.]+) dB")]
    private static partial Regex MaxVolume();
}
