using AFIVIDEO.Core.Interfaces;
using AFIVIDEO.Infrastructure.Processes;
using AFIVIDEO.Infrastructure.Storage;

namespace AFIVIDEO.Infrastructure.Media;

/// <summary>Chọn bộ mã hóa H.264 bằng cách encode thử thật.</summary>
internal sealed class EncoderSelector(AppPaths paths)
{
    private static readonly string[] Candidates = ["h264_nvenc", "h264_qsv", "h264_amf", "h264_mf"];
    private readonly SemaphoreSlim _lock = new(1, 1);
    private string? _encoder;

    public async Task<string> GetAsync(CancellationToken ct)
    {
        await _lock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (_encoder is not null)
                return _encoder;
            foreach (var name in Candidates)
            {
                var result = await ProcessRunner.RunAsync(paths.Ffmpeg,
                    ["-v", "error", "-f", "lavfi", "-i", "testsrc2=s=1080x1920:r=30", "-frames:v", "15",
                     "-pix_fmt", "nv12", "-c:v", name, "-b:v", "8M", "-f", "null", "-"], ct).ConfigureAwait(false);
                if (result.ExitCode == 0)
                    return _encoder = name;
            }
            throw new UserException("Máy không có bộ mã hóa H.264 nào dùng được (NVENC, QSV, AMF, Media Foundation).");
        }
        finally { _lock.Release(); }
    }
}
