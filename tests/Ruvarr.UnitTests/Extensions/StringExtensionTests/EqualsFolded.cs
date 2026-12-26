using Ruvarr.Extensions;

using Shouldly;

namespace Ruvarr.UnitTests.Extensions.StringExtensionTests;

public sealed class EqualsFolded
{
    [Theory]
    [InlineData("Dúmbó", "Dumbo")]
    [InlineData("L’immensitá", "L'immensità")]
    [InlineData("The Devil Wears Prada", "Devil Wears Prada")]
    [InlineData("A Star Is Born", "star is born")]
    [InlineData("An Education", "Education")]
    public void ReturnsTrue_ForTitlesDifferingInAccentsPunctuationOrLeadingArticle(string a, string b) =>
        a.EqualsFolded(b).ShouldBeTrue();

    [Theory]
    [InlineData("Dumbo", "Dumbo 2")]
    [InlineData("Theory", "ory")]
    public void ReturnsFalse_ForDifferentTitles(string a, string b) => a.EqualsFolded(b).ShouldBeFalse();

    [Fact]
    public void EqualsSanitized_StillDistinguishesAccents() => "Dúmbó".EqualsSanitized("Dumbo").ShouldBeFalse();
}
