using Bunit;
using Bunit.TestDoubles;

using NSubstitute;

using Ruvarr.Components.Layout;
using Ruvarr.Settings;

using Shouldly;

namespace Ruvarr.UnitTests.Components.Layout;

public sealed class MainLayoutTests : BunitContext
{
    public MainLayoutTests()
    {
        JSInterop.Mode = JSRuntimeMode.Loose;
        ComponentFactories.AddStub<ToastHost>();
    }

    [Fact]
    public void RendersNavDrawer()
    {
        // Arrange
        RegisterSettingsStore();

        // Act
        IRenderedComponent<MainLayout> cut = Render<MainLayout>();

        // Assert
        cut.FindComponent<NavDrawer>().ShouldNotBeNull();
    }

    [Fact]
    public void RendersToastHost()
    {
        // Arrange
        RegisterSettingsStore();

        // Act
        IRenderedComponent<MainLayout> cut = Render<MainLayout>();

        // Assert
        cut.FindComponents<Stub<ToastHost>>().Count.ShouldBe(1);
    }

    private void RegisterSettingsStore()
    {
        ISettingsStore settingsStore = Substitute.For<ISettingsStore>();
        settingsStore.Current.Returns(new RuvarrSettings(
            SonarrBaseAddress: "http://localhost",
            SonarrApiKey: "key",
            TvdbApiKey: "key",
            TmdbApiKey: "key"));
        Services.AddSingleton(settingsStore);
    }
}
