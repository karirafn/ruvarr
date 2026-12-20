using System.Net.Http.Json;
using System.Text;

using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

using NSubstitute;

using Ruvarr.Abstractions;
using Ruvarr.Contracts;
using Ruvarr.Downloads.Domain;
using Ruvarr.Infrastructure.Radarr;
using Ruvarr.Infrastructure.Radarr.Models;
using Ruvarr.Programs.Domain;
using Ruvarr.Settings;
using Ruvarr.Testing.Builders;

using Shouldly;

namespace Ruvarr.IntegrationTests.RadarrWebhook;

public sealed class RadarrWebhookEndpointTests : IClassFixture<IntegrationTestFactory>, IAsyncLifetime
{
    private const string Path = "/api/radarr/webhook";
    private const int TmdbId = 771;

    // The body Radarr POSTs when it tests a webhook (captured from Radarr 7.0.3).
    private const string RadarrTestPayload = """
        {
          "movie": { "id": 1, "title": "Test Title", "year": 1970, "releaseDate": "1970-01-01", "folderPath": "C:\\testpath", "tmdbId": 0, "tags": ["test-tag"] },
          "remoteMovie": { "tmdbId": 1234, "imdbId": "5678", "title": "Test title", "year": 1970 },
          "release": { "quality": "Test Quality", "qualityVersion": 1, "releaseGroup": "Test Group", "releaseTitle": "Test Title", "indexer": "Test Indexer", "size": 9999999, "customFormatScore": 0 },
          "eventType": "Test",
          "instanceName": "Radarr",
          "applicationUrl": ""
        }
        """;

    // The body Radarr POSTs when a movie is deleted (captured from Radarr 7.0.3; overview and images trimmed).
    private const string RadarrMovieDeletePayload = """
        {
          "movie": { "id": 1, "title": "Home Alone", "year": 1990, "releaseDate": "1991-08-22", "folderPath": "/movies/Home Alone (1990)", "tmdbId": 771, "imdbId": "tt0099785", "genres": ["Comedy", "Family"], "tags": [], "originalLanguage": { "id": 1, "name": "English" } },
          "deletedFiles": false,
          "movieFolderSize": 0,
          "eventType": "MovieDelete",
          "instanceName": "Radarr",
          "applicationUrl": ""
        }
        """;

    private readonly IRadarrClient _radarr = Substitute.For<IRadarrClient>();
    private readonly WebApplicationFactory<Program> _host;

    public RadarrWebhookEndpointTests(IntegrationTestFactory factory)
    {
        _host = factory.WithWebHostBuilder(builder => builder.ConfigureServices(services =>
        {
            services.RemoveAll<IRadarrClient>();
            services.AddSingleton(_radarr);
        }));
    }

    public async ValueTask InitializeAsync()
    {
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;
        await using AsyncServiceScope scope = _host.Services.CreateAsyncScope();
        RuvarrDbContext dbContext = scope.ServiceProvider.GetRequiredService<RuvarrDbContext>();
        await dbContext.Database.EnsureDeletedAsync(cancellationToken);
        await dbContext.Database.MigrateAsync(cancellationToken);

        ISettingsStore store = scope.ServiceProvider.GetRequiredService<ISettingsStore>();
        await store.SaveAsync(
            store.Current with { RadarrBaseAddress = "http://radarr.test:7878", RadarrApiKey = "test-key" },
            cancellationToken);
    }

    public async ValueTask DisposeAsync() => await _host.DisposeAsync();

    private async Task SeedMatchedMovieAsync(RadarrMovieStatus status)
    {
        await using AsyncServiceScope scope = _host.Services.CreateAsyncScope();
        RuvarrDbContext dbContext = scope.ServiceProvider.GetRequiredService<RuvarrDbContext>();
        TmdbMovie movie = new TmdbMovieBuilder().WithId(TmdbId).Build();
        movie.UpdateRadarrStatus(status);
        movie.ClearDomainEvents();
        RuvProgram program = new RuvProgramBuilder().WithRuvId(77101).WithMovieCandidate().Build();
        program.TryAddEpisode("77101-1", new Uri("https://example.com/77101.m3u8"), "Aleinn heima", "", new DateTime(2025, 12, 24, 21, 0, 0, DateTimeKind.Utc), TimeSpan.FromMinutes(98));
        program.MatchTmdb(movie);
        dbContext.Set<RuvProgram>().Add(program);
        await dbContext.SaveChangesAsync(TestContext.Current.CancellationToken);
    }

    private void GivenRadarrWants(bool hasFile)
    {
        RadarrMovie movie = new(12, TmdbId, HasFile: hasFile, Monitored: true, IsAvailable: true);
        _radarr.GetMoviesAsync(TmdbId, Arg.Any<CancellationToken>())
            .Returns(new Result<IReadOnlyList<RadarrMovie>>([movie]));
        _radarr.GetMissingMoviesAsync(Arg.Any<CancellationToken>())
            .Returns(new Result<IReadOnlyCollection<RadarrMovie>>(hasFile ? [] : [movie]));
    }

