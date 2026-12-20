using System.Net;

using Microsoft.Extensions.Logging.Abstractions;

using Ruvarr.Abstractions;
using Ruvarr.Infrastructure.Radarr;
using Ruvarr.Infrastructure.Radarr.Models;

using Shouldly;

namespace Ruvarr.UnitTests.Infrastructure.Radarr.RadarrClientTests;

public sealed class MovieReads
{
    // Shapes follow Radarr's MovieResource and its paging resource (openapi.json, develop), trimmed to the read fields.
    private const string HomeAloneJson =
        """[{"id":12,"title":"Home Alone","tmdbId":771,"hasFile":true,"monitored":true,"isAvailable":true}]""";

    [System.Diagnostics.CodeAnalysis.SuppressMessage("Reliability", "CA2000", Justification = "HttpClient disposal is not needed for an in-memory handler")]
    private static RadarrClient CreateSut(PagedHandler handler) =>
        new(NullLogger<RadarrClient>.Instance, new HttpClient(handler) { BaseAddress = new Uri("http://radarr.local") });

    private static string Page(int page, int totalRecords, params int[] tmdbIds) =>
        $$"""{"page":{{page}},"pageSize":2,"sortKey":"title","sortDirection":"ascending","totalRecords":{{totalRecords}},"records":[{{string.Join(",", tmdbIds.Select(id => $$"""{"id":{{id + 1}},"tmdbId":{{id}},"hasFile":false,"monitored":true,"isAvailable":true}"""))}}]}""";

    [Fact]
    public async Task GetMoviesAsync_ReadsTheMovieByTmdbId()
    {
        // Arrange
        using PagedHandler handler = new(_ => (HttpStatusCode.OK, HomeAloneJson));
        RadarrClient sut = CreateSut(handler);

        // Act
        Result<IReadOnlyList<RadarrMovie>> result = await sut.GetMoviesAsync(771, TestContext.Current.CancellationToken);

        // Assert
        handler.Paths.ShouldBe(["/api/v3/movie?tmdbId=771"]);
        RadarrMovie movie = result.FromResult().ShouldHaveSingleItem();
        movie.ShouldSatisfyAllConditions(
            () => movie.Id.ShouldBe(12),
            () => movie.TmdbId.ShouldBe(771),
            () => movie.HasFile.ShouldBeTrue(),
            () => movie.Monitored.ShouldBeTrue(),
            () => movie.IsAvailable.ShouldBeTrue());
    }

    [Fact]
    public async Task GetMoviesAsync_ReturnsFailure_WhenRadarrFails()
    {
        // Arrange
        using PagedHandler handler = new(_ => (HttpStatusCode.InternalServerError, ""));
        RadarrClient sut = CreateSut(handler);

        // Act
        Result<IReadOnlyList<RadarrMovie>> result = await sut.GetMoviesAsync(771, TestContext.Current.CancellationToken);

        // Assert
        result.IsFailure.ShouldBeTrue();
    }

    [Fact]
    public async Task GetMissingMoviesAsync_ReadsEveryPageOfMonitoredMissingMovies()
    {
        // Arrange
        using PagedHandler handler = new(path => path.Contains("page=1&", StringComparison.Ordinal)
            ? (HttpStatusCode.OK, Page(1, 3, 771, 772))
            : (HttpStatusCode.OK, Page(2, 3, 773)));
        RadarrClient sut = CreateSut(handler);

        // Act
        Result<IReadOnlyCollection<RadarrMovie>> result = await sut.GetMissingMoviesAsync(TestContext.Current.CancellationToken);

        // Assert
        result.FromResult().Select(m => m.TmdbId).ShouldBe([771, 772, 773]);
        handler.Paths.Count.ShouldBe(2);
        handler.Paths.ShouldAllBe(p => p.StartsWith("/api/v3/wanted/missing?", StringComparison.Ordinal)
            && p.Contains("monitored=true", StringComparison.Ordinal));
    }

    [Fact]
    public async Task GetMissingMoviesAsync_StopsOnAnEmptyPage()
    {
        // Arrange
        using PagedHandler handler = new(path => path.Contains("page=1&", StringComparison.Ordinal)
            ? (HttpStatusCode.OK, Page(1, 5, 771))
            : (HttpStatusCode.OK, Page(2, 5)));
        RadarrClient sut = CreateSut(handler);

        // Act
        Result<IReadOnlyCollection<RadarrMovie>> result = await sut.GetMissingMoviesAsync(TestContext.Current.CancellationToken);

        // Assert
        result.FromResult().Select(m => m.TmdbId).ShouldBe([771]);
        handler.Paths.Count.ShouldBe(2);
    }

    [Fact]
    public async Task GetMissingMoviesAsync_ReturnsFailure_WhenAnyPageFails()
    {
        // Arrange
        using PagedHandler handler = new(path => path.Contains("page=1&", StringComparison.Ordinal)
            ? (HttpStatusCode.OK, Page(1, 3, 771, 772))
            : (HttpStatusCode.BadGateway, ""));
        RadarrClient sut = CreateSut(handler);

        // Act
        Result<IReadOnlyCollection<RadarrMovie>> result = await sut.GetMissingMoviesAsync(TestContext.Current.CancellationToken);

        // Assert
        result.IsFailure.ShouldBeTrue();
    }

    private sealed class PagedHandler(Func<string, (HttpStatusCode Status, string Body)> respond) : HttpMessageHandler
    {
        public List<string> Paths { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            string path = request.RequestUri!.PathAndQuery;
            Paths.Add(path);
            (HttpStatusCode status, string body) = respond(path);
            return Task.FromResult(new HttpResponseMessage(status) { Content = new StringContent(body) });
        }
    }
}