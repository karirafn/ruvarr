using System.Net;
using System.Text.Json;

using Microsoft.Extensions.Logging.Abstractions;

using Ruvarr.Abstractions;
using Ruvarr.Infrastructure.Sonarr;
using Ruvarr.Infrastructure.Sonarr.Models;

using Shouldly;

namespace Ruvarr.UnitTests.Infrastructure.Sonarr.SonarrClientTests;

public sealed class ManualImport
{
    private static readonly ManualImportRequest Request = new(
        Path: "/downloads/episodes/Show.S01E01.mp4",
        SeriesId: 42,
        EpisodeIds: [201],
        Quality: new QualityContainer(new Quality(1, "SDTV", "television", 480), new Revision(1, 0, false)),
        Languages: [new Language(1, "English")],
        ReleaseGroup: "RUV");

    [System.Diagnostics.CodeAnalysis.SuppressMessage("Reliability", "CA2000", Justification = "HttpClient disposal is not needed for an in-memory handler")]
    private static SonarrClient CreateSut(RecordingHttpMessageHandler handler) =>
        new(NullLogger<SonarrClient>.Instance, new HttpClient(handler) { BaseAddress = new Uri("http://sonarr.local") });

    [Fact]
    public async Task ManualImportFilesAsync_ReturnsSuccess_WhenSonarrAcceptsCommand()
    {
        // Arrange
        using RecordingHttpMessageHandler handler = new(HttpStatusCode.Created);
        SonarrClient sut = CreateSut(handler);

        // Act
        RuvarrResult result = await sut.ManualImportFilesAsync([Request], TestContext.Current.CancellationToken);

        // Assert
        result.IsSuccess.ShouldBeTrue();
        handler.Method.ShouldBe(HttpMethod.Post);
        handler.Path.ShouldBe("/api/v3/command");
        handler.RequestBody.ShouldNotBeNull().ShouldContain("\"importMode\":\"Move\"");
    }

    [Fact]
    public async Task ManualImportFilesAsync_SendsImportModeMove_AndNoModeProperty()
    {
        // Arrange
        using RecordingHttpMessageHandler handler = new(HttpStatusCode.Created);
        SonarrClient sut = CreateSut(handler);

        // Act
        await sut.ManualImportFilesAsync([Request], TestContext.Current.CancellationToken);

        // Assert
        using JsonDocument body = JsonDocument.Parse(handler.RequestBody.ShouldNotBeNull());
        body.RootElement.GetProperty("name").GetString().ShouldBe("ManualImport");
        body.RootElement.GetProperty("importMode").GetString().ShouldBe("Move");
        body.RootElement.TryGetProperty("mode", out _).ShouldBeFalse();
    }

    [Theory]
    [InlineData(HttpStatusCode.BadRequest)]
    [InlineData(HttpStatusCode.InternalServerError)]
    public async Task ManualImportFilesAsync_ReturnsRequestFailed_WhenSonarrRejectsCommand(HttpStatusCode statusCode)
    {
        // Arrange
        using RecordingHttpMessageHandler handler = new(statusCode);
        SonarrClient sut = CreateSut(handler);

        // Act
        RuvarrResult result = await sut.ManualImportFilesAsync([Request], TestContext.Current.CancellationToken);

        // Assert
        result.IsFailure.ShouldBeTrue();
        result.Error.ShouldBe(ApiClientErrors.RequestFailed);
    }

    [Fact]
    public async Task ManualImportFilesAsync_ReturnsRequestFailed_WhenRequestThrows()
    {
        // Arrange
        using RecordingHttpMessageHandler handler = new(HttpStatusCode.OK) { ThrowOnSend = new HttpRequestException("refused") };
        SonarrClient sut = CreateSut(handler);

        // Act
        RuvarrResult result = await sut.ManualImportFilesAsync([Request], TestContext.Current.CancellationToken);

        // Assert
        result.IsFailure.ShouldBeTrue();
        result.Error.ShouldBe(ApiClientErrors.RequestFailed);
    }
}
