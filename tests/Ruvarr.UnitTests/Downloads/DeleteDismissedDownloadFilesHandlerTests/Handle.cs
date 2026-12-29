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

        _sut = new DeleteDismissedDownloadFilesHandler(
            new DownloadFileStore(NullLogger<DownloadFileStore>.Instance),
            settingsStore);
    }

    public void Dispose()
    {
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
}
