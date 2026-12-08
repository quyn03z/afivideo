using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using AFIVIDEO.Core.Interfaces;
using AFIVIDEO.Core.Models;

namespace AFIVIDEO.Infrastructure.Ai;

/// <summary>
/// Viết kịch bản bằng Gemini qua REST API (generateContent), cùng lời nhắc với Claude.
/// Key lấy tại aistudio.google.com/apikey; gói miễn phí có giới hạn số lượt mỗi phút/ngày.
/// </summary>
public sealed class GeminiScriptService(ISecretStore secrets, HttpClient? http = null) : IScriptService
{
    /// <summary>Bản Flash ổn định mới nhất (12/2026), có gói miễn phí.</summary>
    internal const string Model = "gemini-3.8-flash";

    private static readonly HttpClient Shared = new() { Timeout = TimeSpan.FromMinutes(5) };
    private readonly HttpClient _http = http ?? Shared;

    /// <summary>Chỉ dùng khi kiểm thử với máy chủ giả.</summary>
    internal string BaseUrl { get; init; } = "https://generativelanguage.googleapis.com";

    /// <summary>Giá gói trả phí, USD mỗi token (đầu ra gồm cả token suy nghĩ). Google tăng giá từ 01/01/2027.</summary>
    internal static (decimal Input, decimal Output) Price(DateTimeOffset now) => now < new DateTimeOffset(2027, 1, 1, 0, 0, 0, TimeSpan.Zero)
        ? (0.75m / 1_000_000, 3.75m / 1_000_000)
        : (1.50m / 1_000_000, 7.50m / 1_000_000);

    public async Task<ScriptResult> GenerateAsync(Project project, IProgress<WorkProgress> progress, CancellationToken ct)
    {
        var key = secrets.Read() ?? throw new UserException("Chưa nhập API key Gemini. Vào ⚙ Cài đặt để nhập, chọn AI khác, hoặc dùng \"Thêm thủ công\".");
        var images = await ScriptPrompt.LoadImagesAsync(project.Product.ReferenceImages, ct).ConfigureAwait(false);

        var count = Math.Clamp(project.ScriptOptions.VariantCount, 1, 20);
        var scripts = new List<string>();
        var cost = 0m;
        while (scripts.Count < count)
        {
            progress.Report(new(100.0 * scripts.Count / count, $"Gemini đang viết kịch bản {scripts.Count + 1}/{count}..."));
            var want = Math.Min(ScriptPrompt.BatchSize, count - scripts.Count);
            var (batch, price) = await RequestAsync(key, Body(project, images, scripts, want), ct).ConfigureAwait(false);
            cost += price;
            if (batch.Count == 0)
                throw new UserException("Gemini không trả về kịch bản nào. Hãy thử lại.");
            scripts.AddRange(batch.Take(want));
        }
        progress.Report(new(100, $"Đã tạo {scripts.Count} kịch bản"));
        return new ScriptResult(scripts, cost);
    }

    internal static string Body(Project project, IReadOnlyList<(string Data, string Mime)> images, IReadOnlyList<string> previous, int want)
    {
        var parts = new JsonArray();
        foreach (var (data, mime) in images)
            parts.Add(new JsonObject { ["inlineData"] = new JsonObject { ["mimeType"] = mime, ["data"] = data } });
        parts.Add(new JsonObject { ["text"] = ScriptPrompt.Build(project, previous, want) });
        var body = new JsonObject
        {
            ["systemInstruction"] = new JsonObject { ["parts"] = new JsonArray(new JsonObject { ["text"] = ScriptPrompt.System }) },
            ["contents"] = new JsonArray(new JsonObject { ["role"] = "user", ["parts"] = parts }),
            ["generationConfig"] = new JsonObject
            {
                ["maxOutputTokens"] = 32768,
                ["responseMimeType"] = "application/json",
                ["responseSchema"] = new JsonObject
                {
                    ["type"] = "OBJECT",
                    ["properties"] = new JsonObject { ["scripts"] = new JsonObject { ["type"] = "ARRAY", ["items"] = new JsonObject { ["type"] = "STRING" } } },
                    ["required"] = new JsonArray("scripts"),
                },
            },
        };
        return body.ToJsonString();
    }

