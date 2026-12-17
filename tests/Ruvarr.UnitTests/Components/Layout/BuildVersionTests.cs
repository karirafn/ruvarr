using Bunit;

using Ruvarr.Components.Layout;

using Shouldly;

namespace Ruvarr.UnitTests.Components.Layout;

public sealed class BuildVersionTests : BunitContext
{
    private const string FullSha = "be53f03141645ac1bc2e9546ab6bb7aad3ba89d7";

    [Fact]
    public void Parse_Returns_Sha_For_40_Hex() =>
        BuildVersion.Parse("1.0.0+" + FullSha).ShouldBe(FullSha);

    [Fact]
    public void Parse_Returns_Sha_For_7_Hex() =>
        BuildVersion.Parse("1.0.0+a1b2c3d").ShouldBe("a1b2c3d");

    [Fact]
    public void Parse_Returns_Null_Without_Plus() =>
        BuildVersion.Parse("1.0.0").ShouldBeNull();

    [Fact]
    public void Parse_Returns_Null_For_Null() =>
        BuildVersion.Parse(null).ShouldBeNull();

    [Fact]
    public void Parse_Returns_Null_For_Too_Short_Suffix() =>
        BuildVersion.Parse("1.0.0+abc").ShouldBeNull();

    [Fact]
    public void Parse_Returns_Null_For_Non_Hex_Suffix() =>
        BuildVersion.Parse("1.0.0+foo").ShouldBeNull();

    [Fact]
    public void Parse_Lowercases_Uppercase_Hex() =>
        BuildVersion.Parse("1.0.0+A1B2C3D").ShouldBe("a1b2c3d");

    [Fact]
    public void Renders_Link_To_Full_Sha_Showing_First_7()
    {
        IRenderedComponent<BuildVersion> cut = Render<BuildVersion>(p => p.Add(c => c.InformationalVersion, "1.0.0+" + FullSha));

        AngleSharp.Dom.IElement link = cut.Find("a.build-version");
        link.TextContent.ShouldBe(FullSha[..7]);
        link.GetAttribute("href").ShouldBe("https://github.com/karirafn/ruvarr/commit/" + FullSha);
        link.GetAttribute("target").ShouldBe("_blank");
        link.GetAttribute("rel").ShouldBe("noopener noreferrer");
        link.GetAttribute("title").ShouldBe($"Build {FullSha}, view commit on GitHub");
        link.GetAttribute("aria-label").ShouldBe($"Build {FullSha}, view commit on GitHub");
    }

    [Fact]
    public void Renders_Link_For_7_Hex()
    {
        IRenderedComponent<BuildVersion> cut = Render<BuildVersion>(p => p.Add(c => c.InformationalVersion, "1.0.0+a1b2c3d"));

        AngleSharp.Dom.IElement link = cut.Find("a.build-version");
        link.TextContent.ShouldBe("a1b2c3d");
        link.GetAttribute("href").ShouldBe("https://github.com/karirafn/ruvarr/commit/a1b2c3d");
    }

    [Fact]
    public void Renders_Lowercased_Sha_For_Uppercase_Hex()
    {
        IRenderedComponent<BuildVersion> cut = Render<BuildVersion>(p => p.Add(c => c.InformationalVersion, "1.0.0+A1B2C3D"));

        cut.Find("a.build-version").GetAttribute("href").ShouldBe("https://github.com/karirafn/ruvarr/commit/a1b2c3d");
    }

    [Theory]
    [InlineData("1.0.0")]
    [InlineData("1.0.0+abc")]
    [InlineData("1.0.0+foo")]
    public void Renders_Dev_Plain_Text(string version)
    {
        IRenderedComponent<BuildVersion> cut = Render<BuildVersion>(p => p.Add(c => c.InformationalVersion, version));

        cut.FindAll("a").ShouldBeEmpty();
        cut.Find("span.build-version").TextContent.ShouldBe("dev");
    }
}
