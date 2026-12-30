using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;

using NSubstitute;

using Ruvarr.Abstractions;
using Ruvarr.Contracts;
using Ruvarr.Downloads.Domain;
using Ruvarr.Infrastructure.Sonarr;
using Ruvarr.Infrastructure.Sonarr.Models;
using Ruvarr.LibraryCheck;
using Ruvarr.Programs.Domain;
using Ruvarr.Testing.Builders;

using Shouldly;

namespace Ruvarr.UnitTests.LibraryCheck;

public sealed class LibraryReplacerTests
{
    private const int SonarrSeriesId = 42;

    private readonly ISonarrClient _sonarr = Substitute.For<ISonarrClient>();
    private readonly IServiceProvider _serviceProvider = Substitute.For<IServiceProvider>();
    private readonly string _databaseName = Guid.NewGuid().ToString();

    public LibraryReplacerTests()
    {
        _serviceProvider.GetService(Arg.Any<Type>()).Returns(Array.Empty<object>());
        _sonarr.GetEpisodesAsync(SonarrSeriesId, Arg.Any<CancellationToken>())
            .Returns(new[] { InSonarr(fileId: 1001, runTime: "23:45") });
    }

    private RuvarrDbContext CreateDbContext() => new(
        new DbContextOptionsBuilder<RuvarrDbContext>().UseInMemoryDatabase(_databaseName).Options,
        _serviceProvider);

    private static SonarrEpisode InSonarr(int fileId, string runTime) => new(
        Id: 301, SeriesId: SonarrSeriesId, TvdbId: 101, SeasonNumber: 1, EpisodeNumber: 1,
        HasFile: true, Monitored: true, EpisodeFileId: fileId,
        EpisodeFile: new SonarrEpisodeFile(fileId, "RUV", new SonarrMediaInfo(runTime, "1920x1080")));

    private static LibraryCheckRow Row(LibraryCheckReason reason = LibraryCheckReason.Leftovers) => new(
        "ep1", 1, "Eplabær", "S01E01", "Episode 1", 2.0, 3.0, reason, null,
        SonarrSeriesId, [301], EpisodeFileId: 1001, LibrarySeconds: 1425);

    private async Task<RuvEpisode> SeedEpisodeAsync(params Func<RuvEpisode, DownloadQueueItem>[] items)
    {
        using RuvarrDbContext dbContext = CreateDbContext();
        RuvProgram program = new RuvProgramBuilder().WithRuvId(1).WithMultipleEpisodes().Build();
        program.TryAddEpisode("ep1", new Uri("http://ruv.test/ep1.m3u8"), "Episode 1", "", DateTime.UtcNow, TimeSpan.FromSeconds(1419));
        RuvEpisode episode = program.Episodes[0];
        dbContext.Set<RuvProgram>().Add(program);
        dbContext.Set<DownloadQueueItem>().AddRange(items.Select(make => make(episode)));
        await dbContext.SaveChangesAsync(TestContext.Current.CancellationToken);
        return episode;
    }

    // An English-subtitled version with a Pending download.
    private async Task SeedOtherEpisodeAsync(int tvdbId, bool matchedToMovie = false)
    {
        using RuvarrDbContext dbContext = CreateDbContext();
        RuvProgram program = new RuvProgramBuilder().WithRuvId(2).WithName("Eplabær (with English subtitles)").WithMultipleEpisodes().Build();
        program.MatchTvdb(new TvdbSeriesBuilder().Build());
        program.TryAddEpisode("english", new Uri("http://ruv.test/english.m3u8"), "Episode 1", "", DateTime.UtcNow, TimeSpan.FromSeconds(1419));
        program.Episodes[0].Match(tvdbId, 1, 1, SonarrStatuses.NotTracked, MatchOrigin.Automatic);
        if (matchedToMovie)
        {
            program.MatchTmdb(new TmdbMovieBuilder().Build());
        }

        dbContext.Set<RuvProgram>().Add(program);
        dbContext.Set<DownloadQueueItem>().Add(DownloadQueueItem.Create(program.Episodes[0]));
        await dbContext.SaveChangesAsync(TestContext.Current.CancellationToken);
    }

    private async Task<LibraryReplaceOutcome> ReplaceAsync(params LibraryCheckRow[] rows)
    {
        using RuvarrDbContext dbContext = CreateDbContext();
        LibraryReplacer sut = new(dbContext, _sonarr, NullLogger<LibraryReplacer>.Instance);
        return await sut.ReplaceAsync(rows, TestContext.Current.CancellationToken);
    }

    private async Task<List<DownloadQueueItem>> ReadItemsAsync()
    {
        using RuvarrDbContext dbContext = CreateDbContext();
        return await dbContext.Set<DownloadQueueItem>().AsNoTracking().ToListAsync(TestContext.Current.CancellationToken);
    }