    private async Task<(List<string>, decimal)> RequestAsync(string key, string body, CancellationToken ct)
    {
        string text;
        HttpStatusCode status;
        // Máy chủ quá tải (500/503) thì thử lại tối đa 2 lần.
        for (var attempt = 0; ; attempt++)
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, $"{BaseUrl.TrimEnd('/')}/v1beta/models/{Model}:generateContent")
            {
                Content = new StringContent(body, Encoding.UTF8, "application/json"),
            };
            request.Headers.Add("x-goog-api-key", key);
            request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
            try
            {
                using var response = await _http.SendAsync(request, ct).ConfigureAwait(false);
                status = response.StatusCode;
                text = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            }
            catch (HttpRequestException ex) { throw new UserException("Không kết nối được tới Gemini. Kiểm tra mạng.", ex); }
            catch (TaskCanceledException ex) when (!ct.IsCancellationRequested) { throw new UserException("Gemini phản hồi quá lâu. Hãy thử lại.", ex); }
            if (status is (HttpStatusCode.InternalServerError or HttpStatusCode.ServiceUnavailable) && attempt < 2)
            {
                await Task.Delay(TimeSpan.FromSeconds(2 << attempt), ct).ConfigureAwait(false);
                continue;
            }
            break;
        }

        if (status != HttpStatusCode.OK)
            throw Failure(status, text);
        return Parse(text, DateTimeOffset.UtcNow);
    }

    internal static UserException Failure(HttpStatusCode status, string body)
    {
        var (message, reason) = ("", "");
        try
        {
            var error = JsonNode.Parse(body)?["error"];
            message = error?["message"]?.GetValue<string>() ?? "";
            reason = error?["details"]?.AsArray().Select(d => d?["reason"]?.GetValue<string>()).FirstOrDefault(r => r is not null) ?? "";
        }
        catch (JsonException) { }
        return status switch
        {
            _ when reason == "API_KEY_INVALID" || status is HttpStatusCode.Unauthorized
                => new UserException("API key Gemini không đúng hoặc đã bị thu hồi."),
            HttpStatusCode.Forbidden => new UserException("API key Gemini không có quyền dùng Gemini API. Kiểm tra key trong Google AI Studio."),
            HttpStatusCode.TooManyRequests => new UserException("Gemini đang giới hạn lượt gọi (gói miễn phí giới hạn số lượt mỗi phút và mỗi ngày). Đợi một lát rồi thử lại, hoặc giảm số biến thể."),
            HttpStatusCode.NotFound => new UserException($"Gemini không còn hỗ trợ model {Model}. Hãy cập nhật AFIVIDEO."),
            >= HttpStatusCode.InternalServerError => new UserException("Máy chủ Gemini đang bận. Hãy thử lại sau."),
            _ => new UserException("Gemini từ chối yêu cầu: " + (message.Length > 0 ? message : $"lỗi {(int)status}")),
        };
    }

    internal static (List<string>, decimal) Parse(string body, DateTimeOffset now)
    {
        JsonNode? root;
        try { root = JsonNode.Parse(body); }
        catch (JsonException ex) { throw new UserException("Gemini trả về dữ liệu không đúng định dạng. Hãy thử lại.", ex); }

        var usage = root?["usageMetadata"];
        long Tokens(string name) => usage?[name]?.GetValue<long>() ?? 0;
        var (input, output) = Price(now);
        var cost = Tokens("promptTokenCount") * input + (Tokens("candidatesTokenCount") + Tokens("thoughtsTokenCount")) * output;

        if (root?["promptFeedback"]?["blockReason"] is not null)
            throw new UserException("Gemini từ chối viết nội dung này. Hãy kiểm tra lại thông tin sản phẩm.");
        var candidate = root?["candidates"]?.AsArray().FirstOrDefault();
        var finish = candidate?["finishReason"]?.GetValue<string>() ?? "";
        if (finish is "SAFETY" or "PROHIBITED_CONTENT" or "BLOCKLIST" or "SPII" or "RECITATION")
            throw new UserException("Gemini từ chối viết nội dung này. Hãy kiểm tra lại thông tin sản phẩm.");
        if (finish == "MAX_TOKENS")
            throw new UserException("Kịch bản bị cắt vì quá dài. Giảm thời lượng mục tiêu hoặc số biến thể rồi thử lại.");

        // Bỏ phần suy nghĩ (thought), chỉ ghép phần trả lời.
        var text = string.Concat((candidate?["content"]?["parts"]?.AsArray() ?? [])
            .Where(p => p?["thought"]?.GetValue<bool>() != true)
            .Select(p => p?["text"]?.GetValue<string>() ?? "")).Trim();
        if (text.StartsWith("```", StringComparison.Ordinal))
        {
            text = text.Trim('`').Trim();
            if (text.StartsWith("json", StringComparison.OrdinalIgnoreCase))
                text = text[4..];
        }
        try
        {
            using var json = JsonDocument.Parse(text);
            var list = json.RootElement.GetProperty("scripts").EnumerateArray()
                .Select(e => e.GetString()?.Trim() ?? "").Where(s => s.Length > 0).ToList();
            return (list, cost);
        }
        catch (Exception ex) when (ex is JsonException or KeyNotFoundException or InvalidOperationException)
        {
            throw new UserException("Gemini trả về dữ liệu không đúng định dạng. Hãy thử lại.", ex);
        }
    }
}
