using Bunit;

using Microsoft.AspNetCore.Components.Web;

using NSubstitute;

using Ruvarr.Abstractions;
using Ruvarr.Settings;
using Ruvarr.Settings.Components;
using Ruvarr.Settings.Queries.TestRadarrConnection;
using Ruvarr.Settings.Queries.TestSonarrConnection;

using Shouldly;

namespace Ruvarr.UnitTests.Settings.Components;

public sealed class ApiConnectionsSectionTests : BunitContext
{
    private readonly IRequestHandler<TestRadarrConnectionQuery> _testRadarr = Substitute.For<IRequestHandler<TestRadarrConnectionQuery>>();

    public ApiConnectionsSectionTests()
    {
        Services.AddSingleton(Substitute.For<IRequestHandler<TestSonarrConnectionQuery>>());
        Services.AddSingleton(_testRadarr);
    }

    [Fact]
    public void RendersOptionalRadarrSectionBetweenSonarrAndTvdb()
    {
        // Act
        IRenderedComponent<ApiConnectionsSection> cut = RenderSection("http://radarr.local:7878/", "****");

        // Assert
        cut.FindAll("h2.settings-section-title").Select(h => h.TextContent.Trim()).ShouldBe(
            ["Sonarr", "Radarr · optional — needed to download movies", "TVDB", "TMDB"]);
        cut.Find("#radarr-base-url").GetAttribute("type").ShouldBe("url");
        cut.Find("#radarr-base-url").GetAttribute("value").ShouldBe("http://radarr.local:7878/");
        cut.Find("#radarr-api-key").GetAttribute("type").ShouldBe("password");
        cut.Find("#radarr-api-key").GetAttribute("value").ShouldBe("****");
        cut.Find("label[for='radarr-api-key']").TextContent.ShouldBe("Radarr API Key");
    }

    [Fact]
    public async Task ShowsConnectionSuccessfulWhenRadarrTestSucceeds()
    {
        // Arrange
        _testRadarr.Handle(Arg.Any<TestRadarrConnectionQuery>(), Arg.Any<CancellationToken>()).Returns(RuvarrResult.Success);
        IRenderedComponent<ApiConnectionsSection> cut = RenderSection("http://radarr.local:7878/", "radarr-key");

        // Act
        await cut.Find("#radarr-test-connection").ClickAsync(new MouseEventArgs());

        // Assert
        cut.Find("#radarr-test-result").TextContent.ShouldBe("Connection successful");
        cut.Find("#radarr-test-result").GetAttribute("role").ShouldBe("status");
        await _testRadarr.Received(1).Handle(
            new TestRadarrConnectionQuery("http://radarr.local:7878/", "radarr-key", UseStoredApiKey: false),
            Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task ShowsFailureDescriptionAsAlertWhenRadarrTestFails()
    {
        // Arrange
        _testRadarr.Handle(Arg.Any<TestRadarrConnectionQuery>(), Arg.Any<CancellationToken>())
            .Returns(RuvarrResult.Failure(new RuvarrError(SettingsErrors.RadarrConnectionFailedCode, "Radarr responded with status code 401.")));
        IRenderedComponent<ApiConnectionsSection> cut = RenderSection("http://radarr.local:7878/", "bad-key");

        // Act
        await cut.Find("#radarr-test-connection").ClickAsync(new MouseEventArgs());

        // Assert
        cut.Find("#radarr-test-result").TextContent.ShouldBe("Radarr responded with status code 401.");
        cut.Find("#radarr-test-result").GetAttribute("role").ShouldBe("alert");
    }

    [Fact]
    public async Task TestsWithStoredRadarrKeyWhenKeyIsMasked()
    {
        // Arrange
        _testRadarr.Handle(Arg.Any<TestRadarrConnectionQuery>(), Arg.Any<CancellationToken>()).Returns(RuvarrResult.Success);
        IRenderedComponent<ApiConnectionsSection> cut = RenderSection("http://radarr.local:7878/", "****");

        // Act
        await cut.Find("#radarr-test-connection").ClickAsync(new MouseEventArgs());

        // Assert
        await _testRadarr.Received(1).Handle(
            Arg.Is<TestRadarrConnectionQuery>(q => q.UseStoredApiKey),
            Arg.Any<CancellationToken>());
    }

    [Fact]
    public void ShowsRadarrBaseAddressFieldError()
    {
        // Act
        IRenderedComponent<ApiConnectionsSection> cut = RenderSection(
            "radarr",
            "",
            new Dictionary<string, string> { [SettingsErrors.InvalidRadarrBaseAddressCode] = "Radarr base address must be a valid absolute URI." });

        // Assert
        cut.Find("#radarr-base-url-error").TextContent.ShouldBe("Radarr base address must be a valid absolute URI.");
    }

    private IRenderedComponent<ApiConnectionsSection> RenderSection(
        string radarrBaseAddress,
        string radarrApiKey,
        IReadOnlyDictionary<string, string>? fieldErrors = null) =>
        Render<ApiConnectionsSection>(parameters => parameters
            .Add(p => p.SonarrBaseAddress, "http://sonarr.local:8989/")
            .Add(p => p.SonarrApiKey, "****")
            .Add(p => p.RadarrBaseAddress, radarrBaseAddress)
            .Add(p => p.RadarrApiKey, radarrApiKey)
            .Add(p => p.TvdbApiKey, "")
            .Add(p => p.TmdbApiKey, "")
            .Add(p => p.FieldErrors, fieldErrors ?? new Dictionary<string, string>()));
}
