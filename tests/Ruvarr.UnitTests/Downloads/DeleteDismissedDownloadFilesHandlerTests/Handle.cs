using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;

using NSubstitute;

using Ruvarr.Downloads;
using Ruvarr.Downloads.Domain;
using Ruvarr.Downloads.Events;
using Ruvarr.Infrastructure.Ruv;
using Ruvarr.Programs.Domain;
using Ruvarr.Settings;
using Ruvarr.Testing.Builders;

using Shouldly;

namespace Ruvarr.UnitTests.Downloads.DeleteDismissedDownloadFilesHandlerTests;

public sealed class Handle : IDisposable
{
    private readonly string _tempRoot;
    private readonly RuvarrSettings _settings;
    private readonly RuvarrDbContext _dbContext;
    private readonly DeleteDismissedDownloadFilesHandler _sut;

    public Handle()
    {
        _tempRoot = Path.Combine(Path.GetTempPath(), $"ruvarr-dismiss-{Guid.NewGuid()}");
        Directory.CreateDirectory(_tempRoot);
        _settings = new RuvarrSettings(
            SonarrBaseAddress: "http://sonarr",
            SonarrApiKey: "key",
            EpisodeDownloadDirectory: "episodes")
        {
            DownloadsRoot = _tempRoot
        };
        Directory.CreateDirectory(_settings.ResolvedEpisodeDownloadDirectory);
        Directory.CreateDirectory(_settings.ResolvedIncompleteDirectory);

        ISettingsStore settingsStore = Substitute.For<ISettingsStore>();
        settingsStore.Current.Returns(_settings);

        IServiceProvider serviceProvider = Substitute.For<IServiceProvider>();
        serviceProvider.GetService(Arg.Any<Type>()).Returns(Array.Empty<object>());
        _dbContext = new RuvarrDbContext(
            new DbContextOptionsBuilder<RuvarrDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString()).Options,
            serviceProvider);

