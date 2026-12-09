using System.Buffers.Binary;
using System.Net;
using System.Text;
using System.Text.Json;
using AFIVIDEO.Core.Interfaces;
using AFIVIDEO.Core.Models;
using AFIVIDEO.Infrastructure.Storage;
using AFIVIDEO.Infrastructure.Voice;

namespace AFIVIDEO.Infrastructure.Tests;

/// <summary>ElevenLabs qua máy chủ giả, không gọi ElevenLabs, không tốn credit.</summary>
public sealed class ElevenLabsTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "AFI eleven " + Guid.NewGuid().ToString("N")[..8]);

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

    private sealed class FakeServer(HttpStatusCode status, byte[] body) : HttpMessageHandler
    {
        public List<(HttpRequestMessage Request, string Body)> Requests { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Requests.Add((request, request.Content is null ? "" : await request.Content.ReadAsStringAsync(ct)));
            return new HttpResponseMessage(status) { Content = new ByteArrayContent(body) };
        }
    }

    private (ElevenLabsClient, FakeServer) Create(string? key, HttpStatusCode status, byte[] body)
    {
        var server = new FakeServer(status, body);
        return (new ElevenLabsClient(new AppPaths(_root), new Key(key), new HttpClient(server)) { BaseUrl = "http://fake" }, server);
    }

    [Fact]
    public async Task Synthesize_WritesWav_AndCaches()
    {
        var pcm = new byte[4800];
        new Random(1).NextBytes(pcm);
        var (client, server) = Create("el-key", HttpStatusCode.OK, pcm);
        var voice = ElevenLabsVoices.Encode(ElevenLabsVoices.ModelFlash, "abc123");

        var file = await client.SynthesizeAsync("Xin chào", voice, default);
        var again = await client.SynthesizeAsync("Xin chào", voice, default);

        Assert.Equal(file, again);
        Assert.Single(server.Requests); // Lần hai lấy từ cache, không tốn credit.
        var (request, body) = server.Requests[0];
        Assert.Equal("http://fake/v1/text-to-speech/abc123?output_format=pcm_24000", request.RequestUri!.ToString());
        Assert.Equal("el-key", request.Headers.GetValues("xi-api-key").Single());
        using var json = JsonDocument.Parse(body);
        Assert.Equal("Xin chào", json.RootElement.GetProperty("text").GetString());
        Assert.Equal(ElevenLabsVoices.ModelFlash, json.RootElement.GetProperty("model_id").GetString());
        Assert.Equal("vi", json.RootElement.GetProperty("language_code").GetString());

        var wav = await File.ReadAllBytesAsync(file);
        Assert.Equal("RIFF", Encoding.ASCII.GetString(wav, 0, 4));
        Assert.Equal(24000, BinaryPrimitives.ReadInt32LittleEndian(wav.AsSpan(24)));
        Assert.Equal(pcm.Length, BinaryPrimitives.ReadInt32LittleEndian(wav.AsSpan(40)));
        Assert.Equal(pcm, wav[44..]);
    }

    [Fact]
    public async Task Synthesize_V4_UsesDialogueApi()
    {
        var (client, server) = Create("el-key", HttpStatusCode.OK, [1, 0, 2, 0]);

        await client.SynthesizeAsync("Chào bạn", ElevenLabsVoices.Encode(ElevenLabsVoices.ModelV4, "voice9"), default);

        var (request, body) = server.Requests.Single();
        Assert.Equal("http://fake/v1/text-to-dialogue?output_format=pcm_24000", request.RequestUri!.ToString());
        using var json = JsonDocument.Parse(body);
        var input = json.RootElement.GetProperty("inputs").EnumerateArray().Single();
        Assert.Equal("Chào bạn", input.GetProperty("text").GetString());
        Assert.Equal("voice9", input.GetProperty("voice_id").GetString());
        Assert.Equal("eleven_v4", json.RootElement.GetProperty("model_id").GetString());
        Assert.Equal("vi", json.RootElement.GetProperty("language_code").GetString());
    }

    [Fact]
    public async Task Synthesize_WithoutKey_AsksForKey()
    {
        var (client, server) = Create(null, HttpStatusCode.OK, [0, 0]);
        var ex = await Assert.ThrowsAsync<UserException>(() =>
            client.SynthesizeAsync("a", ElevenLabsVoices.Encode("", "v"), default));
        Assert.Contains("Cài đặt", ex.Message);
        Assert.Empty(server.Requests);
    }

    [Fact]
    public async Task ListVoices_ParsesNameAndLabels()
    {
        var body = JsonSerializer.SerializeToUtf8Bytes(new
        {
            voices = new object[]
            {
                new { voice_id = "v2", name = "Trang", labels = new { gender = "female", accent = "northern" } },
                new { voice_id = "v1", name = "An", labels = new { } },
            },
        });
        var (client, server) = Create("el-key", HttpStatusCode.OK, body);

        var voices = await client.ListVoicesAsync(default);

        Assert.Equal(["An", "Trang"], voices.Select(v => v.Name));
        Assert.Equal("Trang (female, northern)", voices[1].Label);
        Assert.Equal("http://fake/v1/voices", server.Requests[0].Request.RequestUri!.ToString());
    }

    [Theory]
    [InlineData(HttpStatusCode.Unauthorized, """{"detail":{"status":"invalid_api_key","message":"x"}}""", "không đúng")]
    [InlineData(HttpStatusCode.Unauthorized, """{"detail":{"status":"quota_exceeded","message":"x"}}""", "hết credit")]
    [InlineData(HttpStatusCode.NotFound, """{"detail":{"status":"voice_not_found"}}""", "Không tìm thấy giọng")]
    [InlineData(HttpStatusCode.TooManyRequests, "", "giới hạn")]
    [InlineData(HttpStatusCode.BadRequest, """{"detail":{"status":"x","message":"Text too long"}}""", "Text too long")]
    public void Failure_ExplainsInVietnamese(HttpStatusCode status, string body, string expected) =>
        Assert.Contains(expected, ElevenLabsClient.Failure(status, body).Message);

    [Fact]
    public async Task Router_SendsVoicesToTheRightEngine()
    {
        var (client, server) = Create("el-key", HttpStatusCode.OK, [1, 0]);
        using var vieNeu = new VieNeuTtsService(new AppPaths(_root));
        var router = new TtsRouter(vieNeu, client);

        await router.SynthesizeAsync("a", ElevenLabsVoices.Encode("", "v"), default);
        Assert.Single(server.Requests);
        // Giọng VieNeu không qua ElevenLabs (máy có cài VieNeu thì đọc được, chưa cài thì báo lỗi).
        try { await router.SynthesizeAsync("a", "Hải Đăng", default); }
        catch (Exception ex) when (ex is UserException or InvalidOperationException or IOException) { }
        Assert.Single(server.Requests);
    }

    [Fact]
    public void RenderConfig_TtsVoice()
    {
        var config = new RenderConfig { Voice = "Trúc Ly", ElevenLabsVoiceId = "abc" };
        Assert.Equal("Trúc Ly", config.TtsVoice());
        config.UseElevenLabs = true;
        Assert.Equal("elevenlabs:eleven_v4/abc", config.TtsVoice());
        Assert.True(ElevenLabsVoices.TryDecode(config.TtsVoice(), out var model, out var id));
        Assert.Equal(("eleven_v4", "abc"), (model, id));
        config.ElevenLabsVoiceId = "";
        Assert.Throws<UserException>(config.TtsVoice);
        Assert.False(ElevenLabsVoices.TryDecode("Hải Đăng", out _, out _));
    }
}
