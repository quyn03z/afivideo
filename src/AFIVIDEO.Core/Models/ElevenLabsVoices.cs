using AFIVIDEO.Core.Interfaces;

namespace AFIVIDEO.Core.Models;

/// <summary>Một giọng trong tài khoản ElevenLabs (giọng có sẵn, giọng đã thêm từ Voice Library, giọng nhân bản).</summary>
public sealed record ElevenLabsVoice(string Id, string Name, string Description)
{
    public string Label => Description.Length > 0 ? $"{Name} ({Description})" : Name;
}

/// <summary>Mã hóa lựa chọn giọng ElevenLabs thành tên giọng chung "elevenlabs:model/voiceId".</summary>
public static class ElevenLabsVoices
{
    public const string Prefix = "elevenlabs:";

    /// <summary>v4: thế hệ mới nhất, chất lượng cao nhất; chỉ gọi được qua Text to Dialogue API.</summary>
    public const string ModelV4 = "eleven_v4";

    /// <summary>v3: thế hệ trước, tự nhiên, biểu cảm.</summary>
    public const string ModelV3 = "eleven_v3";

    /// <summary>Flash v2.5: nhanh, rẻ một nửa (0,5 credit mỗi ký tự).</summary>
    public const string ModelFlash = "eleven_flash_v2_5";

    public const string DefaultModel = ModelV4;

    /// <summary>Model chỉ có ở Text to Dialogue API (ElevenLabs chưa mở cho API đọc thường).</summary>
    /// <summary>v3 và v4 hiểu thẻ cảm xúc như [excited], [laughs]; model khác sẽ đọc thành chữ nên phải bỏ đi.</summary>
    public static bool SupportsAudioTags(string model) =>
        model.StartsWith("eleven_v3", StringComparison.Ordinal) || model.StartsWith("eleven_v4", StringComparison.Ordinal);

    public static bool UsesDialogueApi(string model) => model.StartsWith("eleven_v4", StringComparison.Ordinal);

    public static string Encode(string model, string voiceId)
    {
        if (string.IsNullOrWhiteSpace(voiceId))
            throw new UserException("Chưa chọn giọng ElevenLabs. Vào bước 4, mục 🎧 Nêm Giọng để chọn giọng.");
        return $"{Prefix}{(string.IsNullOrWhiteSpace(model) ? DefaultModel : model.Trim())}/{voiceId.Trim()}";
    }

    public static bool TryDecode(string voice, out string model, out string voiceId)
    {
        model = voiceId = "";
        if (!voice.StartsWith(Prefix, StringComparison.Ordinal))
            return false;
        var rest = voice[Prefix.Length..];
        var slash = rest.IndexOf('/');
        if (slash <= 0 || slash == rest.Length - 1)
            return false;
        model = rest[..slash];
        voiceId = rest[(slash + 1)..];
        return true;
    }
}