    private async Task<RadarrMovieStatus> StoredStatusAsync()
    {
        await using AsyncServiceScope scope = _host.Services.CreateAsyncScope();
        RuvarrDbContext dbContext = scope.ServiceProvider.GetRequiredService<RuvarrDbContext>();
        TmdbMovie movie = await dbContext.Set<TmdbMovie>().AsNoTracking()
            .SingleAsync(m => m.TmdbId == TmdbId, TestContext.Current.CancellationToken);
        return movie.RadarrStatus;
    }

    private async Task<List<DownloadQueueItem>> StoredItemsAsync()
    {
        await using AsyncServiceScope scope = _host.Services.CreateAsyncScope();
        RuvarrDbContext dbContext = scope.ServiceProvider.GetRequiredService<RuvarrDbContext>();
        return await dbContext.Set<DownloadQueueItem>().AsNoTracking().Include(x => x.Episode)
            .ToListAsync(TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task AcceptsRadarrTestDeliveryWithoutAuthentication()
    {
        // Arrange
        using HttpClient client = _host.CreateClient();
        using StringContent content = new(RadarrTestPayload, Encoding.UTF8, "application/json");

        // Act
        using HttpResponseMessage response = await client.PostAsync(Path, content, TestContext.Current.CancellationToken);

        // Assert
        response.IsSuccessStatusCode.ShouldBeTrue();
        _radarr.ReceivedCalls().ShouldBeEmpty();
    }

    [Fact]
    public async Task MovieDeleteDeliveryRefreshesTheMovieStatusFromRadarr()
    {
        // Arrange
        await SeedMatchedMovieAsync(RadarrMovieStatus.Downloaded);
        _radarr.GetMoviesAsync(TmdbId, Arg.Any<CancellationToken>())
            .Returns(new Result<IReadOnlyList<RadarrMovie>>([]));
        using HttpClient client = _host.CreateClient();
        using StringContent content = new(RadarrMovieDeletePayload, Encoding.UTF8, "application/json");

        // Act
        using HttpResponseMessage response = await client.PostAsync(Path, content, TestContext.Current.CancellationToken);

        // Assert
        response.IsSuccessStatusCode.ShouldBeTrue();
        (await StoredStatusAsync()).ShouldBe(RadarrMovieStatus.NotTracked);
    }

    [Fact]
    public async Task MovieFileDeleteDeliveryThatTurnsTheMovieMissingQueuesItsDownload()
    {
        // Arrange
        await SeedMatchedMovieAsync(RadarrMovieStatus.Downloaded);
        GivenRadarrWants(hasFile: false);
        using HttpClient client = _host.CreateClient();

        // Act
        using HttpResponseMessage response = await client.PostAsJsonAsync(
            Path,
            new { eventType = "MovieFileDelete", movie = new { tmdbId = TmdbId } },
            TestContext.Current.CancellationToken);

        // Assert
        response.IsSuccessStatusCode.ShouldBeTrue();
        (await StoredStatusAsync()).ShouldBe(RadarrMovieStatus.Missing);
        DownloadQueueItem item = (await StoredItemsAsync()).ShouldHaveSingleItem();
        item.Episode.RuvId.ShouldBe("77101-1");
        item.Status.ShouldBe(DownloadQueueStatus.Pending);
    }

    [Fact]
    public async Task AcceptsDeliveryForUnknownMovie()
    {
        // Arrange
        using HttpClient client = _host.CreateClient();

        // Act
        using HttpResponseMessage response = await client.PostAsJsonAsync(
            Path,
            new { eventType = "Download", movie = new { tmdbId = 999_999_999 } },
            TestContext.Current.CancellationToken);

        // Assert
        response.IsSuccessStatusCode.ShouldBeTrue();
        _radarr.ReceivedCalls().ShouldBeEmpty();
    }

    [Fact]
    public async Task AcceptsDeliveryWithoutMovie()
    {
        // Arrange
        using HttpClient client = _host.CreateClient();

        // Act
        using HttpResponseMessage response = await client.PostAsJsonAsync(
            Path,
            new { eventType = "Health" },
            TestContext.Current.CancellationToken);

        // Assert
        response.IsSuccessStatusCode.ShouldBeTrue();
    }

    [Fact]
    public async Task RejectsGet()
    {
        // Arrange
        using HttpClient client = _host.CreateClient();

        // Act
        using HttpResponseMessage response = await client.GetAsync(Path, TestContext.Current.CancellationToken);

        // Assert
        response.IsSuccessStatusCode.ShouldBeFalse();
    }
}