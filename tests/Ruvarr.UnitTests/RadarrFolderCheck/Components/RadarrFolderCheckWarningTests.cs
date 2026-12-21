using AngleSharp.Dom;

using Bunit;

using Ruvarr.RadarrFolderCheck;
using Ruvarr.RadarrFolderCheck.Components;

using Shouldly;

namespace Ruvarr.UnitTests.RadarrFolderCheck.Components;

public sealed class RadarrFolderCheckWarningTests : BunitContext
{
    private const string Folder = "/data/torrents/movies";
    private static readonly DateTimeOffset CheckedAt = new(2026, 12, 21, 12, 0, 0, TimeSpan.Zero);

    private IRenderedComponent<RadarrFolderCheckWarning> RenderWith(RadarrFolderCheckResult? check) =>
        Render<RadarrFolderCheckWarning>(p => p.Add(x => x.Check, check));

    [Fact]
    public void AlwaysRendersPoliteLiveRegion()
    {
        // Act
        IRenderedComponent<RadarrFolderCheckWarning> cut = RenderWith(null);

        // Assert
        IElement region = cut.Find(".folder-check-warning");
        region.GetAttribute("role").ShouldBe("status");
        region.GetAttribute("aria-atomic").ShouldBe("true");
        region.TextContent.Trim().ShouldBeEmpty();
    }

    [Theory]
    [InlineData(RadarrFolderCheckStatus.Passing)]
    [InlineData(RadarrFolderCheckStatus.Unknown)]
    public void RendersNoWarning_UnlessFailing(RadarrFolderCheckStatus status)
    {
        // Act
        IRenderedComponent<RadarrFolderCheckWarning> cut = RenderWith(new(status, Folder, CheckedAt));

        // Assert
        cut.Find(".folder-check-warning").TextContent.Trim().ShouldBeEmpty();
    }

    [Fact]
    public void RendersCautionStripNamingTheProbedFolder_WhenFailing()
    {
        // Act
        IRenderedComponent<RadarrFolderCheckWarning> cut = RenderWith(new(RadarrFolderCheckStatus.Failing, Folder, CheckedAt));

        // Assert
        IElement strip = cut.Find(".folder-check-warning .caution-strip.folder-check-warning__strip");
        strip.QuerySelector(".folder-check-warning__headline")!.TextContent.ShouldBe("Warning: Radarr can't see the movie folder");
        strip.QuerySelector(".folder-check-warning__headline .visually-hidden")!.TextContent.ShouldBe("Warning: ");
        strip.QuerySelector("code.folder-check-warning__path")!.TextContent.ShouldBe(Folder);
        strip.QuerySelector(".folder-check-warning__body")!.TextContent
            .ShouldBe($"Radarr's import scan of {Folder} didn't list Ruvarr's check file. The two containers probably mount the share at different paths.");
        strip.TextContent.ShouldContain("Downloads that failed for this reason retry automatically once the check passes.");
        strip.QuerySelector("time")!.GetAttribute("datetime").ShouldBe(CheckedAt.ToString("o", System.Globalization.CultureInfo.InvariantCulture));
        strip.QuerySelector(".folder-check-warning__meta")!.TextContent.ShouldContain("rechecked every 10 minutes");
    }
}
