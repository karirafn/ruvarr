using Ruvarr.Contracts;
using Ruvarr.Downloads.Domain;
using Ruvarr.Programs.Domain;
using Ruvarr.Testing.Builders;

using Shouldly;

namespace Ruvarr.UnitTests.Downloads.Domain.DownloadQueueItemTests;

public sealed class MarkDownloading
{
    [Fact]
    public void SetsDownloadingStatus()
    {
        // Arrange
        DownloadQueueItem sut = DownloadQueueItem.Create(new RuvEpisodeBuilder().Build());

        // Act
        sut.MarkDownloading();

        // Assert
        sut.Status.ShouldBe(DownloadQueueStatus.Downloading);
    }

    [Fact]
    public void WhenNotYetCalled_FileNameIsNull()
    {
        // Arrange / Act
        DownloadQueueItem sut = DownloadQueueItem.Create(new RuvEpisodeBuilder().Build());

        // Assert
        sut.FileName.ShouldBeNull();
    }

    [Fact]
    public void WhenCalled_SetsFileNameFromEpisode()
    {
        // Arrange
        DownloadQueueItem sut = DownloadQueueItem.Create(new RuvEpisodeBuilder().Build());
        string expectedFileName = sut.Episode.ToFilename();

        // Act
        sut.MarkDownloading();

        // Assert
        sut.FileName.ShouldBe(expectedFileName);
    }

    [Fact]
    public void WhenRecordedFileExists_KeepsRecordedFileName()
    {
        // Arrange
        RuvProgram program = new RuvProgramBuilder().WithRuvId(1).Build();
        program.TryAddEpisode("ep0001", new Uri("http://test.com/stream"), "Episode 1", "", DateTime.UtcNow, TimeSpan.FromMinutes(30));
        DownloadQueueItem sut = DownloadQueueItem.Create(program.Episodes[0]);
        sut.MarkDownloading();
        string recorded = sut.FileName!;
        sut.MarkFailed("boom");
        program.MatchTvdb(new TvdbSeriesBuilder().WithId(5000).WithName("Another Show").Build());

        // Act
        sut.MarkDownloading(recordedFileExists: true);

        // Assert
        sut.FileName.ShouldBe(recorded);
    }

    [Fact]
    public void WhenRecordedFileIsMissing_RebuildsFileNameFromEpisode()
    {
        // Arrange
        RuvProgram program = new RuvProgramBuilder().WithRuvId(1).Build();
        program.TryAddEpisode("ep0001", new Uri("http://test.com/stream"), "Episode 1", "", DateTime.UtcNow, TimeSpan.FromMinutes(30));
        DownloadQueueItem sut = DownloadQueueItem.Create(program.Episodes[0]);
        sut.MarkDownloading();
        string recorded = sut.FileName!;
        sut.MarkFailed("boom");
        program.MatchTvdb(new TvdbSeriesBuilder().WithId(5000).WithName("Another Show").Build());

        // Act
        sut.MarkDownloading(recordedFileExists: false);

        // Assert
        sut.FileName.ShouldBe(sut.Episode.ToFilename());
        sut.FileName.ShouldNotBe(recorded);
    }

    [Fact]
    public void WhenNoFileNameIsRecorded_BuildsFileNameEvenIfRecordedFileExists()
    {
        // Arrange
        DownloadQueueItem sut = DownloadQueueItem.Create(new RuvEpisodeBuilder().Build());

        // Act
        sut.MarkDownloading(recordedFileExists: true);

        // Assert
        sut.FileName.ShouldBe(sut.Episode.ToFilename());
    }
}
