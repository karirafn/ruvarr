using System.Net;
using System.Text.Json;

using Microsoft.Extensions.Logging.Abstractions;

using Ruvarr.Abstractions;
using Ruvarr.Infrastructure.Radarr;
using Ruvarr.Infrastructure.Radarr.Models;
using Ruvarr.UnitTests.Infrastructure.Sonarr.SonarrClientTests;

using Shouldly;

namespace Ruvarr.UnitTests.Infrastructure.Radarr.RadarrClientTests;

public sealed class AddMovie
{
    // Shapes follow Radarr's RootFolderResource and QualityProfileResource (openapi.json, develop), trimmed.
    private const string RootFoldersJson =
        """[{"id":1,"path":"/data/media/movies","accessible":true,"freeSpace":1000,"unmappedFolders":[]}]""";
    private const string QualityProfilesJson =
        """[{"id":4,"name":"HD-1080p","upgradeAllowed":false,"cutoff":7,"items":[]}]""";

    [System.Diagnostics.CodeAnalysis.SuppressMessage("Reliability", "CA2000", Justification = "HttpClient disposal is not needed for an in-memory handler")]
    private static RadarrClient CreateSut(RecordingHttpMessageHandler handler) =>
        new(NullLogger<RadarrClient>.Instance, new HttpClient(handler) { BaseAddress = new Uri("http://radarr.local") });

    private static RadarrAddMovieRequest Request() =>
        new(TmdbId: 4441, Title: "The Family Stone", QualityProfileId: 4, RootFolderPath: "/data/media/movies");

    [Fact]
    public async Task GetRootFoldersAsync_ReadsIdAndPath()
    {
        // Arrange
        using RecordingHttpMessageHandler handler = new(HttpStatusCode.OK, RootFoldersJson);
        RadarrClient sut = CreateSut(handler);

        // Act
        Result<IReadOnlyList<RadarrRootFolder>> result = await sut.GetRootFoldersAsync(TestContext.Current.CancellationToken);

        // Assert
        handler.Path.ShouldBe("/api/v3/rootfolder");
        result.FromResult().ShouldBe([new RadarrRootFolder(1, "/data/media/movies")]);
    }

    [Fact]
    public async Task GetRootFoldersAsync_ReturnsFailure_WhenRadarrFails()
    {
        // Arrange
        using RecordingHttpMessageHandler handler = new(HttpStatusCode.InternalServerError, "");
        RadarrClient sut = CreateSut(handler);

        // Act
        Result<IReadOnlyList<RadarrRootFolder>> result = await sut.GetRootFoldersAsync(TestContext.Current.CancellationToken);

        // Assert
        result.IsFailure.ShouldBeTrue();
    }

    [Fact]
    public async Task GetQualityProfilesAsync_ReadsIdAndName()
    {
        // Arrange
        using RecordingHttpMessageHandler handler = new(HttpStatusCode.OK, QualityProfilesJson);
        RadarrClient sut = CreateSut(handler);

        // Act
        Result<IReadOnlyList<RadarrQualityProfile>> result = await sut.GetQualityProfilesAsync(TestContext.Current.CancellationToken);

        // Assert
        handler.Path.ShouldBe("/api/v3/qualityprofile");
        result.FromResult().ShouldBe([new RadarrQualityProfile(4, "HD-1080p")]);
    }

    [Fact]
    public async Task GetQualityProfilesAsync_ReturnsFailure_WhenRadarrFails()
    {
        // Arrange
        using RecordingHttpMessageHandler handler = new(HttpStatusCode.InternalServerError, "");
        RadarrClient sut = CreateSut(handler);

        // Act
        Result<IReadOnlyList<RadarrQualityProfile>> result = await sut.GetQualityProfilesAsync(TestContext.Current.CancellationToken);

        // Assert
        result.IsFailure.ShouldBeTrue();
    }

    [Fact]
    public async Task AddMovieAsync_PostsTheMovie_MonitoredReleasedAndWithoutASearch()
    {
        // Arrange
        using RecordingHttpMessageHandler handler = new(HttpStatusCode.Created, """{"id":12,"tmdbId":4441}""");
        RadarrClient sut = CreateSut(handler);

        // Act
        RuvarrResult result = await sut.AddMovieAsync(Request(), TestContext.Current.CancellationToken);

        // Assert
        result.IsSuccess.ShouldBeTrue();
        handler.Method.ShouldBe(HttpMethod.Post);
        handler.Path.ShouldBe("/api/v3/movie");
        using JsonDocument body = JsonDocument.Parse(handler.RequestBody.ShouldNotBeNull());
        JsonElement root = body.RootElement;
        root.GetProperty("tmdbId").GetInt32().ShouldBe(4441);
        root.GetProperty("title").GetString().ShouldBe("The Family Stone");
        root.GetProperty("qualityProfileId").GetInt32().ShouldBe(4);
        root.GetProperty("rootFolderPath").GetString().ShouldBe("/data/media/movies");
        root.GetProperty("monitored").GetBoolean().ShouldBeTrue();
        root.GetProperty("minimumAvailability").GetString().ShouldBe("released");
        root.GetProperty("addOptions").GetProperty("searchForMovie").GetBoolean().ShouldBeFalse();
    }

    [Theory]
    [InlineData(HttpStatusCode.BadRequest)]
    [InlineData(HttpStatusCode.InternalServerError)]
    public async Task AddMovieAsync_ReturnsRequestFailed_WhenRadarrRejectsTheMovie(HttpStatusCode statusCode)
    {
        // Arrange
        using RecordingHttpMessageHandler handler = new(statusCode);
        RadarrClient sut = CreateSut(handler);

        // Act
        RuvarrResult result = await sut.AddMovieAsync(Request(), TestContext.Current.CancellationToken);

        // Assert
        result.Error.ShouldBe(ApiClientErrors.RequestFailed);
    }
}
