using System.IO.Compression;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using AFIVIDEO.Core.Interfaces;
using AFIVIDEO.Core.Models;
using AFIVIDEO.Infrastructure.Processes;
using AFIVIDEO.Infrastructure.Storage;

namespace AFIVIDEO.Infrastructure.Bootstrap;

/// <summary>Kiểm tra và tải thư viện: phiên bản cố định, xác minh SHA-256, tải tiếp khi đứt mạng.</summary>
public sealed class BootstrapService(AppPaths paths, ITtsService tts) : IBootstrapService
{
    private sealed record Package(string Name, string Url, string Sha256, string Folder, string[] Files);

    private const int MaxAttempts = 8;
    private const string PythonVersion = "3.12";

    private Package Ffmpeg => new("FFmpeg",
        "https://github.com/FFmpeg-Builds/FFmpeg-Builds/releases/download/autobuild-2026-11-30-12-45/ffmpeg-n8.1.3-1018-g945159fc5b-win64-lgpl-8.1.zip",
        "a38f0e8a61686838186ac51e7b81afe3e23a5950b5e9346b38114689da8e02bc",
        Path.GetDirectoryName(paths.Ffmpeg)!, ["ffmpeg.exe", "ffprobe.exe", "LICENSE.txt"]);

    private Package Uv => new("uv",
        "https://github.com/astral-sh/uv/releases/download/0.13.12/uv-x86_64-pc-windows-msvc.zip",
        "12c4aa5774d2924cbc8b9b7a6b351951f9dfc5d7f11995742ed558434114bd1d",
        Path.GetDirectoryName(paths.Uv)!, ["uv.exe"]);

    public Task<IReadOnlyList<DependencyStatus>> CheckAsync(CancellationToken ct = default) =>
        Task.Run<IReadOnlyList<DependencyStatus>>(() =>
        [
            new("FFmpeg", File.Exists(paths.Ffmpeg) && File.Exists(paths.Ffprobe) ? paths.Ffmpeg : null),
            new("Giọng đọc VieNeu-TTS", File.Exists(paths.TtsReady) ? paths.TtsHome : null),
        ], ct);

    public async Task InstallAsync(IProgress<WorkProgress> progress, CancellationToken ct)
    {
        Directory.CreateDirectory(paths.Dependencies);
        if (!File.Exists(paths.Ffmpeg) || !File.Exists(paths.Ffprobe))
            await InstallPackageAsync(Ffmpeg, progress, ct).ConfigureAwait(false);

        if (!File.Exists(paths.TtsReady))
        {
            if (!File.Exists(paths.Uv))
                await InstallPackageAsync(Uv, progress, ct).ConfigureAwait(false);
            var env = new Dictionary<string, string>
            {
                ["UV_PYTHON_INSTALL_DIR"] = Path.Combine(paths.Dependencies, "python"),
                ["UV_CACHE_DIR"] = Path.Combine(paths.Cache, "uv"),
                ["UV_HTTP_TIMEOUT"] = "600",
                ["UV_CONCURRENT_DOWNLOADS"] = "2",
                ["UV_NO_CONFIG"] = "1",
            };
            void Log(string line) => progress.Report(new(-1, "Giọng đọc: " + line.Trim()));

            progress.Report(new(-1, "Cài Python riêng cho giọng đọc..."));
            if (!File.Exists(paths.TtsPython))
                await RetryAsync(() => ProcessRunner.RunCheckedAsync(paths.Uv,
                    ["venv", "--clear", "--managed-python", "--python", PythonVersion, paths.TtsHome], ct, environment: env, onError: Log), ct).ConfigureAwait(false);
            await RetryAsync(() => ProcessRunner.RunCheckedAsync(paths.Uv,
                ["pip", "install", "--python", paths.TtsPython, "--only-binary", ":all:", "--require-hashes", "-r", paths.TtsRequirements],
                ct, environment: env, onError: Log), ct).ConfigureAwait(false);

            progress.Report(new(-1, "Tải model giọng đọc và chạy thử (lần đầu có thể lâu)..."));
            await RetryAsync(() => tts.SynthesizeAsync("Xin chào, giọng đọc đã sẵn sàng.", "Hải Đăng", ct), ct).ConfigureAwait(false);
            await File.WriteAllTextAsync(paths.TtsReady, "ok", ct).ConfigureAwait(false);
        }
        progress.Report(new(100, "Đã cài đủ thư viện"));
    }

