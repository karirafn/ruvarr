using Bunit;

using Microsoft.AspNetCore.Components;

using Ruvarr.Components.Layout;

using Shouldly;

namespace Ruvarr.UnitTests.Components.Layout;

public sealed class NavMenuTests : BunitContext
{
    public NavMenuTests() => JSInterop.Mode = JSRuntimeMode.Loose;

    [Fact]
    public void ActiveLinkExposesAriaCurrentPage()
    {
        // Arrange
        Services.GetRequiredService<NavigationManager>().NavigateTo("/programs");

        // Act
        IRenderedComponent<NavMenu> cut = Render<NavMenu>();

        // Assert
        cut.Find("a.nav-link[href='/programs']").GetAttribute("aria-current").ShouldBe("page");
        cut.Find("a.nav-link[href='/']").HasAttribute("aria-current").ShouldBeFalse();
    }

    [Fact]
    public void BrandWordmarkLinksToDashboard()
    {
        // Act
        IRenderedComponent<NavMenu> cut = Render<NavMenu>();

        // Assert
        cut.Find("a.nav__brand").GetAttribute("href").ShouldBe("/");
    }
}
