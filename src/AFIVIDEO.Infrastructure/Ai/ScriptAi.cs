using System.Text.Json;
using AFIVIDEO.Core.Interfaces;
using AFIVIDEO.Core.Models;
using AFIVIDEO.Infrastructure.Storage;

namespace AFIVIDEO.Infrastructure.Ai;

/// <summary>Chuyển yêu cầu viết kịch bản tới AI người dùng chọn; lựa chọn lưu trong ai.json.</summary>
public sealed class ScriptAi : IScriptAi
{
    private readonly AppPaths _paths;
    private readonly Dictionary<AiProvider, (ISecretStore Key, IScriptService Service)> _ai;
    private AiProvider _provider;

    public ScriptAi(AppPaths paths, ISecretStore claudeKey, ISecretStore geminiKey,
        IScriptService? claude = null, IScriptService? gemini = null)
    {
        _paths = paths;
        _ai = new()
        {
            [AiProvider.Claude] = (claudeKey, claude ?? new ClaudeScriptService(claudeKey)),
            [AiProvider.Gemini] = (geminiKey, gemini ?? new GeminiScriptService(geminiKey)),
        };
        _provider = Load() ?? (!HasKey(AiProvider.Claude) && HasKey(AiProvider.Gemini) ? AiProvider.Gemini : AiProvider.Claude);
    }

    private string FilePath => Path.Combine(_paths.Root, "ai.json");

    public AiProvider Provider
    {
        get => _provider;
        set
        {
            if (_provider == value)
                return;
            _provider = value;
            try
            {
                Directory.CreateDirectory(_paths.Root);
                File.WriteAllText(FilePath, JsonSerializer.Serialize(new Saved(value.ToString())));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Không lưu được thì lần sau mở app chọn lại; không chặn việc đang làm.
            }
        }
    }

    public bool HasKey(AiProvider provider) => _ai[provider].Key.Read() is not null;

    public void SaveKey(AiProvider provider, string? key) => _ai[provider].Key.Write(key);

    public Task<ScriptResult> GenerateAsync(Project project, IProgress<WorkProgress> progress, CancellationToken ct) =>
        _ai[_provider].Service.GenerateAsync(project, progress, ct);

    private AiProvider? Load()
    {
        try
        {
            return File.Exists(FilePath) && Enum.TryParse<AiProvider>(JsonSerializer.Deserialize<Saved>(File.ReadAllText(FilePath))?.Provider, out var p)
                ? p : null;
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private sealed record Saved(string Provider);
}