    private async Task InstallPackageAsync(Package package, IProgress<WorkProgress> progress, CancellationToken ct)
    {
        var dir = Path.Combine(paths.Dependencies, "dl");
        Directory.CreateDirectory(dir);
        var zip = Path.Combine(dir, package.Name.ToLowerInvariant() + ".zip");

        await DownloadAsync(package, zip, progress, ct).ConfigureAwait(false);
        progress.Report(new(-1, $"{package.Name}: xác minh và giải nén..."));
        string hash;
        await using (var stream = File.OpenRead(zip))
            hash = Convert.ToHexString(await SHA256.HashDataAsync(stream, ct).ConfigureAwait(false));
        if (!hash.Equals(package.Sha256, StringComparison.OrdinalIgnoreCase))
        {
            File.Delete(zip);
            throw new UserException($"File {package.Name} tải về không khớp mã xác minh nên đã bị xóa. Hãy tải lại.");
        }

        // Chỉ lấy đúng các file cần, theo tên, nên đường dẫn trong zip không thể thoát ra ngoài.
        Directory.CreateDirectory(package.Folder);
        await using var archive = await ZipFile.OpenReadAsync(zip, ct).ConfigureAwait(false);
        foreach (var name in package.Files)
        {
            var entry = archive.Entries.FirstOrDefault(e => e.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
            if (entry is null)
            {
                if (name.EndsWith(".exe", StringComparison.Ordinal))
                    throw new UserException($"Gói {package.Name} thiếu {name}.");
                continue;
            }
            var target = Path.Combine(package.Folder, name);
            await entry.ExtractToFileAsync(target + ".tmp", overwrite: true, ct).ConfigureAwait(false);
            File.Move(target + ".tmp", target, overwrite: true);
        }
    }

    private static async Task DownloadAsync(Package package, string file, IProgress<WorkProgress> progress, CancellationToken ct)
    {
        using var http = new HttpClient { Timeout = Timeout.InfiniteTimeSpan };
        http.DefaultRequestHeaders.UserAgent.ParseAdd("AFIVIDEO/1.0");
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                var have = File.Exists(file) ? new FileInfo(file).Length : 0;
                using var request = new HttpRequestMessage(HttpMethod.Get, package.Url);
                if (have > 0)
                    request.Headers.Range = new RangeHeaderValue(have, null);
                using var idle = CancellationTokenSource.CreateLinkedTokenSource(ct);
                idle.CancelAfter(TimeSpan.FromSeconds(60));
                using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, idle.Token).ConfigureAwait(false);
                if (response.StatusCode == HttpStatusCode.RequestedRangeNotSatisfiable)
                    return; // Đã tải đủ; bước xác minh hash sẽ quyết định.
                response.EnsureSuccessStatusCode();
                var append = response.StatusCode == HttpStatusCode.PartialContent;
                if (!append)
                    have = 0;
                var total = have + (response.Content.Headers.ContentLength ?? 0);

                await using var source = await response.Content.ReadAsStreamAsync(idle.Token).ConfigureAwait(false);
                await using var target = new FileStream(file, append ? FileMode.Append : FileMode.Create, FileAccess.Write);
                var buffer = new byte[128 * 1024];
                var shown = -1;
                int read;
                while ((read = await source.ReadAsync(buffer, idle.Token).ConfigureAwait(false)) > 0)
                {
                    idle.CancelAfter(TimeSpan.FromSeconds(60));
                    await target.WriteAsync(buffer.AsMemory(0, read), ct).ConfigureAwait(false);
                    have += read;
                    var percent = total > 0 ? (int)(have * 100 / total) : 0;
                    if (percent == shown)
                        continue;
                    shown = percent;
                    progress.Report(new(percent, $"Tải {package.Name}: {have / 1048576} / {total / 1048576} MB"));
                }
                if (total > 0 && have < total)
                    throw new IOException("Kết nối bị ngắt giữa chừng.");
                return;
            }
            catch (Exception ex) when (!ct.IsCancellationRequested && ex is HttpRequestException or IOException or OperationCanceledException)
            {
                ct.ThrowIfCancellationRequested();
                if (attempt >= MaxAttempts)
                    throw new UserException($"Không tải được {package.Name} sau {MaxAttempts} lần. Kiểm tra mạng rồi bấm tải lại, phần đã tải được giữ nguyên.", ex);
                progress.Report(new(-1, $"{package.Name}: mất kết nối, thử lại lần {attempt + 1}..."));
                await Task.Delay(TimeSpan.FromSeconds(Math.Min(15, attempt * 3)), ct).ConfigureAwait(false);
            }
        }
    }

    private static async Task RetryAsync(Func<Task> action, CancellationToken ct)
    {
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                await action().ConfigureAwait(false);
                return;
            }
            catch (Exception ex) when (attempt < 3 && ex is InvalidOperationException or IOException)
            {
                if (attempt >= 3)
                    throw;
                await Task.Delay(TimeSpan.FromSeconds(3), ct).ConfigureAwait(false);
            }
        }
    }
}
