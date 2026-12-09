using AFIVIDEO.Core.Editing;
using AFIVIDEO.Core.Models;
using AFIVIDEO.Core.Publishing;

namespace AFIVIDEO.Core.Tests;

/// <summary>Thẻ cảm xúc kiểu ElevenLabs ([excited]...) không được hiện ở phụ đề hay caption.</summary>
public sealed class AudioTagTests
{
    private const string Script = """
        [excited] Ê ê ê, mấy ní hay đi đá bóng phủi mà chưa biết tới cái chai này là DỞ RỒI nha! [giggles]

        [curious] Đang chạy bứt tốc ngon trớn tự nhiên bắp chân nó căng cứng lại... [sighs] ngồi ôm chân nhăn nhó nhìn đồng đội đá tiếp mà thấy BẤT LỰC thiệt luôn á! [frustrated]

        [playful] Xịt xong khô ráo liền, bay hơi cái vèo, không hề nhờn rít hay ướt tất giày chút nào nha các dợ! [laughs softly] Nhớ tránh vùng mắt với chỗ da trầy hở ra là chuẩn bài.
        """;

    [Theory]
    [InlineData("[excited] Ê ê ê, mua đi! [giggles]", "Ê ê ê, mua đi!")]
    [InlineData("căng cứng lại... [sighs] ngồi ôm chân", "căng cứng lại... ngồi ôm chân")]
    [InlineData("deal hời [laughs softly] , lụm liền", "deal hời, lụm liền")]
    [InlineData("Giá chỉ [89K] thôi", "Giá chỉ [89K] thôi")] // Có số: không phải thẻ cảm xúc.
    [InlineData("Không có thẻ", "Không có thẻ")]
    public void StripTags_RemovesEmotionTags(string input, string expected) =>
        Assert.Equal(expected, ScriptText.StripTags(input));

    [Fact]
    public void Sentences_KeepTagsForVoice_ButNoSentenceIsOnlyATag()
    {
        var sentences = ScriptText.Sentences(Script);

        Assert.All(sentences, s => Assert.Contains(s, c => char.IsLetter(c) && !ScriptText.StripTags(s).StartsWith('[')));
        Assert.All(sentences, s => Assert.NotEmpty(ScriptText.StripTags(s)));
        Assert.Equal("[excited] Ê ê ê, mấy ní hay đi đá bóng phủi mà chưa biết tới cái chai này là DỞ RỒI nha! [giggles]", sentences[0]);
        Assert.DoesNotContain(sentences.Select(ScriptText.StripTags), s => s.Contains('['));
    }

    [Fact]
    public void LeadingTagOnItsOwnLine_JoinsFirstSentence()
    {
        var sentences = ScriptText.Sentences("[excited]\nXin chào cả nhà mình nha!");
        Assert.Equal(["[excited] Xin chào cả nhà mình nha!"], sentences);
    }

    [Fact]
    public void CountWords_IgnoresTags() =>
        Assert.Equal(3, ScriptText.CountWords("[excited] Mua ngay nào [laughs softly]"));

    [Fact]
    public void Caption_HasNoTags() =>
        Assert.DoesNotContain("[", CaptionBuilder.Build("Xịt lạnh", Script));

    [Theory]
    [InlineData(false, ElevenLabsVoices.ModelV4, false)]
    [InlineData(true, ElevenLabsVoices.ModelV4, true)]
    [InlineData(true, ElevenLabsVoices.ModelV3, true)]
    [InlineData(true, ElevenLabsVoices.ModelFlash, false)]
    public void OnlyV3AndV4ReadTags(bool useElevenLabs, string model, bool expected) =>
        Assert.Equal(expected, new RenderConfig { UseElevenLabs = useElevenLabs, ElevenLabsModel = model }.VoiceReadsAudioTags());
}
