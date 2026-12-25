using Bunit;

using Ruvarr.Components.Layout;

using Shouldly;

namespace Ruvarr.UnitTests.Components.Layout;

public sealed class BuildVersionTests : BunitContext
{
    private const string FullSha = "be53f03141645ac1bc2e9546ab6bb7aad3ba89d7";

    [Fact]
    public void Parse_Returns_Version_And_Sha_For_40_Hex() =>
        BuildVersion.Parse("2026.12.24+" + FullSha).ShouldBe(new BuildVersion.Build("2026.12.24", FullSha));

    [Fact]
    public void Parse_Returns_Version_And_Sha_For_7_Hex() =>
        BuildVersion.Parse("2026.12.24+a1b2c3d").ShouldBe(new BuildVersion.Build("2026.12.24", "a1b2c3d"));

    [Fact]
    public void Parse_Returns_Whole_String_As_Version_Without_Plus() =>
        BuildVersion.Parse("0.0.0-dev").ShouldBe(new BuildVersion.Build("0.0.0-dev", null));

    [Fact]
    public void Parse_Returns_Null_For_Null() =>
        BuildVersion.Parse(null).ShouldBeNull();

    [Fact]
    public void Parse_Returns_Version_Without_Sha_For_Too_Short_Suffix() =>
        BuildVersion.Parse("2026.12.24+abc").ShouldBe(new BuildVersion.Build("2026.12.24", null));

    [Fact]
    public void Parse_Returns_Version_Without_Sha_For_Non_Hex_Suffix() =>
        BuildVersion.Parse("2026.12.24+foo").ShouldBe(new BuildVersion.Build("2026.12.24", null));

    [Fact]
    public void Parse_Returns_Version_Without_Sha_For_Suffix_Over_40_Hex() =>
        BuildVersion.Parse("2026.12.24+" + FullSha + "0").ShouldBe(new BuildVersion.Build("2026.12.24", null));

    [Fact]
    public void Parse_Lowercases_Uppercase_Hex() =>
        BuildVersion.Parse("2026.12.24+A1B2C3D").ShouldBe(new BuildVersion.Build("2026.12.24", "a1b2c3d"));

    [Fact]
    public void Parse_Keeps_Leading_Zeros_And_Counter_In_Version() =>
        BuildVersion.Parse("2026.01.05.2+a1b2c3d").ShouldBe(new BuildVersion.Build("2026.01.05.2", "a1b2c3d"));

    [Fact]
    public void Renders_Version_Linked_To_Full_Sha()
    {
        IRenderedComponent<BuildVersion> cut = Render<BuildVersion>(p => p.Add(c => c.InformationalVersion, "2026.12.24+" + FullSha));

        AngleSharp.Dom.IElement link = cut.Find("a.build-version");
        link.TextContent.ShouldBe("2026.12.24");
        link.GetAttribute("href").ShouldBe("https://github.com/karirafn/ruvarr/commit/" + FullSha);
        link.GetAttribute("target").ShouldBe("_blank");
        link.GetAttribute("rel").ShouldBe("noopener noreferrer");
        link.GetAttribute("title").ShouldBe($"Version 2026.12.24, commit {FullSha}, view on GitHub");
        link.GetAttribute("aria-label").ShouldBe($"Version 2026.12.24, commit {FullSha}, view on GitHub");
    }

    [Fact]
    public void Renders_Link_For_7_Hex()
    {
        IRenderedComponent<BuildVersion> cut = Render<BuildVersion>(p => p.Add(c => c.InformationalVersion, "0.0.0-dev+a1b2c3d"));

        AngleSharp.Dom.IElement link = cut.Find("a.build-version");
        link.TextContent.ShouldBe("0.0.0-dev");
        link.GetAttribute("href").ShouldBe("https://github.com/karirafn/ruvarr/commit/a1b2c3d");
    }

    [Fact]
    public void Renders_Lowercased_Sha_For_Uppercase_Hex()
    {
        IRenderedComponent<BuildVersion> cut = Render<BuildVersion>(p => p.Add(c => c.InformationalVersion, "2026.12.24+A1B2C3D"));

        cut.Find("a.build-version").GetAttribute("href").ShouldBe("https://github.com/karirafn/ruvarr/commit/a1b2c3d");
    }

    [Theory]
    [InlineData("0.0.0-dev", "0.0.0-dev")]
    [InlineData("2026.12.24+abc", "2026.12.24")]
    [InlineData("2026.12.24+foo", "2026.12.24")]
    public void Renders_Version_As_Plain_Text_Without_Valid_Sha(string informationalVersion, string expected)
    {
        IRenderedComponent<BuildVersion> cut = Render<BuildVersion>(p => p.Add(c => c.InformationalVersion, informationalVersion));

        cut.FindAll("a").ShouldBeEmpty();
        cut.Find("span.build-version").TextContent.ShouldBe(expected);
    }
}
