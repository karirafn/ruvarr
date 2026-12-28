using AngleSharp.Dom;

using Bunit;

using Ruvarr.Components;
using Ruvarr.Contracts;

using Shouldly;

namespace Ruvarr.UnitTests.Components;

public sealed class LibraryStatusBadgeTests : BunitContext
{
    private IRenderedComponent<LibraryStatusBadge> RenderBadge(LibraryStatusView? status) =>
        Render<LibraryStatusBadge>(parameters => parameters.Add(p => p.Status, status));

    [Theory]
    [InlineData(LibraryStatus.InLibraryViaRuvarr, "In library · via Ruvarr")]
    [InlineData(LibraryStatus.InLibrary, "In library")]
    [InlineData(LibraryStatus.Missing, "Missing")]
    [InlineData(LibraryStatus.Pending, "Pending")]
    [InlineData(LibraryStatus.Importing, "Importing")]
    [InlineData(LibraryStatus.Exhausted, "Failed")]
    [InlineData(LibraryStatus.Downloading, "Downloading")]
    public void TheIconCarriesTheWordsAsTitleAndAriaLabel(LibraryStatus status, string words)
    {
        // Act
        IRenderedComponent<LibraryStatusBadge> cut = RenderBadge(new LibraryStatusView(status));

        // Assert
        cut.Find(".library-status").GetAttribute("title").ShouldBe(words);
        IElement icon = cut.Find(".library-status svg");
        icon.GetAttribute("role").ShouldBe("img");
        icon.GetAttribute("aria-label").ShouldBe(words);
    }

    [Fact]
    public void TheWordsAlsoShowBesideTheIcon_HiddenFromAssistiveTechnologyThatReadsTheIcon()
    {
        // Act
        IRenderedComponent<LibraryStatusBadge> cut = RenderBadge(new LibraryStatusView(LibraryStatus.Missing));

        // Assert
        IElement text = cut.Find(".library-status__text");
        text.TextContent.ShouldBe("Missing");
        text.GetAttribute("aria-hidden").ShouldBe("true");
    }

    [Fact]
    public void ColoursTheStatusWithItsToken()
    {
        // Act
        IRenderedComponent<LibraryStatusBadge> cut = RenderBadge(new LibraryStatusView(LibraryStatus.Missing));

        // Assert
        cut.Find(".library-status").GetAttribute("style").ShouldBe("color: var(--color-status-waiting)");
    }

    [Theory]
    [InlineData(LibraryStatus.InLibraryViaRuvarr, "8 12 12 16 16 12")]
    [InlineData(LibraryStatus.InLibrary, "22 4 12 14.01 9 11.01")]
    [InlineData(LibraryStatus.Pending, "12 6 12 12 16 14")]
    public void DrawsTheIconOfTheStatus(LibraryStatus status, string polyline)
    {
        // Act
        IRenderedComponent<LibraryStatusBadge> cut = RenderBadge(new LibraryStatusView(status));

        // Assert
        cut.Find(".library-status svg polyline").GetAttribute("points").ShouldBe(polyline);
    }

    [Fact]
    public void NotTrackedShowsADash_WithTheWordsReadOut()
    {
        // Act
        IRenderedComponent<LibraryStatusBadge> cut = RenderBadge(new LibraryStatusView(LibraryStatus.NotTracked));

        // Assert
        cut.FindAll(".library-status svg").ShouldBeEmpty();
        IElement dash = cut.Find(".library-status__dash");
        dash.TextContent.ShouldBe("—");
        dash.GetAttribute("aria-hidden").ShouldBe("true");
        IElement text = cut.Find(".library-status__text");
        text.TextContent.ShouldBe("Not tracked");
        text.GetAttribute("aria-hidden").ShouldBeNull();
        cut.Find(".library-status").GetAttribute("title").ShouldBe("Not tracked");
    }

    [Theory]
    [InlineData(42, "42")]
    [InlineData(null, "25")]
    public void TheProgressRingArcFollowsThePercent_OrAFixedArcWhenUnknown(int? percent, string arc)
    {
        // Act
        IRenderedComponent<LibraryStatusBadge> cut = RenderBadge(new LibraryStatusView(
            LibraryStatus.Downloading, Progress: percent is { } value ? new PercentDownloaded(value) : null));

        // Assert
        cut.Find(".library-status__ring-arc").GetAttribute("stroke-dasharray").ShouldBe($"{arc} 100");
    }

    [Fact]
    public void TheProgressRingIsFull_WhileFinishingUp()
    {
        // Act
        IRenderedComponent<LibraryStatusBadge> cut = RenderBadge(new LibraryStatusView(LibraryStatus.Downloading, Progress: new FinishingUp()));

        // Assert
        cut.Find(".library-status__ring-arc").GetAttribute("stroke-dasharray").ShouldBe("100 100");
    }

    [Fact]
    public void RendersNothingWithoutAStatus() => RenderBadge(null).Markup.Trim().ShouldBeEmpty();
}