    [Theory]
    [InlineData("Leftovers", false)]
    [InlineData("MissingPicture", true)]
    [InlineData("EnglishSubtitles", true)]
    public async Task ConfirmedRow_QueuesARepairThatImportsUntrimmedExceptForLeftovers(string reason, bool importsUntrimmed)
    {
        // Arrange
        await SeedEpisodeAsync();

        // Act
        LibraryReplaceOutcome outcome = await ReplaceAsync(Row(Enum.Parse<LibraryCheckReason>(reason)));

        // Assert
        outcome.ShouldSatisfyAllConditions(
            o => o.Rows.ShouldHaveSingleItem().EpisodeRuvId.ShouldBe("ep1"),
            o => o.ChangedCount.ShouldBe(0),
            o => o.UnreadableCount.ShouldBe(0));
        DownloadQueueItem item = (await ReadItemsAsync()).ShouldHaveSingleItem();
        item.ShouldSatisfyAllConditions(
            () => item.Status.ShouldBe(DownloadQueueStatus.Pending),
            () => item.IsRepair.ShouldBeTrue(),
            () => item.ImportUntrimmed.ShouldBe(importsUntrimmed));
    }

    [Theory]
    [InlineData(1002, "23:45")]
    [InlineData(1001, "23:40")]
    public async Task FileChangedSinceTheCheck_IsSkipped(int fileId, string runTime)
    {
        // Arrange
        await SeedEpisodeAsync();
        _sonarr.GetEpisodesAsync(SonarrSeriesId, Arg.Any<CancellationToken>()).Returns(new[] { InSonarr(fileId, runTime) });

        // Act
        LibraryReplaceOutcome outcome = await ReplaceAsync(Row());

        // Assert
        outcome.ShouldSatisfyAllConditions(
            o => o.Rows.ShouldBeEmpty(),
            o => o.ChangedCount.ShouldBe(1),
            o => o.UnreadableCount.ShouldBe(0));
        (await ReadItemsAsync()).ShouldBeEmpty();
    }

    [Fact]
    public async Task EpisodeWithAnUnfinishedDownloadSinceTheCheck_GetsNoSecondOne()
    {
        // Arrange
        await SeedEpisodeAsync(e => new DownloadQueueItemBuilder().WithEpisode(e).Build());

        // Act
        LibraryReplaceOutcome outcome = await ReplaceAsync(Row());

        // Assert
        outcome.ChangedCount.ShouldBe(1);
        (await ReadItemsAsync()).ShouldHaveSingleItem().IsRepair.ShouldBeFalse();
    }

    [Fact]
    public async Task DownloadUnderwayForAnotherEpisodeOfTheFile_IsSkipped()
    {
        // Arrange
        await SeedEpisodeAsync();
        await SeedOtherEpisodeAsync(tvdbId: 101);

        // Act
        LibraryReplaceOutcome outcome = await ReplaceAsync(Row(LibraryCheckReason.EnglishSubtitles));

        // Assert
        outcome.ShouldSatisfyAllConditions(
            o => o.Rows.ShouldBeEmpty(),
            o => o.ChangedCount.ShouldBe(1));
        (await ReadItemsAsync()).ShouldHaveSingleItem().IsRepair.ShouldBeFalse();
    }

    [Fact]
    public async Task DownloadUnderwayForAnEpisodeOfAnotherFile_DoesNotStopTheRow()
    {
        // Arrange
        await SeedEpisodeAsync();
        await SeedOtherEpisodeAsync(tvdbId: 102);
        _sonarr.GetEpisodesAsync(SonarrSeriesId, Arg.Any<CancellationToken>()).Returns(new[]
        {
            InSonarr(fileId: 1001, runTime: "23:45"),
            InSonarr(fileId: 1002, runTime: "23:45") with { Id = 302, TvdbId = 102, EpisodeNumber = 2 },
        });

        // Act
        LibraryReplaceOutcome outcome = await ReplaceAsync(Row());

        // Assert
        outcome.Rows.ShouldHaveSingleItem().EpisodeRuvId.ShouldBe("ep1");
    }

    [Fact]
    public async Task DownloadUnderwayForAMovieThatKeptItsEpisodeLinks_DoesNotStopTheRow()
    {
        // Arrange
        await SeedEpisodeAsync();
        await SeedOtherEpisodeAsync(tvdbId: 101, matchedToMovie: true);

        // Act
        LibraryReplaceOutcome outcome = await ReplaceAsync(Row());

        // Assert
        outcome.Rows.ShouldHaveSingleItem().EpisodeRuvId.ShouldBe("ep1");
    }

    [Fact]
    public async Task SeriesWhoseEpisodesCantBeRead_IsCountedApartFromChangedRows()
    {
        // Arrange
        await SeedEpisodeAsync();
        _sonarr.GetEpisodesAsync(SonarrSeriesId, Arg.Any<CancellationToken>())
            .Returns(new Result<IReadOnlyList<SonarrEpisode>>(SonarrErrors.Unreachable));

        // Act
        LibraryReplaceOutcome outcome = await ReplaceAsync(Row());

        // Assert
        outcome.ShouldSatisfyAllConditions(
            o => o.Rows.ShouldBeEmpty(),
            o => o.ChangedCount.ShouldBe(0),
            o => o.UnreadableCount.ShouldBe(1));
        (await ReadItemsAsync()).ShouldBeEmpty();
    }
}
