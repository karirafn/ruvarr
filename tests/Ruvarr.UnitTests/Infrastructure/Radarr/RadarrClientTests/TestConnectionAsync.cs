using System.Net;

using NSubstitute;

using Ruvarr.Abstractions;
using Ruvarr.Infrastructure.Radarr;
using Ruvarr.Settings;

using Shouldly;

namespace Ruvarr.UnitTests.Infrastructure.Radarr.RadarrClientTests;

public sealed class TestConnectionAsync
{
    private static readonly Uri RadarrAddress = new("http://radarr.local:7878/");

    [Fact]
    public async Task SendsGetSystemStatusToGivenAddressWithGivenKeyOverridingSavedSettings()
    {
        // Arrange
        using ScriptedHandler primary = new(_ => new HttpResponseMessage(HttpStatusCode.OK));
        await using ServiceProvider provider = BuildProvider(primary, new RuvarrSettings(RadarrBaseAddress: "http://saved-radarr:7878/", RadarrApiKey: "saved-key"));
        IRadarrClient sut = provider.GetRequiredService<IRadarrClient>();

        // Act
        RuvarrResult result = await sut.TestConnectionAsync(RadarrAddress, "typed-key", CancellationToken.None);

        // Assert
        result.IsSuccess.ShouldBeTrue();
        HttpRequestMessage request = primary.Requests.Single();
        request.Method.ShouldBe(HttpMethod.Get);
        request.RequestUri!.ToString().ShouldBe("http://radarr.local:7878/api/v3/system/status");
        request.Headers.GetValues("X-Api-Key").ShouldBe(["typed-key"]);
    }

    [Fact]
    public async Task ReturnsStatusCodeFailureWhenRadarrRespondsWithError()
    {
        // Arrange
        using ScriptedHandler primary = new(_ => new HttpResponseMessage(HttpStatusCode.Unauthorized));
        await using ServiceProvider provider = BuildProvider(primary, new RuvarrSettings());
        IRadarrClient sut = provider.GetRequiredService<IRadarrClient>();

        // Act
        RuvarrResult result = await sut.TestConnectionAsync(RadarrAddress, "bad-key", CancellationToken.None);

        // Assert
        result.IsFailure.ShouldBeTrue();
        result.Error.Code.ShouldBe(SettingsErrors.RadarrConnectionFailedCode);
        result.Error.Description.ShouldBe("Radarr responded with status code 401.");
    }

    [Fact]
    public async Task ReturnsConnectionFailureWhenRadarrIsUnreachable()
    {
        // Arrange
        using ScriptedHandler primary = new(_ => throw new HttpRequestException("Connection refused"));
        await using ServiceProvider provider = BuildProvider(primary, new RuvarrSettings());
        IRadarrClient sut = provider.GetRequiredService<IRadarrClient>();

        // Act
        RuvarrResult result = await sut.TestConnectionAsync(RadarrAddress, "key", CancellationToken.None);

        // Assert
        result.IsFailure.ShouldBeTrue();
        result.Error.Code.ShouldBe(SettingsErrors.RadarrConnectionFailedCode);
        result.Error.Description.ShouldBe("Could not connect to Radarr: Connection refused");
    }

    private static ServiceProvider BuildProvider(ScriptedHandler primary, RuvarrSettings settings)
    {
        ISettingsStore settingsStore = Substitute.For<ISettingsStore>();
        settingsStore.Current.Returns(settings);

        ServiceCollection services = new();
        services.AddLogging();
        services.AddMemoryCache();
        services.AddSingleton(settingsStore);
        services.AddRadarr();
        services.AddHttpClient<RadarrClient>().ConfigurePrimaryHttpMessageHandler(() => primary);
        return services.BuildServiceProvider();
    }

    private sealed class ScriptedHandler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        public List<HttpRequestMessage> Requests { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests.Add(request);
            return Task.FromResult(respond(request));
        }
    }
}