using System.Diagnostics;
using System.Text;
using AFIVIDEO.Core.Interfaces;

namespace AFIVIDEO.Infrastructure.Processes;

internal sealed record ProcessResult(int ExitCode, string Output, string Error);

internal static class ProcessRunner
{
    /// <summary>Chạy tiến trình không qua shell; hủy là tắt cả cây tiến trình.</summary>
    public static async Task<ProcessResult> RunAsync(string exe, IEnumerable<string> args, CancellationToken ct,
        string? workingDirectory = null, IReadOnlyDictionary<string, string>? environment = null,
        Action<string>? onError = null)
    {
        if (!File.Exists(exe))
            throw new UserException($"Chưa cài {Path.GetFileName(exe)}. Vào ⚙ Cài đặt và bấm \"Tải thư viện\".");

        var info = new ProcessStartInfo(exe, args)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
            WorkingDirectory = workingDirectory ?? "",
        };
        foreach (var (key, value) in environment ?? new Dictionary<string, string>())
            info.Environment[key] = value;

        ct.ThrowIfCancellationRequested();
        using var process = Process.Start(info) ?? throw new InvalidOperationException($"Không chạy được {exe}");
        ChildJob.Add(process);
        process.StandardInput.Close();

        var error = new StringBuilder();
        var readOut = process.StandardOutput.ReadToEndAsync(CancellationToken.None);
        var readError = Task.Run(async () =>
        {
            while (await process.StandardError.ReadLineAsync().ConfigureAwait(false) is { } line)
            {
                error.AppendLine(line);
                onError?.Invoke(line);
            }
        }, CancellationToken.None);

        try
        {
            await process.WaitForExitAsync(ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            try { process.Kill(entireProcessTree: true); } catch (InvalidOperationException) { }
            await process.WaitForExitAsync(CancellationToken.None).ConfigureAwait(false);
            throw;
        }
        await readError.ConfigureAwait(false);
        return new ProcessResult(process.ExitCode, await readOut.ConfigureAwait(false), error.ToString());
    }

    public static async Task<ProcessResult> RunCheckedAsync(string exe, IEnumerable<string> args, CancellationToken ct,
        string? workingDirectory = null, IReadOnlyDictionary<string, string>? environment = null,
        Action<string>? onError = null)
    {
        var result = await RunAsync(exe, args, ct, workingDirectory, environment, onError).ConfigureAwait(false);
        if (result.ExitCode != 0)
        {
            var tail = string.Join('\n', result.Error.Split('\n').TakeLast(25)).Trim();
            throw new InvalidOperationException($"{Path.GetFileName(exe)} lỗi (mã {result.ExitCode}):\n{tail}");
        }
        return result;
    }
}
