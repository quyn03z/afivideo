using AFIVIDEO.Core.Publishing;

namespace AFIVIDEO.Core.Tests;

public class ProductAnchorTests
{
    [Theory]
    [InlineData("Nồi chiên 5L", "Nồi chiên 5L")]
    [InlineData("  Nồi   chiên  ", "Nồi chiên")]
    [InlineData("Áo Thun Unisex Premium Cotton 100% Form Rộng", "Áo Thun Unisex Premium Cotton")]
    [InlineData("Dung dịch phục hồi làm mới và bảo vệ nhựa nhám", "Dung dịch phục hồi làm mới và")]
    [InlineData("Dungdichphuchoilammoivabaovenhuanham", "Dungdichphuchoilammoivabaoven")]
    public void Shorten_CutsAtWordBoundary_Within29(string input, string expected)
    {
        var result = ProductAnchor.Shorten(input);
        Assert.Equal(expected, result);
        Assert.True(result.Length <= ProductAnchor.Max);
    }

    [Fact]
    public void For_PrefersUserTitle_ThenProductTitle()
    {
        Assert.Equal("Phục hồi nhựa nhám", ProductAnchor.For("Phục hồi nhựa nhám", "Dung dịch phục hồi làm mới"));
        Assert.Equal("Dung dịch phục hồi làm mới", ProductAnchor.For("  ", "Dung dịch phục hồi làm mới"));
        Assert.Equal("", ProductAnchor.For(null, null));
    }
}
