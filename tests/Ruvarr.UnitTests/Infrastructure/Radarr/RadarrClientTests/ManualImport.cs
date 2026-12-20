using System.Net;
using System.Text.Json;

using Microsoft.Extensions.Logging.Abstractions;

using Ruvarr.Abstractions;
using Ruvarr.Infrastructure.Radarr;
using Ruvarr.Infrastructure.Radarr.Models;
using Ruvarr.UnitTests.Infrastructure.Sonarr.SonarrClientTests;

using Shouldly;

namespace Ruvarr.UnitTests.Infrastructure.Radarr.RadarrClientTests;

public sealed class ManualImport
{
    // Shape follows Radarr's ManualImportResource (openapi.json, develop), trimmed to the fields the import reads.
    private const string ScanJson =
        """[{"path":"/downloads/movies/Home.Alone.1990-RUV.mp4","quality":{"quality":{"id":4,"name":"HDTV-720p","source":"tv","resolution":720,"modifier":"none"},"revision":{"version":1,"real":0,"isRepack":false}},"languages":[{"id":1,"name":"English"}]}]""";

    [System.Diagnostics.CodeAnalysis.SuppressMessage("Reliability", "CA2000", Justification = "HttpClient disposal is not needed for an in-memory handler")]
    private static RadarrClient CreateSut(RecordingHttpMessageHandler handler) =>
        new(NullLogger<RadarrClient>.Instance, new HttpClient(handler) { BaseAddress = new Uri("http://radarr.local") });

    private static RadarrManualImportRequest Request()
    {
        RadarrManualImportFile file = JsonSerializer.Deserialize<RadarrManualImportFile[]>(ScanJson, JsonSerializerOptions.Web)![0];
        return new RadarrManualImportRequest(file.Path, MovieId: 12, file.Quality, file.Languages, ReleaseGroup: "RUV");
    }

    [Fact]
    public async Task GetManualImportsAsync_ScansTheFolder_AndReadsPathQualityAndLanguages()
    {
        // Arrange
        using RecordingHttpMessageHandler handler = new(HttpStatusCode.OK, ScanJson);
        RadarrClient sut = CreateSut(handler);

        // Act
        Result<IReadOnlyList<RadarrManualImportFile>> result =
            await sut.GetManualImportsAsync("/downloads/movies", TestContext.Current.CancellationToken);

        // Assert
        handler.Method.ShouldBe(HttpMethod.Get);
        handler.Path.ShouldBe("/api/v3/manualimport?folder=%2fdownloads%2fmovies");
        RadarrManualImportFile file = result.FromResult().ShouldHaveSingleItem();
        file.Path.ShouldBe("/downloads/movies/Home.Alone.1990-RUV.mp4");
        file.Quality.GetProperty("quality").GetProperty("name").GetString().ShouldBe("HDTV-720p");
        file.Languages[0].GetProperty("name").GetString().ShouldBe("English");
    }

    [Fact]
    public async Task GetManualImportsAsync_ReturnsFailure_WhenRadarrFails()
    {
        // Arrange
        using RecordingHttpMessageHandler handler = new(HttpStatusCode.InternalServerError, "");
        RadarrClient sut = CreateSut(handler);

        // Act
        Result<IReadOnlyList<RadarrManualImportFile>> result =
            await sut.GetManualImportsAsync("/downloads/movies", TestContext.Current.CancellationToken);

        // Assert
        result.IsFailure.ShouldBeTrue();
    }

    [Fact]
    public async Task ManualImportFilesAsync_PostsTheManualImportCommand_WithImportModeMove_AndTheFileNamedByMovieId()
    {
        // Arrange
        using RecordingHttpMessageHandler handler = new(HttpStatusCode.Created);
        RadarrClient sut = CreateSut(handler);

        // Act
        RuvarrResult result = await sut.ManualImportFilesAsync([Request()], TestContext.Current.CancellationToken);

        // Assert
        result.IsSuccess.ShouldBeTrue();
        handler.Method.ShouldBe(HttpMethod.Post);
        handler.Path.ShouldBe("/api/v3/command");
        using JsonDocument body = JsonDocument.Parse(handler.RequestBody.ShouldNotBeNull());
        JsonElement root = body.RootElement;
        root.GetProperty("name").GetString().ShouldBe("ManualImport");
        root.GetProperty("importMode").GetString().ShouldBe("Move");
        JsonElement file = root.GetProperty("files").EnumerateArray().ShouldHaveSingleItem();
        file.GetProperty("path").GetString().ShouldBe("/downloads/movies/Home.Alone.1990-RUV.mp4");
        file.GetProperty("movieId").GetInt32().ShouldBe(12);
        file.GetProperty("releaseGroup").GetString().ShouldBe("RUV");
        file.GetProperty("quality").GetProperty("quality").GetProperty("modifier").GetString().ShouldBe("none");
        file.GetProperty("languages")[0].GetProperty("id").GetInt32().ShouldBe(1);
    }

    [Theory]
    [InlineData(HttpStatusCode.BadRequest)]
    [InlineData(HttpStatusCode.InternalServerError)]
    public async Task ManualImportFilesAsync_ReturnsRequestFailed_WhenRadarrRejectsCommand(HttpStatusCode statusCode)
    {
        // Arrange
        using RecordingHttpMessageHandler handler = new(statusCode);
        RadarrClient sut = CreateSut(handler);

        // Act
        RuvarrResult result = await sut.ManualImportFilesAsync([Request()], TestContext.Current.CancellationToken);

        // Assert
        result.Error.ShouldBe(ApiClientErrors.RequestFailed);
    }
}