using System.Reflection;

using AngleSharp.Dom;

using Bunit;

using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;

using Ruvarr.Components.Layout;

using Shouldly;

namespace Ruvarr.UnitTests.Components.Layout;

public sealed class NavDrawerTests : BunitContext
{
    public NavDrawerTests() => JSInterop.Mode = JSRuntimeMode.Loose;

    private const string OpenClass = "nav-drawer--open";

    [Fact]
    public void DeclaresInteractiveServerRenderMode()
    {
        // Act
        RenderModeAttribute? attribute = typeof(NavDrawer).GetCustomAttribute<RenderModeAttribute>();

        // Assert
        attribute.ShouldNotBeNull();
        attribute.Mode.ShouldBeOfType<InteractiveServerRenderMode>();
    }

    [Fact]
    public void RendersMobileTopBarAndHamburgerButton()
    {
        // Act
        IRenderedComponent<NavDrawer> cut = Render<NavDrawer>();

        // Assert
        IElement topbar = cut.Find("header.mobile-topbar");
        topbar.QuerySelector(".mobile-topbar__title")!.TextContent.ShouldBe("Ruvarr");

        IElement button = topbar.QuerySelector("button.hamburger-button")!;
        button.ShouldNotBeNull();
        button.GetAttribute("aria-label").ShouldBe("Toggle navigation");
        button.GetAttribute("aria-controls").ShouldBe("main-nav");
    }

    [Fact]
    public void TopBarTitleLinksToDashboard()
    {
        // Act
        IRenderedComponent<NavDrawer> cut = Render<NavDrawer>();

        // Assert
        cut.Find("a.mobile-topbar__title").GetAttribute("href").ShouldBe("/");
    }

    [Fact]
    public void RendersMainNav()
    {
        // Act
        IRenderedComponent<NavDrawer> cut = Render<NavDrawer>();

        // Assert
        cut.Find(".nav-drawer nav#main-nav").ShouldNotBeNull();
    }

    [Fact]
    public void DrawerStartsClosed()
    {
        // Act
        IRenderedComponent<NavDrawer> cut = Render<NavDrawer>();

        // Assert
        cut.Find("div.nav-drawer").ClassList.ShouldNotContain(OpenClass);
    }

    [Fact]
    public void ClickingHamburgerOpensDrawer()
    {
        // Arrange
        IRenderedComponent<NavDrawer> cut = Render<NavDrawer>();

        // Act
        cut.Find("button.hamburger-button").Click();

        // Assert
        cut.Find("div.nav-drawer").ClassList.ShouldContain(OpenClass);
    }

    [Fact]
    public void ClickingHamburgerTwiceClosesDrawer()
    {
        // Arrange
        IRenderedComponent<NavDrawer> cut = Render<NavDrawer>();
        cut.Find("button.hamburger-button").Click();

        // Act
        cut.Find("button.hamburger-button").Click();

        // Assert
        cut.Find("div.nav-drawer").ClassList.ShouldNotContain(OpenClass);
    }

    [Fact]
    public void ClickingBackdropClosesDrawer()
    {
        // Arrange
        IRenderedComponent<NavDrawer> cut = Render<NavDrawer>();
        cut.Find("button.hamburger-button").Click();

        // Act
        cut.Find("button.nav-backdrop").Click();

        // Assert
        cut.Find("div.nav-drawer").ClassList.ShouldNotContain(OpenClass);
    }

    [Fact]
    public void NavigationClosesDrawer()
    {
        // Arrange
        IRenderedComponent<NavDrawer> cut = Render<NavDrawer>();
        cut.Find("button.hamburger-button").Click();
        cut.Find("div.nav-drawer").ClassList.ShouldContain(OpenClass);

        // Act
        Services.GetRequiredService<NavigationManager>().NavigateTo("/programs");

        // Assert
        cut.Find("div.nav-drawer").ClassList.ShouldNotContain(OpenClass);
    }

    [Fact]
    public void EscapeKeyClosesDrawer()
    {
        // Arrange
        IRenderedComponent<NavDrawer> cut = Render<NavDrawer>();
        cut.Find("button.hamburger-button").Click();
        cut.Find("div.nav-drawer").ClassList.ShouldContain(OpenClass);

        // Act
        cut.Find("div.nav-drawer").KeyDown(Key.Escape);

        // Assert
        cut.Find("div.nav-drawer").ClassList.ShouldNotContain(OpenClass);
    }

    [Fact]
    public void OtherKeysLeaveDrawerOpen()
    {
        // Arrange
        IRenderedComponent<NavDrawer> cut = Render<NavDrawer>();
        cut.Find("button.hamburger-button").Click();

        // Act
        cut.Find("div.nav-drawer").KeyDown(Key.Enter);

        // Assert
        cut.Find("div.nav-drawer").ClassList.ShouldContain(OpenClass);
    }

    [Fact]
    public void AriaExpandedReflectsDrawerState()
    {
        // Arrange
        IRenderedComponent<NavDrawer> cut = Render<NavDrawer>();

        // Assert — closed
        IElement button = cut.Find("button.hamburger-button");
        button.GetAttribute("aria-expanded").ShouldBe("false");

        // Act — open
        button.Click();

        // Assert — open
        button = cut.Find("button.hamburger-button");
        button.GetAttribute("aria-expanded").ShouldBe("true");
    }
}
