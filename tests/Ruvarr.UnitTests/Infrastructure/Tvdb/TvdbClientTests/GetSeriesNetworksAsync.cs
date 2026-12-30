using System.Net;
using System.Text;

using Microsoft.Extensions.Logging.Abstractions;

using Ruvarr.Abstractions;
using Ruvarr.Infrastructure.Tvdb;
using Ruvarr.Infrastructure.Tvdb.Models;

using Shouldly;

namespace Ruvarr.UnitTests.Infrastructure.Tvdb.TvdbClientTests;

// Field names: SeriesExtendedRecord and Company in https://thetvdb.github.io/v4-api/swagger.yml.
// The slug "ruv": https://thetvdb.com/companies/ruv, RÚV's company page.
public sealed class GetSeriesNetworksAsync
{
    private const string Ruv = """{ "id": 1, "name": "RÚV", "slug": "ruv", "country": "isl" }""";
    private const string Other = """{ "id": 2, "name": "Other", "slug": "other", "country": "usa" }""";
    private const string WithoutSlug = """{ "id": 3, "name": "RÚV", "slug": null, "country": "isl" }""";

    [Fact]
    public async Task RequestsTheShortExtendedSeriesRecord()
    {
        // Arrange
        Uri? requested = null;
        using HttpClient httpClient = CreateHttpClient(request =>
        {
            requested = request.RequestUri;
            return Json(Body(Ruv, Ruv));
        });

        // Act
        await RequestAsync(httpClient);

        // Assert
        requested!.PathAndQuery.ShouldBe("/v4/series/42/extended?short=true");
    }

    [Theory]
    [InlineData(Ruv, Other, true)]
    [InlineData(Other, Ruv, false)]
    [InlineData("null", Ruv, true)]
    [InlineData("null", Other, false)]
    [InlineData("null", "null", false)]
    [InlineData(WithoutSlug, Ruv, false)]
    public async Task IsRuv_ReadsTheOriginalNetworkAndFallsBackToTheLatest(string original, string latest, bool expected)
    {
        // Arrange
        using HttpClient httpClient = CreateHttpClient(_ => Json(Body(original, latest)));

        // Act
        Result<SeriesNetworks> result = await RequestAsync(httpClient);

        // Assert
        result.FromResult().IsRuv.ShouldBe(expected);
    }

    [Fact]
    public async Task WithoutNetworkFields_IsASuccessThatIsNotRuv()
    {
        // Arrange
        using HttpClient httpClient = CreateHttpClient(_ => Json("""{ "status": "success", "data": { "id": 42 } }"""));

        // Act
        Result<SeriesNetworks> result = await RequestAsync(httpClient);

        // Assert
        result.FromResult().IsRuv.ShouldBeFalse();
    }

    [Theory]
    [InlineData(HttpStatusCode.NotFound, "Not Found")]
    [InlineData(HttpStatusCode.InternalServerError, "")]
    [InlineData(HttpStatusCode.OK, """{ "status": "success", "data": null }""")]
    [InlineData(HttpStatusCode.OK, """{ "status": "success" }""")]
    [InlineData(HttpStatusCode.OK, "null")]
    [InlineData(HttpStatusCode.OK, "<html>")]
    [InlineData(HttpStatusCode.OK, """{ "status": "success", "data": { "originalNetwork": "RÚV" } }""")]
    public async Task UnusableResponse_IsAFailure(HttpStatusCode statusCode, string body)
    {
        // Arrange
        using HttpClient httpClient = CreateHttpClient(_ => Json(body, statusCode));

        // Act
        Result<SeriesNetworks> result = await RequestAsync(httpClient);

        // Assert
        result.IsFailure.ShouldBeTrue();
    }

    [Fact]
    public async Task Timeout_IsAFailure()
    {
        // Arrange
        using HttpClient httpClient = CreateHttpClient(_ => throw new TaskCanceledException("timeout"));

        // Act
        Result<SeriesNetworks> result = await RequestAsync(httpClient);

        // Assert
        result.IsFailure.ShouldBeTrue();
    }

    [Fact]
    public async Task FailedTvdbLogin_IsAFailure()
    {
        // Arrange: TvdbAuthenticationHandler throws this when a new token is refused
        using HttpClient httpClient = CreateHttpClient(_ => throw new InvalidOperationException("Failed to authenticate with the TVDB"));

        // Act
        Result<SeriesNetworks> result = await RequestAsync(httpClient);

        // Assert
        result.IsFailure.ShouldBeTrue();
    }

    [Fact]
    public async Task CancelledByTheCaller_Throws()
    {
        // Arrange
        using CancellationTokenSource cancellation = new();
        await cancellation.CancelAsync();
        using HttpClient httpClient = CreateHttpClient(_ => Json(Body(Ruv, Ruv)));
        TvdbClient sut = new(NullLogger<TvdbClient>.Instance, httpClient);

        // Act
        Func<Task> act = () => sut.GetSeriesNetworksAsync(42, cancellation.Token);

        // Assert
        await act.ShouldThrowAsync<OperationCanceledException>();
    }

    private static Task<Result<SeriesNetworks>> RequestAsync(HttpClient httpClient) =>
        new TvdbClient(NullLogger<TvdbClient>.Instance, httpClient).GetSeriesNetworksAsync(42, TestContext.Current.CancellationToken);

    private static string Body(string original, string latest) =>
        $$"""{ "status": "success", "data": { "id": 42, "originalNetwork": {{original}}, "latestNetwork": {{latest}} } }""";

    private static HttpResponseMessage Json(string body, HttpStatusCode statusCode = HttpStatusCode.OK) =>
        new(statusCode) { Content = new StringContent(body, Encoding.UTF8, "application/json") };

    [System.Diagnostics.CodeAnalysis.SuppressMessage("Reliability", "CA2000", Justification = "Handler is disposed by HttpClient via disposeHandler: true")]
    private static HttpClient CreateHttpClient(Func<HttpRequestMessage, HttpResponseMessage> respond) =>
        new(new StubHandler(respond), disposeHandler: true) { BaseAddress = new Uri("http://tvdb.localhost") };

    private sealed class StubHandler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(respond(request));
    }
}
