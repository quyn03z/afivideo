using System.Text.Json;
using AFIVIDEO.Core.Interfaces;
using AFIVIDEO.Core.Models;
using AFIVIDEO.Infrastructure.Storage;
using Anthropic;
using Anthropic.Exceptions;
using Anthropic.Models.Beta;
using Anthropic.Models.Beta.Messages;

namespace AFIVIDEO.Infrastructure.Ai;

public sealed class ClaudeScriptService(ISecretStore secrets) : IScriptService
{
    private const string Model = "claude-opus-5-5";
    private const decimal InputPrice = 4m / 1_000_000;   // USD mỗi token
    private const decimal OutputPrice = 20m / 1_000_000;

    /// <summary>Chỉ dùng khi kiểm thử với máy chủ giả.</summary>
    internal string? BaseUrl { get; init; }

    public async Task<ScriptResult> GenerateAsync(Project project, IProgress<WorkProgress> progress, CancellationToken ct)
    {
        var key = secrets.Read() ?? throw new UserException("Chưa nhập API key Claude. Vào ⚙ Cài đặt để nhập, chọn AI khác, hoặc dùng \"Thêm thủ công\".");
        using var client = BaseUrl is null ? new AnthropicClient { ApiKey = key } : new AnthropicClient { ApiKey = key, BaseUrl = BaseUrl, MaxRetries = 0 };
        var images = await LoadImagesAsync(project.Product.ReferenceImages, ct).ConfigureAwait(false);

        var count = Math.Clamp(project.ScriptOptions.VariantCount, 1, 20);
        var scripts = new List<string>();
        var cost = 0m;
        while (scripts.Count < count)
        {
            progress.Report(new(100.0 * scripts.Count / count, $"AI đang viết kịch bản {scripts.Count + 1}/{count}..."));
            var want = Math.Min(ScriptPrompt.BatchSize, count - scripts.Count);
            var (batch, price) = await RequestAsync(client, project, images, scripts, want, ct).ConfigureAwait(false);
            cost += price;
            if (batch.Count == 0)
                throw new UserException("AI không trả về kịch bản nào. Hãy thử lại.");
            scripts.AddRange(batch.Take(want));
        }
        progress.Report(new(100, $"Đã tạo {scripts.Count} kịch bản"));
        return new ScriptResult(scripts, cost);
    }

    private static async Task<(List<string>, decimal)> RequestAsync(AnthropicClient client, Project project,
        IReadOnlyList<BetaContentBlockParam> images, IReadOnlyList<string> previous, int want, CancellationToken ct)
    {
        List<BetaContentBlockParam> content = [.. images, new BetaTextBlockParam { Text = ScriptPrompt.Build(project, previous, want) }];
        BetaMessage message;
        try
        {
            message = await client.Beta.Messages.Create(new MessageCreateParams
            {
                Model = Model,
                MaxTokens = 16000,
                System = ScriptPrompt.System,
                Messages = [new BetaUserMessageParam { Content = content }],
                OutputConfig = new BetaOutputConfig
                {
                    Effort = Effort.Medium,
                    Format = new BetaJsonOutputFormat { Schema = Schema() },
                },
                Betas = [AnthropicBeta.ServerSideFallback2026_07_01],
                Fallbacks = new Default(),
            }, ct).ConfigureAwait(false);
        }
        catch (AnthropicUnauthorizedException ex) { throw new UserException("API key Claude không đúng hoặc đã bị thu hồi.", ex); }
        catch (AnthropicRateLimitException ex) { throw new UserException("Claude đang giới hạn lượt gọi. Đợi một phút rồi thử lại.", ex); }
        catch (Anthropic5xxException ex) { throw new UserException("Máy chủ Claude đang bận. Hãy thử lại sau.", ex); }
        catch (AnthropicApiException ex) { throw new UserException("Claude từ chối yêu cầu: " + ex.Message, ex); }
        catch (AnthropicIOException ex) { throw new UserException("Không kết nối được tới Claude. Kiểm tra mạng.", ex); }

        var cost = message.Usage.InputTokens * InputPrice + message.Usage.OutputTokens * OutputPrice;
        if (message.StopReason == BetaStopReason.Refusal)
            throw new UserException("AI từ chối viết nội dung này. Hãy kiểm tra lại thông tin sản phẩm.");
        if (message.StopReason == BetaStopReason.MaxTokens)
            throw new UserException("Kịch bản bị cắt vì quá dài. Giảm thời lượng mục tiêu rồi thử lại.");

        var text = string.Concat(message.Content.Select(b => b.Value).OfType<BetaTextBlock>().Select(t => t.Text));
        try
        {
            using var json = JsonDocument.Parse(text);
            var list = json.RootElement.GetProperty("scripts").EnumerateArray()
                .Select(e => e.GetString()?.Trim() ?? "").Where(s => s.Length > 0).ToList();
            return (list, cost);
        }
        catch (Exception ex) when (ex is JsonException or KeyNotFoundException or InvalidOperationException)
        {
            throw new UserException("AI trả về dữ liệu không đúng định dạng. Hãy thử lại.", ex);
        }
    }

    private static Dictionary<string, JsonElement> Schema() => new()
    {
        ["type"] = JsonSerializer.SerializeToElement("object"),
        ["properties"] = JsonSerializer.SerializeToElement(new { scripts = new { type = "array", items = new { type = "string" } } }),
        ["required"] = JsonSerializer.SerializeToElement(new[] { "scripts" }),
        ["additionalProperties"] = JsonSerializer.SerializeToElement(false),
    };

    private static async Task<IReadOnlyList<BetaContentBlockParam>> LoadImagesAsync(IEnumerable<string> files, CancellationToken ct)
    {
        var result = new List<BetaContentBlockParam>();
        foreach (var (data, mime) in await ScriptPrompt.LoadImagesAsync(files, ct).ConfigureAwait(false))
        {
            var type = mime switch
            {
                "image/png" => MediaType.ImagePng,
                "image/webp" => MediaType.ImageWebP,
                _ => MediaType.ImageJpeg,
            };
            result.Add(new BetaImageBlockParam { Source = new BetaBase64ImageSource { Data = data, MediaType = type } });
        }
        return result;
    }
}
