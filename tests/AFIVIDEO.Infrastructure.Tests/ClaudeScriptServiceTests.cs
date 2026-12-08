using System.Net;
using System.Net.Sockets;
using System.Text;
using AFIVIDEO.Core.Interfaces;
using AFIVIDEO.Core.Models;
using AFIVIDEO.Infrastructure.Ai;

namespace AFIVIDEO.Infrastructure.Tests;

/// <summary>Gọi SDK thật tới máy chủ giả trên máy, không tốn tiền.</summary>
public class ClaudeScriptServiceTests
{
    private sealed class Key(string? value) : ISecretStore
    {
        public string? Read() => value;
        public void Write(string? v) => throw new NotSupportedException();
    }

    private static string Reply(string text, string stop = "end_turn") => $$"""
        {"id":"msg_1","type":"message","role":"assistant","model":"claude-opus-5-5","stop_reason":"{{stop}}","stop_sequence":null,
         "content":[{"type":"text","text":{{System.Text.Json.JsonSerializer.Serialize(text)}} }],
         "usage":{"input_tokens":1000,"output_tokens":500} }
        """;

    private static async Task<(T? Result, Exception? Error, List<string> Requests)> RunAsync<T>(Func<ClaudeScriptService, Task<T>> act, int status, params string[] replies)
    {
        var probe = new TcpListener(IPAddress.Loopback, 0);
        probe.Start();
        var port = ((IPEndPoint)probe.LocalEndpoint).Port;
        probe.Stop();
        using var http = new HttpListener();
        http.Prefixes.Add($"http://127.0.0.1:{port}/");
        http.Start();
        var requests = new List<string>();
        _ = Task.Run(async () =>
        {
            foreach (var reply in replies)
            {
                var context = await http.GetContextAsync();
                using (var reader = new StreamReader(context.Request.InputStream, Encoding.UTF8))
                    requests.Add(context.Request.Headers["anthropic-beta"] + "\n" + await reader.ReadToEndAsync());
                context.Response.StatusCode = status;
                context.Response.ContentType = "application/json";
                await context.Response.OutputStream.WriteAsync(Encoding.UTF8.GetBytes(reply));
                context.Response.Close();
            }
        });
        try
        {
            return (await act(new ClaudeScriptService(new Key("test")) { BaseUrl = $"http://127.0.0.1:{port}" }), null, requests);
        }
        catch (Exception ex) { return (default, ex, requests); }
    }

    private static Project Sample(int count) => new() { Product = { Name = "Xịt lạnh" }, ScriptOptions = { VariantCount = count } };
    private static Task<ScriptResult> Generate(ClaudeScriptService s, int n) => s.GenerateAsync(Sample(n), new Progress<WorkProgress>(), default);

    [Fact]
    public async Task Generates_InBatches_AndSendsExpectedRequest()
    {
        var (result, error, requests) = await RunAsync(s => Generate(s, 6), 200,
            Reply("""{"scripts":["Một hai ba.","b","c","d","e"]}"""), Reply("""{"scripts":["f"]}"""));
        Assert.Null(error);
        Assert.Equal(6, result!.Scripts.Count);
        Assert.Equal(2 * (1000 * 4m + 500 * 20m) / 1_000_000, result.CostUsd);
        Assert.Contains("server-side-fallback-2026-07-01", requests[0]);
        Assert.Contains("claude-opus-5-5", requests[0]);
        Assert.Contains("json_schema", requests[0]);
        Assert.Contains("\"fallbacks\":\"default\"", requests[0]);
        Assert.Contains("mo_dau_da_dung", requests[1]);
    }

    [Theory]
    [InlineData(200, "refusal", "từ chối")]
    [InlineData(200, "max_tokens", "bị cắt")]
    [InlineData(401, "end_turn", "API key")]
    public async Task ReportsFriendlyErrors(int status, string stop, string expected)
    {
        var body = status == 200 ? Reply("{}", stop) : """{"type":"error","error":{"type":"authentication_error","message":"invalid"}}""";
        var (_, error, _) = await RunAsync(s => Generate(s, 1), status, body);
        Assert.Contains(expected, Assert.IsType<UserException>(error).Message);
    }

    [Fact]
    public async Task MissingKey_IsExplained() =>
        await Assert.ThrowsAsync<UserException>(() => new ClaudeScriptService(new Key(null)).GenerateAsync(Sample(1), new Progress<WorkProgress>(), default));
}
