using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using AFIVIDEO.Core.Interfaces;
using AFIVIDEO.Core.Models;
using AFIVIDEO.Infrastructure.Processes;
using AFIVIDEO.Infrastructure.Storage;

namespace AFIVIDEO.Infrastructure.Media;

public sealed partial class FfmpegMediaService(AppPaths paths) : IMediaService
{
    internal const string TonemapFilter =
        "zscale=t=linear:npl=203,format=gbrpf32le,tonemap=mobius,zscale=p=bt709:t=bt709:m=bt709:r=tv,format=yuv420p";

    private const double MinScene = 1.0;
    private const double MaxScene = 5.0;
    private readonly SemaphoreSlim _gate = new(4, 4);

    public async Task<MediaInfo> ProbeAsync(string path, CancellationToken ct)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var result = await ProcessRunner.RunCheckedAsync(paths.Ffprobe,
                ["-v", "error", "-select_streams", "v:0", "-show_entries",
                 "stream=width,height,color_transfer:stream_side_data=rotation:format=duration", "-of", "json", path], ct).ConfigureAwait(false);
            using var json = JsonDocument.Parse(result.Output);
            var root = json.RootElement;
            if (!root.TryGetProperty("streams", out var streams) || streams.GetArrayLength() == 0)
                throw new InvalidOperationException("File không có hình.");
            var stream = streams[0];
            var width = stream.GetProperty("width").GetInt32();
            var height = stream.GetProperty("height").GetInt32();
            if (stream.TryGetProperty("side_data_list", out var side))
                foreach (var item in side.EnumerateArray())
                    if (item.TryGetProperty("rotation", out var r) && Math.Abs(r.GetDouble()) % 180 == 90)
                        (width, height) = (height, width);
            var transfer = stream.TryGetProperty("color_transfer", out var t) ? t.GetString() : null;
            var duration = double.Parse(root.GetProperty("format").GetProperty("duration").GetString()!, CultureInfo.InvariantCulture);
            return new MediaInfo(duration, width, height, transfer is "arib-std-b67" or "smpte2084");
        }
        finally { _gate.Release(); }
    }

    public async Task<string> ThumbnailAsync(string path, double atSeconds, bool isHdr, CancellationToken ct)
    {
        var dir = Path.Combine(paths.Cache, "thumbs");
        Directory.CreateDirectory(dir);
        var stamp = File.GetLastWriteTimeUtc(path).Ticks;
        var key = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(
            string.Create(CultureInfo.InvariantCulture, $"{path}|{stamp}|{atSeconds:0.00}|v1"))))[..24];
        var file = Path.Combine(dir, key + ".jpg");
        if (File.Exists(file))
            return file;

        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var temp = $"{file}.{Guid.NewGuid():N}.jpg";
            await ProcessRunner.RunCheckedAsync(paths.Ffmpeg,
                ["-v", "error", "-y", "-ss", atSeconds.ToString("0.000", CultureInfo.InvariantCulture), "-i", path,
                 "-frames:v", "1", "-vf", "scale=270:-2" + (isHdr ? "," + TonemapFilter : ""), "-q:v", "4", temp], ct).ConfigureAwait(false);
            File.Move(temp, file, overwrite: true);
            return file;
        }
        finally { _gate.Release(); }
    }

    public async Task<IReadOnlyList<MediaClip>> SplitScenesAsync(MediaClip clip, CancellationToken ct)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var result = await ProcessRunner.RunCheckedAsync(paths.Ffmpeg,
                ["-hide_banner", "-nostats", "-ss", clip.Start.ToString("0.000", CultureInfo.InvariantCulture),
                 "-t", clip.Duration.ToString("0.000", CultureInfo.InvariantCulture), "-i", clip.Path, "-an",
                 "-vf", "scale=320:-2,select='gt(scene,0.3)',showinfo", "-f", "null", "-"], ct).ConfigureAwait(false);
            var cuts = PtsTime().Matches(result.Error)
                .Select(m => double.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture)).ToList();
            return [.. Split(clip.Duration, cuts).Select(s => new MediaClip
            {
                Path = clip.Path,
                Role = clip.Role,
                IsHdr = clip.IsHdr,
                IsScene = true,
                Start = clip.Start + s.Start,
                Duration = s.Duration,
            })];
        }
        finally { _gate.Release(); }
    }

    /// <summary>Cắt theo điểm đổi cảnh; đoạn dài hơn 5 giây được chia đều, đoạn dưới 1 giây được gộp.</summary>
    internal static IReadOnlyList<(double Start, double Duration)> Split(double duration, IEnumerable<double> cuts)
    {
        var marks = new List<double> { 0 };
        foreach (var cut in cuts.Order())
            if (cut - marks[^1] >= MinScene && duration - cut >= MinScene)
                marks.Add(cut);
        marks.Add(duration);

        var result = new List<(double, double)>();
        for (var i = 0; i + 1 < marks.Count; i++)
        {
            var length = marks[i + 1] - marks[i];
            var parts = Math.Max(1, (int)Math.Ceiling(length / MaxScene));
            for (var p = 0; p < parts; p++)
                result.Add((marks[i] + length * p / parts, length / parts));
        }
        return result;
    }

    [GeneratedRegex(@"pts_time:\s*([0-9.]+)")]
    private static partial Regex PtsTime();
}
