using System.Net;

using Microsoft.Extensions.Logging.Abstractions;

using Ruvarr.Abstractions;
using Ruvarr.Infrastructure.Sonarr;
using Ruvarr.Infrastructure.Sonarr.Models;

using Shouldly;

namespace Ruvarr.UnitTests.Infrastructure.Sonarr.SonarrClientTests;

public sealed class Episodes
{
    // Field names follow Sonarr v4.0.20.3014 Sonarr.Api.V3/Episodes/EpisodeResource.cs,
    // EpisodeFiles/EpisodeFileResource.cs and EpisodeFiles/MediaInfoResource.cs; Sonarr serializes them in camel case.
    // runTime and resolution are formatted by MediaInfoFormatter.FormatRunTime ("m:ss" or "h:mm:ss") and as "WxH".
    private const string EpisodeList = """
        [
          {
            "id": 201, "seriesId": 42, "tvdbId": 5001, "episodeFileId": 77,
            "seasonNumber": 1, "episodeNumber": 1, "hasFile": true, "monitored": true,
            "episodeFile": {
              "id": 77, "seriesId": 42, "seasonNumber": 1, "releaseGroup": "RUV",
              "mediaInfo": { "runTime": "23:45", "resolution": "1920x1080", "videoCodec": "h264" }
            }
          },
          {
            "id": 202, "seriesId": 42, "tvdbId": 5002, "episodeFileId": 0,
            "seasonNumber": 1, "episodeNumber": 2, "hasFile": false, "monitored": true
          }
        ]
        """;

    [System.Diagnostics.CodeAnalysis.SuppressMessage("Reliability", "CA2000", Justification = "HttpClient disposal is not needed for an in-memory handler")]
    private static SonarrClient CreateSut(RecordingHttpMessageHandler handler) =>
        new(NullLogger<SonarrClient>.Instance, new HttpClient(handler) { BaseAddress = new Uri("http://sonarr.local") });

    [Fact]
    public async Task GetEpisodesAsync_AsksSonarrToIncludeEachEpisodeFile()
    {
        // Arrange
        using RecordingHttpMessageHandler handler = new(HttpStatusCode.OK, EpisodeList);
        SonarrClient sut = CreateSut(handler);

        // Act
        await sut.GetEpisodesAsync(42, TestContext.Current.CancellationToken);

        // Assert
        handler.Path.ShouldBe("/api/v3/episode?seriesId=42&includeEpisodeFile=true");
    }

    [Fact]
    public async Task GetEpisodesAsync_ReadsTheFileIdAndReleaseGroup()
    {
        // Arrange
        using RecordingHttpMessageHandler handler = new(HttpStatusCode.OK, EpisodeList);
        SonarrClient sut = CreateSut(handler);

        // Act
        Result<IReadOnlyList<SonarrEpisode>> result = await sut.GetEpisodesAsync(42, TestContext.Current.CancellationToken);

        // Assert
        IReadOnlyList<SonarrEpisode> episodes = result.FromResult();
        episodes[0].ShouldSatisfyAllConditions(
            () => episodes[0].EpisodeFileId.ShouldBe(77),
            () => episodes[0].EpisodeFile.ShouldNotBeNull().ReleaseGroup.ShouldBe("RUV"));
    }

    [Fact]
    public async Task GetEpisodesAsync_ReadsAnEpisodeWithoutAFile()
    {
        // Arrange
        using RecordingHttpMessageHandler handler = new(HttpStatusCode.OK, EpisodeList);
        SonarrClient sut = CreateSut(handler);

        // Act
        Result<IReadOnlyList<SonarrEpisode>> result = await sut.GetEpisodesAsync(42, TestContext.Current.CancellationToken);

        // Assert
        SonarrEpisode episode = result.FromResult()[1];
        episode.ShouldSatisfyAllConditions(
            () => episode.EpisodeFileId.ShouldBe(0),
            () => episode.EpisodeFile.ShouldBeNull());
    }

    [Fact]
    public async Task GetEpisodesAsync_ReadsTheFilesRunTimeAndResolution()
    {
        // Arrange
        using RecordingHttpMessageHandler handler = new(HttpStatusCode.OK, EpisodeList);
        SonarrClient sut = CreateSut(handler);

        // Act
        Result<IReadOnlyList<SonarrEpisode>> result = await sut.GetEpisodesAsync(42, TestContext.Current.CancellationToken);

        // Assert
        SonarrMediaInfo mediaInfo = result.FromResult()[0].EpisodeFile.ShouldNotBeNull().MediaInfo.ShouldNotBeNull();
        mediaInfo.ShouldSatisfyAllConditions(
            () => mediaInfo.RunTime.ShouldBe("23:45"),
            () => mediaInfo.Resolution.ShouldBe("1920x1080"));
    }
}
