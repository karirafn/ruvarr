using Bunit;

using Ruvarr.Components.Layout;

using Shouldly;

namespace Ruvarr.UnitTests.Components.Layout;

public sealed class ThemeSwitchTests : BunitContext
{
    public ThemeSwitchTests() => JSInterop.Mode = JSRuntimeMode.Loose;

    [Fact]
    public void Renders_Three_Buttons_With_System_Pressed_By_Default()
    {
        IRenderedComponent<ThemeSwitch> cut = Render<ThemeSwitch>();

        cut.FindAll("button").Select(b => b.GetAttribute("aria-pressed")).ShouldBe(["true", "false", "false"]);
        cut.FindAll("button").Select(b => b.GetAttribute("aria-label")).ShouldBe(["Match system", "Light", "Dark"]);
    }

    [Fact]
    public void Clicking_Dark_Calls_SetTheme_And_Presses_Dark()
    {
        IRenderedComponent<ThemeSwitch> cut = Render<ThemeSwitch>();

        cut.Find("button[aria-label='Dark']").Click();

        JSInterop.Invocations["setTheme"].Single().Arguments.ShouldBe(["dark"]);
        cut.Find("button[aria-label='Dark']").GetAttribute("aria-pressed").ShouldBe("true");
        cut.Find("button[aria-label='Match system']").GetAttribute("aria-pressed").ShouldBe("false");
    }

    [Fact]
    public void Reflects_Theme_Already_Applied_To_Html_On_First_Render()
    {
        JSInterop.Setup<string?>("getTheme").SetResult("light");

        IRenderedComponent<ThemeSwitch> cut = Render<ThemeSwitch>();

        cut.WaitForAssertion(() => cut.Find("button[aria-label='Light']").GetAttribute("aria-pressed").ShouldBe("true"));
    }
}