        _sut = new DeleteDismissedDownloadFilesHandler(
            _dbContext,
            new DownloadFileStore(NullLogger<DownloadFileStore>.Instance),
            settingsStore);
    }

    public void Dispose()
    {
        _dbContext.Dispose();

        if (Directory.Exists(_tempRoot))
        {
            Directory.Delete(_tempRoot, recursive: true);
        }
    }

    private static DownloadDismissedEvent DismissedFailedItem(out string fileName)
    {
        DownloadQueueItem item = new DownloadQueueItemBuilder().Failed("reason").Build();
        item.Dismiss();
        fileName = item.FileName!;
        return item.DomainEvents.OfType<DownloadDismissedEvent>().Single();
    }

    private static string TmpSibling(string path) =>
        Path.ChangeExtension(path, ".tmp" + Path.GetExtension(path));

    [Fact]
    public async Task DeletesCompletedFile()
    {
        // Arrange
        DownloadDismissedEvent @event = DismissedFailedItem(out string fileName);
        string completedPath = DownloadFileStore.CompletedPath(_settings, DownloadKind.Episode, fileName);
        await File.WriteAllTextAsync(completedPath, "data", TestContext.Current.CancellationToken);

        // Act
        await _sut.Handle(@event, TestContext.Current.CancellationToken);

        // Assert
        File.Exists(completedPath).ShouldBeFalse();
    }

    [Fact]
    public async Task DeletesIncompleteFile()
    {
        // Arrange
        DownloadDismissedEvent @event = DismissedFailedItem(out string fileName);
        string incompletePath = DownloadFileStore.IncompletePath(_settings, fileName);
        await File.WriteAllTextAsync(incompletePath, "data", TestContext.Current.CancellationToken);

        // Act
        await _sut.Handle(@event, TestContext.Current.CancellationToken);

        // Assert
        File.Exists(incompletePath).ShouldBeFalse();
    }

    [Fact]
    public async Task DeletesIncompleteTmpSibling()
    {
        // Arrange
        DownloadDismissedEvent @event = DismissedFailedItem(out string fileName);
        string siblingPath = TmpSibling(DownloadFileStore.IncompletePath(_settings, fileName));
        await File.WriteAllTextAsync(siblingPath, "data", TestContext.Current.CancellationToken);

        // Act
        await _sut.Handle(@event, TestContext.Current.CancellationToken);

        // Assert
        File.Exists(siblingPath).ShouldBeFalse();
    }

    [Fact]
    public async Task WhenNoFilesExist_CompletesWithoutError()
    {
        // Arrange
        DownloadDismissedEvent @event = DismissedFailedItem(out _);

        // Act / Assert
        await Should.NotThrowAsync(() => _sut.Handle(@event, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task WhenFileNameIsNull_TouchesNoFiles()
    {
        // Arrange
        DownloadQueueItem item = new DownloadQueueItemBuilder().Build();
        string episodeFileName = item.Episode.ToFilename(StreamFormat.Unknown);
        string completedPath = DownloadFileStore.CompletedPath(_settings, DownloadKind.Episode, episodeFileName);
        string incompletePath = DownloadFileStore.IncompletePath(_settings, episodeFileName);
        await File.WriteAllTextAsync(completedPath, "data", TestContext.Current.CancellationToken);
        await File.WriteAllTextAsync(incompletePath, "data", TestContext.Current.CancellationToken);

        // Act
        await _sut.Handle(new DownloadDismissedEvent(item, item.Kind), TestContext.Current.CancellationToken);

        // Assert
        item.FileName.ShouldBeNull();
        File.Exists(completedPath).ShouldBeTrue();
        File.Exists(incompletePath).ShouldBeTrue();
    }

    [Fact]
    public async Task OfAMovieItem_DeletesCompletedFileFromMovieDirectory()
    {
        // Arrange
        RuvProgram program = new RuvProgramBuilder().WithMovieCandidate().Build();
        program.MatchTmdb(new TmdbMovieBuilder().WithName("Home Alone").WithYear(1990).Build());
        RuvEpisode episode = new RuvEpisodeBuilder().WithProgram(program).Build();
        DownloadQueueItem item = new DownloadQueueItemBuilder().WithEpisode(episode).Failed("reason").Build();
        item.Dismiss();
        Directory.CreateDirectory(_settings.ResolvedMovieDownloadDirectory);
        string moviePath = Path.Join(_settings.ResolvedMovieDownloadDirectory, item.FileName);
        await File.WriteAllTextAsync(moviePath, "data", TestContext.Current.CancellationToken);

        // Act
        await _sut.Handle(item.DomainEvents.OfType<DownloadDismissedEvent>().Single(), TestContext.Current.CancellationToken);

        // Assert
        File.Exists(moviePath).ShouldBeFalse();
    }

    [Fact]
    public async Task OfAMovieItemWhoseMatchWasRemovedAfterTheDismissal_DeletesCompletedFileFromMovieDirectory()
    {
        // Arrange
        RuvProgram program = new RuvProgramBuilder().WithMovieCandidate().Build();
        program.MatchTmdb(new TmdbMovieBuilder().WithName("Home Alone").WithYear(1990).Build());
        RuvEpisode episode = new RuvEpisodeBuilder().WithProgram(program).Build();
        DownloadQueueItem item = new DownloadQueueItemBuilder().WithEpisode(episode).Failed("reason").Build();
        item.DismissForRemovedMatch();
        program.LeaveUnmatched();
        Directory.CreateDirectory(_settings.ResolvedMovieDownloadDirectory);
        string moviePath = Path.Join(_settings.ResolvedMovieDownloadDirectory, item.FileName);
        await File.WriteAllTextAsync(moviePath, "data", TestContext.Current.CancellationToken);

        // Act
        await _sut.Handle(item.DomainEvents.OfType<DownloadDismissedEvent>().Single(), TestContext.Current.CancellationToken);

        // Assert
        File.Exists(moviePath).ShouldBeFalse();
    }

    private static RuvEpisode SeriesEpisode(string programName, int ruvId)
    {
        RuvProgram program = new RuvProgramBuilder().WithRuvId(ruvId).WithName(programName).WithMultipleEpisodes().Build();
        program.MatchTvdb(new TvdbSeriesBuilder().WithId(ruvId).WithName("Show").Build());
        return new RuvEpisodeBuilder().WithProgram(program).WithRuvId($"ep{ruvId}").BuildMatched();
    }

    private async Task<string> DismissWithAnotherRecordOfTheFileAsync(RuvEpisode dismissedEpisode, RuvEpisode otherEpisode)
    {
        DownloadQueueItem other = new DownloadQueueItemBuilder().WithEpisode(otherEpisode).Downloaded().Build();
        _dbContext.Add(other);
        await _dbContext.SaveChangesAsync(TestContext.Current.CancellationToken);

        DownloadQueueItem dismissed = new DownloadQueueItemBuilder().WithEpisode(dismissedEpisode).Failed("reason").Build();
        dismissed.FileName.ShouldBe(other.FileName);
        dismissed.Dismiss();
        string completedPath = DownloadFileStore.CompletedPath(_settings, DownloadKind.Episode, dismissed.FileName!);
        await File.WriteAllTextAsync(completedPath, "data", TestContext.Current.CancellationToken);
        await File.WriteAllTextAsync(
            DownloadFileStore.IncompletePath(_settings, dismissed.FileName!), "data", TestContext.Current.CancellationToken);

        await _sut.Handle(dismissed.DomainEvents.OfType<DownloadDismissedEvent>().Single(), TestContext.Current.CancellationToken);
        return dismissed.FileName!;
    }

    [Fact]
    public async Task OfAnEnglishSubtitledItem_KeepsFilesAPlainItemRecorded()
    {
        // Act
        string fileName = await DismissWithAnotherRecordOfTheFileAsync(
            SeriesEpisode("Show (with English subtitles)", 1), SeriesEpisode("Show", 2));

        // Assert
        File.Exists(DownloadFileStore.CompletedPath(_settings, DownloadKind.Episode, fileName)).ShouldBeTrue();
        File.Exists(DownloadFileStore.IncompletePath(_settings, fileName)).ShouldBeTrue();
    }

    [Fact]
    public async Task OfAnEnglishSubtitledItem_DeletesFilesOnlyAnotherEnglishSubtitledItemRecorded()
    {
        // Act
        string fileName = await DismissWithAnotherRecordOfTheFileAsync(
            SeriesEpisode("Show (with English subtitles)", 1), SeriesEpisode("Show - with English subtitles", 2));

        // Assert
        File.Exists(DownloadFileStore.CompletedPath(_settings, DownloadKind.Episode, fileName)).ShouldBeFalse();
    }

    [Fact]
    public async Task OfAPlainItem_DeletesFilesAnotherPlainItemRecorded()
    {
        // Act
        string fileName = await DismissWithAnotherRecordOfTheFileAsync(SeriesEpisode("Show", 1), SeriesEpisode("Show", 2));

        // Assert
        File.Exists(DownloadFileStore.CompletedPath(_settings, DownloadKind.Episode, fileName)).ShouldBeFalse();
    }
}
