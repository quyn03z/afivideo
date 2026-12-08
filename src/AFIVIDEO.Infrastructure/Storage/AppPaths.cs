namespace AFIVIDEO.Infrastructure.Storage;

/// <summary>Thư mục dữ liệu của người dùng. Biến môi trường AFIVIDEO_DATA cho phép đổi khi thử nghiệm.</summary>
public sealed class AppPaths
{
    public AppPaths(string? root = null)
    {
        var local = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AFIVIDEO");
        var configured = root ?? Environment.GetEnvironmentVariable("AFIVIDEO_DATA");
        Root = string.IsNullOrWhiteSpace(configured) ? local : Path.GetFullPath(configured);
        var deps = Environment.GetEnvironmentVariable("AFIVIDEO_DEPS");
        Dependencies = string.IsNullOrWhiteSpace(deps) ? Path.Combine(Root, "deps") : Path.GetFullPath(deps);
    }

    public string Root { get; }
    public string Dependencies { get; }
    public string Projects => Path.Combine(Root, "projects");
    public string Logs => Path.Combine(Root, "logs");
    public string Cache => Path.Combine(Root, "cache");
    public string Temp => Path.Combine(Root, "temp");

    public string Ffmpeg => Path.Combine(Dependencies, "ffmpeg", "8.1-20261130", "ffmpeg.exe");
    public string Ffprobe => Path.Combine(Dependencies, "ffmpeg", "8.1-20261130", "ffprobe.exe");
    public string Uv => Path.Combine(Dependencies, "uv", "0.13.12", "uv.exe");
    public string TtsHome => Path.Combine(Dependencies, "tts");
    public string TtsPython => Path.Combine(TtsHome, "Scripts", "python.exe");
    public string TtsModels => Path.Combine(Dependencies, "hf");

    /// <summary>Chỉ có khi giọng đọc đã được chạy thử thành công.</summary>
    public string TtsReady => Path.Combine(TtsHome, "ready-3.8.6");
    public string TtsWorker => Path.Combine(AppContext.BaseDirectory, "tts-worker", "worker.py");
    public string TtsRequirements => Path.Combine(AppContext.BaseDirectory, "tts-worker", "requirements.txt");

    public string SfxBuiltIn => Path.Combine(AppContext.BaseDirectory, "assets", "sfx");
    public string SfxCustom => Path.Combine(Root, "sfx");
    public string StickersBuiltIn => Path.Combine(AppContext.BaseDirectory, "assets", "stickers");
    public string StickersCustom => Path.Combine(Root, "stickers");

    public string Publishing => Path.Combine(Root, "publishing");

    public string Renders(Guid project) => Path.Combine(Projects, project.ToString("N"), "renders");
}
