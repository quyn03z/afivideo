using System.Buffers.Binary;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using AFIVIDEO.Core.Interfaces;
using AFIVIDEO.Core.Models;
using AFIVIDEO.Infrastructure.Storage;

namespace AFIVIDEO.Infrastructure.Voice;

/// <summary>
/// Giọng đọc ElevenLabs qua REST API. Mỗi câu được lưu cache trên máy nên dựng lại video không tốn thêm credit.
/// Chỉ gửi đi chữ của kịch bản; video và ảnh không được gửi.
/// </summary>
public sealed class ElevenLabsClient(AppPaths paths, ISecretStore secrets, HttpClient? http = null) : IElevenLabs, ITtsService
{
    /// <summary>PCM 16-bit mono 24 kHz: có ở mọi gói (44,1 kHz cần gói Pro).</summary>
    internal const int SampleRate = 24000;

    private static readonly HttpClient Shared = new() { Timeout = TimeSpan.FromMinutes(2) };
    private readonly HttpClient _http = http ?? Shared;

    /// <summary>Chỉ dùng khi kiểm thử với máy chủ giả.</summary>
    internal string BaseUrl { get; init; } = "https://api.elevenlabs.io";

    public bool HasKey => secrets.Read() is not null;

    public void SaveKey(string? key) => secrets.Write(key);

    private string Key() => secrets.Read()
        ?? throw new UserException("Chưa nhập API key ElevenLabs. Vào ⚙ Cài đặt để nhập, hoặc bỏ chọn \"Dùng giọng ElevenLabs\" ở bước 4.");

