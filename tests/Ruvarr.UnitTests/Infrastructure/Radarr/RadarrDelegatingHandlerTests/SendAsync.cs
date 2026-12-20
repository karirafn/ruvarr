using System.Net;

using NSubstitute;

using Ruvarr.Infrastructure.Radarr;
using Ruvarr.Settings;

using Shouldly;

namespace Ruvarr.UnitTests.Infrastructure.Radarr.RadarrDelegatingHandlerTests;

public sealed class SendAsync : IDisposable
{
    private readonly string _settingsPath = Path.Combine(Path.GetTempPath(), $"{Guid.NewGuid()}-settings.json");

    [Fact]
    public async Task RewritesPlaceholderAddressToConfiguredRadarrAddressKeepingPathAndQuery()
    {
        // Arrange
        ISettingsStore settingsStore = Substitute.For<ISettingsStore>();
        settingsStore.Current.Returns(new RuvarrSettings(RadarrBaseAddress: "http://radarr:7878", RadarrApiKey: "key"));
        CapturingHandler inner = new();
        using HttpClient client = CreateClient(settingsStore, inner);

        // Act
        await client.GetAsync(new Uri("api/v3/movie?tmdbId=12", UriKind.Relative), CancellationToken.None);

        // Assert
        inner.Requests.Single().Uri.ToString().ShouldBe("http://radarr:7878/api/v3/movie?tmdbId=12");
    }

    [Fact]
    public async Task SendsConfiguredApiKeyInXApiKeyHeader()
    {
        // Arrange
        ISettingsStore settingsStore = Substitute.For<ISettingsStore>();
        settingsStore.Current.Returns(new RuvarrSettings(RadarrBaseAddress: "http://radarr:7878", RadarrApiKey: "radarr-secret"));
        CapturingHandler inner = new();
        using HttpClient client = CreateClient(settingsStore, inner);

        // Act
        await client.GetAsync(new Uri("api/v3/system/status", UriKind.Relative), CancellationToken.None);

        // Assert
        inner.Requests.Single().ApiKey.ShouldBe("radarr-secret");
    }

    [Fact]
    public async Task SendsNextRequestToNewHostWithNewKeyAfterSettingsAreSaved()
    {
        // Arrange
        using SettingsStore settingsStore = new(_settingsPath);
        await settingsStore.SaveAsync(settingsStore.Current with { RadarrBaseAddress = "http://old-radarr:7878/", RadarrApiKey = "old-key" }, CancellationToken.None);
        CapturingHandler inner = new();
        using HttpClient client = CreateClient(settingsStore, inner);
        await client.GetAsync(new Uri("api/v3/system/status", UriKind.Relative), CancellationToken.None);

        // Act
        await settingsStore.SaveAsync(settingsStore.Current with { RadarrBaseAddress = "http://new-radarr:7878/", RadarrApiKey = "new-key" }, CancellationToken.None);
        await client.GetAsync(new Uri("api/v3/system/status", UriKind.Relative), CancellationToken.None);

        // Assert
        RecordedRequest next = inner.Requests[1];
        next.Uri.ToString().ShouldBe("http://new-radarr:7878/api/v3/system/status");
        next.ApiKey.ShouldBe("new-key");
    }

    [Fact]
    public async Task LeavesExplicitlyAddressedRequestAndApiKeyUnchanged()
    {
        // Arrange
        ISettingsStore settingsStore = Substitute.For<ISettingsStore>();
        settingsStore.Current.Returns(new RuvarrSettings(RadarrBaseAddress: "http://saved-radarr:7878", RadarrApiKey: "saved-key"));
        CapturingHandler inner = new();
        using HttpClient client = CreateClient(settingsStore, inner);
        using HttpRequestMessage request = new(HttpMethod.Get, new Uri("http://typed-radarr:7878/api/v3/system/status"));
        request.Headers.Add("X-Api-Key", "typed-key");

        // Act
        await client.SendAsync(request, CancellationToken.None);

        // Assert
        RecordedRequest sent = inner.Requests.Single();
        sent.Uri.ToString().ShouldBe("http://typed-radarr:7878/api/v3/system/status");
        sent.ApiKey.ShouldBe("typed-key");
    }

    public void Dispose()
    {
        if (File.Exists(_settingsPath))
        {
            File.Delete(_settingsPath);
        }
    }

    [System.Diagnostics.CodeAnalysis.SuppressMessage("Reliability", "CA2000", Justification = "The HttpClient owns and disposes the handler chain")]
    private static HttpClient CreateClient(ISettingsStore settingsStore, CapturingHandler inner) =>
        new(new RadarrDelegatingHandler(settingsStore) { InnerHandler = inner })
        {
            BaseAddress = RadarrDelegatingHandler.PlaceholderBaseAddress,
        };

    private sealed record RecordedRequest(Uri Uri, string? ApiKey);

    private sealed class CapturingHandler : HttpMessageHandler
    {
        public List<RecordedRequest> Requests { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            string? apiKey = request.Headers.TryGetValues("X-Api-Key", out IEnumerable<string>? values) ? values.Single() : null;
            Requests.Add(new RecordedRequest(request.RequestUri!, apiKey));
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK));
        }
    }
}
