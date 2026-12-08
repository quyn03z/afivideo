using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using AFIVIDEO.Core.Interfaces;
using AFIVIDEO.Infrastructure.Processes;
using AFIVIDEO.Infrastructure.Storage;

namespace AFIVIDEO.Infrastructure.Voice;

/// <summary>Giữ một tiến trình Python VieNeu-TTS, trao đổi JSON từng dòng qua stdin/stdout.</summary>
public sealed class VieNeuTtsService(AppPaths paths) : ITtsService, IDisposable
{
    private const string EngineVersion = "vieneu-3.8.6-v3turbo";
    private readonly SemaphoreSlim _lock = new(1, 1);
    private Process? _process;
    private string _lastError = "";

    public async Task<string> SynthesizeAsync(string text, string voice, CancellationToken ct)
    {
        var dir = Path.Combine(paths.Cache, "voice");
        Directory.CreateDirectory(dir);
        var key = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes($"{EngineVersion}|{voice}|{text}")))[..32];
        var file = Path.Combine(dir, key + ".wav");
        if (File.Exists(file))
            return file;

        await _lock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (File.Exists(file))
                return file;
            var process = await EnsureStartedAsync(ct).ConfigureAwait(false);
            var id = Guid.NewGuid().ToString("N");
            var temp = Path.Combine(dir, id + ".tmp.wav");
            try
            {
                await process.StandardInput.WriteLineAsync(
                    JsonSerializer.Serialize(new { id, text, voice, @out = temp }).AsMemory(), ct).ConfigureAwait(false);
                await process.StandardInput.FlushAsync(ct).ConfigureAwait(false);
                using var reply = await ReadAsync(process, ct).ConfigureAwait(false);
                if (!reply.RootElement.GetProperty("ok").GetBoolean())
                    throw new InvalidOperationException("Lỗi giọng đọc: " + reply.RootElement.GetProperty("error").GetString());
                File.Move(temp, file, overwrite: true);
                return file;
            }
            catch (Exception ex) when (ex is OperationCanceledException or IOException or JsonException)
            {
                Stop(); // Giao thức có thể lệch nhịp: khởi động lại ở lần sau.
                throw;
            }
            finally { File.Delete(temp); }
        }
        finally { _lock.Release(); }
    }

    private async Task<Process> EnsureStartedAsync(CancellationToken ct)
    {
        if (_process is { HasExited: false })
            return _process;
        Stop();
        if (!File.Exists(paths.TtsPython))
            throw new UserException("Chưa cài giọng đọc. Vào ⚙ Cài đặt và bấm \"Tải thư viện\".");

        var info = new ProcessStartInfo(paths.TtsPython, ["-I", paths.TtsWorker])
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardInputEncoding = new UTF8Encoding(false),
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
            WorkingDirectory = paths.TtsHome,
        };
        info.Environment["HF_HOME"] = paths.TtsModels;
        info.Environment["HF_HUB_DISABLE_TELEMETRY"] = "1";
        info.Environment["PYTHONIOENCODING"] = "utf-8";
        if (File.Exists(paths.TtsReady))
            info.Environment["HF_HUB_OFFLINE"] = "1";

        var process = Process.Start(info) ?? throw new InvalidOperationException("Không chạy được Python.");
        ChildJob.Add(process);
        _process = process;
        _lastError = "";
        process.ErrorDataReceived += (_, e) => { if (!string.IsNullOrWhiteSpace(e.Data)) _lastError = e.Data; };
        process.BeginErrorReadLine();

        try
        {
            using var ready = await ReadAsync(process, ct).ConfigureAwait(false);
            if (!ready.RootElement.GetProperty("ready").GetBoolean())
                throw new InvalidOperationException("Không khởi động được giọng đọc: " + ready.RootElement.GetProperty("error").GetString());
            return process;
        }
        catch
        {
            Stop();
            throw;
        }
    }

    private async Task<JsonDocument> ReadAsync(Process process, CancellationToken ct)
    {
        var line = await process.StandardOutput.ReadLineAsync(ct).ConfigureAwait(false)
            ?? throw new IOException("Tiến trình giọng đọc đã dừng. " + _lastError);
        return JsonDocument.Parse(line);
    }

    private void Stop()
    {
        if (_process is null)
            return;
        try { _process.Kill(entireProcessTree: true); } catch (InvalidOperationException) { }
        _process.Dispose();
        _process = null;
    }

    public void Dispose() => Stop();
}
