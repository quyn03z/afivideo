using System.Net;
using System.Text;
using System.Text.Json;
using AFIVIDEO.Core.Interfaces;
using AFIVIDEO.Core.Models;
using AFIVIDEO.Infrastructure.Ai;
using AFIVIDEO.Infrastructure.Storage;

namespace AFIVIDEO.Infrastructure.Tests;

/// <summary>Gemini qua máy chủ giả (HttpMessageHandler), không gọi Google, không tốn tiền.</summary>
public sealed class GeminiScriptServiceTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "AFI gemini " + Guid.NewGuid().ToString("N")[..8]);

    public void Dispose()
    {
        if (Directory.Exists(_root))
            Directory.Delete(_root, true);
    }

    private sealed class Key(string? value) : ISecretStore
    {
        public string? Value { get; private set; } = value;
        public string? Read() => Value;
        public void Write(string? v) => Value = string.IsNullOrWhiteSpace(v) ? null : v;
    }

    private sealed class FakeServer(params (HttpStatusCode Status, string Body)[] replies) : HttpMessageHandler
    {
        private int _next;
        public List<(HttpRequestMessage Request, string Body)> Requests { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Requests.Add((request, await request.Content!.ReadAsStringAsync(ct)));
            var (status, body) = replies[Math.Min(_next++, replies.Length - 1)];
            return new HttpResponseMessage(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") };
        }
    }

    private static string Reply(string json, string finish = "STOP") => JsonSerializer.Serialize(new
    {
        candidates = new[] { new { content = new { role = "model", parts = new object[] { new { text = "nghĩ...", thought = true }, new { text = json } } }, finishReason = finish } },
        usageMetadata = new { promptTokenCount = 1000, candidatesTokenCount = 400, thoughtsTokenCount = 100 },
    });

    private static Project Sample(int count) => new()
    {
        Product = { Name = "Xịt lạnh", Info = "Làm mát tức thì, chai 200ml", Audience = "Người chơi thể thao" },
        ScriptOptions = { VariantCount = count, ExtraPrompt = "Xưng mình - bạn" },
    };

    private static (GeminiScriptService, FakeServer) Create(string? key, params (HttpStatusCode, string)[] replies)
    {
        var server = new FakeServer(replies);
        return (new GeminiScriptService(new Key(key), new HttpClient(server)) { BaseUrl = "http://fake" }, server);
    }

    [Fact]
    public async Task Generates_InBatches_FromStep1Description()
    {
        var (service, server) = Create("gm-key",
            (HttpStatusCode.OK, Reply("""{"scripts":["Một hai ba.","b","c","d","e"]}""")),
            (HttpStatusCode.OK, Reply("""{"scripts":["f","g"]}""")));
        var result = await service.GenerateAsync(Sample(6), new Progress<WorkProgress>(), default);

        Assert.Equal(["Một hai ba.", "b", "c", "d", "e", "f"], result.Scripts);
        var (input, output) = GeminiScriptService.Price(DateTimeOffset.UtcNow);
        Assert.Equal(2 * (1000 * input + 500 * output), result.CostUsd);

        var (request, body) = server.Requests[0];
        Assert.Equal("http://fake/v1beta/models/gemini-3.8-flash:generateContent", request.RequestUri!.ToString());
        Assert.Equal("gm-key", request.Headers.GetValues("x-goog-api-key").Single());
        Assert.DoesNotContain("gm-key", request.RequestUri.ToString()); // key không nằm trên URL
        using var json = JsonDocument.Parse(body);
        var prompt = json.RootElement.GetProperty("contents")[0].GetProperty("parts")[0].GetProperty("text").GetString()!;
        Assert.Contains("Xịt lạnh", prompt);
        Assert.Contains("Làm mát tức thì", prompt);
        Assert.Contains("Người chơi thể thao", prompt);
        Assert.Contains("Xưng mình - bạn", prompt);
        Assert.Contains("Viết 5 kịch bản", prompt);
        Assert.Equal("application/json", json.RootElement.GetProperty("generationConfig").GetProperty("responseMimeType").GetString());
        Assert.Contains("affiliate", json.RootElement.GetProperty("systemInstruction").GetProperty("parts")[0].GetProperty("text").GetString());
        Assert.Contains("mo_dau_da_dung", server.Requests[1].Body); // đợt sau tránh lặp câu mở đầu
    }

    [Theory]
    [InlineData(HttpStatusCode.BadRequest, """{"error":{"code":400,"message":"API key not valid.","status":"INVALID_ARGUMENT","details":[{"@type":"type.googleapis.com/google.rpc.ErrorInfo","reason":"API_KEY_INVALID"}]}}""", "không đúng")]
    [InlineData(HttpStatusCode.TooManyRequests, """{"error":{"code":429,"message":"Quota exceeded","status":"RESOURCE_EXHAUSTED"}}""", "giới hạn")]
    [InlineData(HttpStatusCode.Forbidden, """{"error":{"code":403,"message":"denied","status":"PERMISSION_DENIED"}}""", "không có quyền")]
    [InlineData(HttpStatusCode.BadRequest, """{"error":{"code":400,"message":"Bad schema","status":"INVALID_ARGUMENT"}}""", "Bad schema")]
    public async Task ReportsFriendlyHttpErrors(HttpStatusCode status, string body, string expected)
    {
        var (service, _) = Create("k", (status, body));
        var error = await Assert.ThrowsAsync<UserException>(() => service.GenerateAsync(Sample(1), new Progress<WorkProgress>(), default));
        Assert.Contains(expected, error.Message);
    }

    [Theory]
    [InlineData("SAFETY", "từ chối")]
    [InlineData("MAX_TOKENS", "bị cắt")]
    public async Task ReportsBlockedOrCutReplies(string finish, string expected)
    {
        var (service, _) = Create("k", (HttpStatusCode.OK, Reply("{}", finish)));
        var error = await Assert.ThrowsAsync<UserException>(() => service.GenerateAsync(Sample(1), new Progress<WorkProgress>(), default));
        Assert.Contains(expected, error.Message);
    }

    [Fact]
    public async Task RetriesWhenServerBusy()
    {
        var (service, server) = Create("k", (HttpStatusCode.ServiceUnavailable, "{}"), (HttpStatusCode.OK, Reply("""{"scripts":["a"]}""")));
        var result = await service.GenerateAsync(Sample(1), new Progress<WorkProgress>(), default);
        Assert.Equal(["a"], result.Scripts);
        Assert.Equal(2, server.Requests.Count);
    }

    [Fact]
    public async Task MissingKey_IsExplained()
    {
        var (service, server) = Create(null, (HttpStatusCode.OK, "{}"));
        var error = await Assert.ThrowsAsync<UserException>(() => service.GenerateAsync(Sample(1), new Progress<WorkProgress>(), default));
        Assert.Contains("Gemini", error.Message);
        Assert.Empty(server.Requests);
    }

    private sealed class Named(string name) : IScriptService
    {
        public Task<ScriptResult> GenerateAsync(Project project, IProgress<WorkProgress> progress, CancellationToken ct) =>
            Task.FromResult(new ScriptResult([name], 0));
    }

    [Fact]
    public async Task ScriptAi_RoutesToChosenAi_AndRemembersChoice()
    {
        var paths = new AppPaths(_root);
        Key claudeKey = new(null), geminiKey = new("g");
        var ai = new ScriptAi(paths, claudeKey, geminiKey, new Named("claude"), new Named("gemini"));
        Assert.Equal(AiProvider.Gemini, ai.Provider); // chỉ có key Gemini thì chọn sẵn Gemini
        Assert.Equal(["gemini"], (await ai.GenerateAsync(new Project(), new Progress<WorkProgress>(), default)).Scripts);

        ai.SaveKey(AiProvider.Claude, "c");
        ai.Provider = AiProvider.Claude;
        Assert.True(ai.HasKey(AiProvider.Claude));
        Assert.Equal(["claude"], (await ai.GenerateAsync(new Project(), new Progress<WorkProgress>(), default)).Scripts);

        var reopened = new ScriptAi(paths, claudeKey, geminiKey, new Named("claude"), new Named("gemini"));
        Assert.Equal(AiProvider.Claude, reopened.Provider);
    }
}