    public async Task<IReadOnlyList<ElevenLabsVoice>> ListVoicesAsync(CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, BaseUrl + "/v1/voices");
        request.Headers.Add("xi-api-key", Key());
        var body = Encoding.UTF8.GetString(await SendAsync(request, ct).ConfigureAwait(false));
        try
        {
            var voices = JsonNode.Parse(body)?["voices"]?.AsArray() ?? [];
            return [.. voices
                .Select(v => new ElevenLabsVoice(
                    v?["voice_id"]?.GetValue<string>() ?? "",
                    v?["name"]?.GetValue<string>() ?? "",
                    Describe(v)))
                .Where(v => v.Id.Length > 0)
                .OrderBy(v => v.Name, StringComparer.CurrentCultureIgnoreCase)];
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException)
        {
            throw new UserException("ElevenLabs trả về dữ liệu không đúng định dạng. Hãy thử lại.", ex);
        }
    }

    private static string Describe(JsonNode? voice)
    {
        var labels = voice?["labels"] as JsonObject;
        var parts = new[] { "gender", "age", "accent", "language" }
            .Select(k => labels?[k] is JsonValue value && value.TryGetValue<string>(out var s) ? s : null)
            .Where(s => !string.IsNullOrWhiteSpace(s));
        return string.Join(", ", parts!);
    }

    public async Task<string> SynthesizeAsync(string text, string voice, CancellationToken ct)
    {
        if (!ElevenLabsVoices.TryDecode(voice, out var model, out var voiceId))
            throw new ArgumentException("Không phải giọng ElevenLabs: " + voice, nameof(voice));

        var dir = Path.Combine(paths.Cache, "voice");
        Directory.CreateDirectory(dir);
        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes($"elevenlabs|{model}|{voiceId}|{text}")))[..32];
        var file = Path.Combine(dir, "el-" + hash + ".wav");
        if (File.Exists(file))
            return file;

        // v4 chỉ có ở Text to Dialogue: gửi một lượt thoại duy nhất.
        var dialogue = ElevenLabsVoices.UsesDialogueApi(model);
        var url = dialogue
            ? $"{BaseUrl}/v1/text-to-dialogue?output_format=pcm_{SampleRate}"
            : $"{BaseUrl}/v1/text-to-speech/{Uri.EscapeDataString(voiceId)}?output_format=pcm_{SampleRate}";
        var body = dialogue
            ? new JsonObject { ["inputs"] = new JsonArray(new JsonObject { ["text"] = text, ["voice_id"] = voiceId }) }
            : new JsonObject { ["text"] = text };
        body["model_id"] = model;
        body["language_code"] = "vi"; // Model không hỗ trợ thì ElevenLabs bỏ qua.
        using var request = new HttpRequestMessage(HttpMethod.Post, url)
        {
            Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json"),
        };
        request.Headers.Add("xi-api-key", Key());
        var pcm = await SendAsync(request, ct).ConfigureAwait(false);
        if (pcm.Length < 2)
            throw new UserException("ElevenLabs không trả về âm thanh. Hãy thử lại.");

        var temp = Path.Combine(dir, Guid.NewGuid().ToString("N") + ".tmp.wav");
        try
        {
            await File.WriteAllBytesAsync(temp, Wav(pcm), ct).ConfigureAwait(false);
            File.Move(temp, file, overwrite: true);
        }
        finally { File.Delete(temp); }
        return file;
    }

    /// <summary>Thêm đầu WAV cho PCM 16-bit mono.</summary>
    internal static byte[] Wav(byte[] pcm)
    {
        var length = pcm.Length & ~1;
        var wav = new byte[44 + length];
        var s = wav.AsSpan();
        Encoding.ASCII.GetBytes("RIFF", s);
        BinaryPrimitives.WriteInt32LittleEndian(s[4..], 36 + length);
        Encoding.ASCII.GetBytes("WAVEfmt ", s[8..]);
        BinaryPrimitives.WriteInt32LittleEndian(s[16..], 16);
        BinaryPrimitives.WriteInt16LittleEndian(s[20..], 1); // PCM
        BinaryPrimitives.WriteInt16LittleEndian(s[22..], 1); // mono
        BinaryPrimitives.WriteInt32LittleEndian(s[24..], SampleRate);
        BinaryPrimitives.WriteInt32LittleEndian(s[28..], SampleRate * 2);
        BinaryPrimitives.WriteInt16LittleEndian(s[32..], 2);
        BinaryPrimitives.WriteInt16LittleEndian(s[34..], 16);
        Encoding.ASCII.GetBytes("data", s[36..]);
        BinaryPrimitives.WriteInt32LittleEndian(s[40..], length);
        pcm.AsSpan(0, length).CopyTo(s[44..]);
        return wav;
    }

    private async Task<byte[]> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        try
        {
            using var response = await _http.SendAsync(request, ct).ConfigureAwait(false);
            var bytes = await response.Content.ReadAsByteArrayAsync(ct).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
                throw Failure(response.StatusCode, Encoding.UTF8.GetString(bytes));
            return bytes;
        }
        catch (HttpRequestException ex) { throw new UserException("Không kết nối được tới ElevenLabs. Kiểm tra mạng.", ex); }
        catch (TaskCanceledException ex) when (!ct.IsCancellationRequested) { throw new UserException("ElevenLabs phản hồi quá lâu. Hãy thử lại.", ex); }
    }

    internal static UserException Failure(HttpStatusCode status, string body)
    {
        string reason = "", message = "";
        try
        {
            var detail = JsonNode.Parse(body)?["detail"];
            if (detail is JsonObject obj)
            {
                reason = obj["status"]?.GetValue<string>() ?? obj["code"]?.GetValue<string>() ?? "";
                message = obj["message"]?.GetValue<string>() ?? "";
            }
            else if (detail is JsonArray list)
                message = string.Join("; ", list.Select(d => d?["msg"]?.GetValue<string>()).Where(m => m is not null));
            else if (detail is JsonValue value && value.TryGetValue<string>(out var s))
                message = s;
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException) { }

        return (status, reason) switch
        {
            (_, "quota_exceeded") or (HttpStatusCode.PaymentRequired, _)
                => new UserException("Tài khoản ElevenLabs đã hết credit. Nạp thêm hoặc nâng gói tại elevenlabs.io, hoặc bỏ chọn giọng ElevenLabs."),
            (HttpStatusCode.Unauthorized, _) or (_, "invalid_api_key")
                => new UserException("API key ElevenLabs không đúng hoặc đã bị thu hồi. Vào ⚙ Cài đặt để nhập lại."),
            (_, "missing_permissions") or (HttpStatusCode.Forbidden, _)
                => new UserException("API key ElevenLabs chưa được cấp quyền (cần Text to Speech và Voices: Read). Sửa quyền key tại elevenlabs.io."),
            (HttpStatusCode.NotFound, _) or (_, "voice_not_found")
                => new UserException("Không tìm thấy giọng ElevenLabs đã chọn (có thể đã bị xóa khỏi tài khoản). Bấm ⟳ để tải lại danh sách giọng."),
            (HttpStatusCode.TooManyRequests, _)
                => new UserException("ElevenLabs đang giới hạn lượt gọi. Đợi một lát rồi thử lại."),
            ( >= HttpStatusCode.InternalServerError, _)
                => new UserException("Máy chủ ElevenLabs đang bận. Hãy thử lại sau."),
            _ => new UserException("ElevenLabs từ chối yêu cầu: " + (message.Length > 0 ? message : $"lỗi {(int)status}")),
        };
    }
}

/// <summary>Chuyển yêu cầu đọc tới ElevenLabs hoặc VieNeu theo tên giọng.</summary>
public sealed class TtsRouter(VieNeuTtsService vieNeu, ElevenLabsClient elevenLabs) : ITtsService
{
    public Task<string> SynthesizeAsync(string text, string voice, CancellationToken ct) =>
        voice.StartsWith(ElevenLabsVoices.Prefix, StringComparison.Ordinal)
            ? elevenLabs.SynthesizeAsync(text, voice, ct)
            : vieNeu.SynthesizeAsync(text, voice, ct);
}
