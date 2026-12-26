using System.Net;

using Microsoft.Extensions.Logging.Abstractions;

using Ruvarr.Abstractions;
using Ruvarr.Infrastructure.Sonarr;
using Ruvarr.Infrastructure.Sonarr.Models;

using Shouldly;

namespace Ruvarr.UnitTests.Infrastructure.Sonarr.SonarrClientTests;

public sealed class MediaManagement
{
    // Field names follow Sonarr v3 openapi.json, MediaManagementConfigResource; Sonarr serializes them in camel case.
    private const string Config = """
        { "id": 1, "recycleBin": "/data/recycle", "recycleBinCleanupDays": 7, "autoUnmonitorPreviouslyDownloadedEpisodes": false }
        """;

    [System.Diagnostics.CodeAnalysis.SuppressMessage("Reliability", "CA2000", Justification = "HttpClient disposal is not needed for an in-memory handler")]
    private static SonarrClient CreateSut(RecordingHttpMessageHandler handler) =>
        new(NullLogger<SonarrClient>.Instance, new HttpClient(handler) { BaseAddress = new Uri("http://sonarr.local") });

    [Fact]
    public async Task GetMediaManagementConfigAsync_ReadsTheMediaManagementSettings()
    {
        // Arrange
        using RecordingHttpMessageHandler handler = new(HttpStatusCode.OK, Config);
        SonarrClient sut = CreateSut(handler);

        // Act
        Result<SonarrMediaManagementConfig> result = await sut.GetMediaManagementConfigAsync(TestContext.Current.CancellationToken);

        // Assert
        handler.Path.ShouldBe("/api/v3/config/mediamanagement");
        result.FromResult().RecycleBin.ShouldBe("/data/recycle");
    }

    [Fact]
    public async Task GetMediaManagementConfigAsync_SonarrFails_ReturnsFailure()
    {
        // Arrange
        using RecordingHttpMessageHandler handler = new(HttpStatusCode.InternalServerError, "");
        SonarrClient sut = CreateSut(handler);

        // Act
        Result<SonarrMediaManagementConfig> result = await sut.GetMediaManagementConfigAsync(TestContext.Current.CancellationToken);

        // Assert
        result.IsFailure.ShouldBeTrue();
    }

    [Theory]
    [InlineData("/data/recycle", true)]
    [InlineData("", false)]
    [InlineData("   ", false)]
    [InlineData(null, false)]
    public void IsRecycleBinSet_NeedsAFolder(string? recycleBin, bool expected) =>
        new SonarrMediaManagementConfig(recycleBin).IsRecycleBinSet.ShouldBe(expected);
}
