using Ruvarr.Components;

using Shouldly;

namespace Ruvarr.UnitTests.Components;

public sealed class AppThemeTests
{
    [Theory]
    [InlineData("light", "light")]
    [InlineData("dark", "dark")]
    [InlineData("system", "system")]
    [InlineData(null, "system")]
    [InlineData("<script>", "system")]
    public void ParseTheme_Maps_Cookie_To_Attribute_Value(string? cookie, string expected) =>
        App.ParseTheme(cookie).ShouldBe(expected);
}
