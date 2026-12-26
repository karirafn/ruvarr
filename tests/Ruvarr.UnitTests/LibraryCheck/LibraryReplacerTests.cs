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
        GivenRecycleBin("/data/recycle");
        _sonarr.GetEpisodesAsync(SonarrSeriesId, Arg.Any<CancellationToken>())
            .Returns(new[] { InSonarr(fileId: 1001, runTime: "23:45") });
    }

    private RuvarrDbContext CreateDbContext() => new(
        new DbContextOptionsBuilder<RuvarrDbContext>().UseInMemoryDatabase(_databaseName).Options,
        _serviceProvider);

    private void GivenRecycleBin(string? folder) =>
        _sonarr.GetMediaManagementConfigAsync(Arg.Any<CancellationToken>())
            .Returns(new Result<SonarrMediaManagementConfig>(new SonarrMediaManagementConfig(folder)));

    private static SonarrEpisode InSonarr(int fileId, string runTime) => new(
        Id: 301, SeriesId: SonarrSeriesId, TvdbId: 101, SeasonNumber: 1, EpisodeNumber: 1,
        HasFile: true, Monitored: true, EpisodeFileId: fileId,
        EpisodeFile: new SonarrEpisodeFile(fileId, "RUV", new SonarrMediaInfo(runTime, "1920x1080")));

    private static LibraryCheckRow Row(bool repairsMissingPicture = false) => new(
        "ep1", 1, "Eplabær", "S01E01", "Episode 1", 2.0, 3.0, repairsMissingPicture, null,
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
    [InlineData(false)]
    [InlineData(true)]
    public async Task ConfirmedRow_QueuesARepairThatImportsUntrimmedOnlyForMissingPicture(bool repairsMissingPicture)
    {
        // Arrange
        await SeedEpisodeAsync();

        // Act
        LibraryReplaceOutcome outcome = await ReplaceAsync(Row(repairsMissingPicture));

        // Assert
        outcome.ShouldBeOfType<LibraryReplaceOutcome.Queued>().ShouldSatisfyAllConditions(
            q => q.Rows.ShouldHaveSingleItem().EpisodeRuvId.ShouldBe("ep1"),
            q => q.SkippedCount.ShouldBe(0));
        DownloadQueueItem item = (await ReadItemsAsync()).ShouldHaveSingleItem();
        item.ShouldSatisfyAllConditions(
            () => item.Status.ShouldBe(DownloadQueueStatus.Pending),
            () => item.IsRepair.ShouldBeTrue(),
            () => item.ImportUntrimmed.ShouldBe(repairsMissingPicture));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    public async Task RecycleBinNotSetWhenConfirming_QueuesNothing(string? folder)
    {
        // Arrange
        await SeedEpisodeAsync();
        GivenRecycleBin(folder);

        // Act
        LibraryReplaceOutcome outcome = await ReplaceAsync(Row());

        // Assert
        outcome.ShouldBeOfType<LibraryReplaceOutcome.RecycleBinOff>();
        (await ReadItemsAsync()).ShouldBeEmpty();
    }

    [Fact]
    public async Task RecycleBinUnreadableWhenConfirming_QueuesNothing()
    {
        // Arrange
        await SeedEpisodeAsync();
        _sonarr.GetMediaManagementConfigAsync(Arg.Any<CancellationToken>())
            .Returns(new Result<SonarrMediaManagementConfig>(SonarrErrors.Unreachable));

        // Act
        LibraryReplaceOutcome outcome = await ReplaceAsync(Row());

        // Assert
        outcome.ShouldBeOfType<LibraryReplaceOutcome.RecycleBinUnreadable>();
        (await ReadItemsAsync()).ShouldBeEmpty();
    }

    [Fact]
    public async Task Confirming_ReadsTheRecycleBinSettingAgain()
    {
        // Arrange
        await SeedEpisodeAsync();

        // Act
        await ReplaceAsync(Row());

        // Assert
        await _sonarr.Received(1).GetMediaManagementConfigAsync(Arg.Any<CancellationToken>());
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
        outcome.ShouldBeOfType<LibraryReplaceOutcome.Queued>().ShouldSatisfyAllConditions(
            q => q.Rows.ShouldBeEmpty(),
            q => q.SkippedCount.ShouldBe(1));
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
        outcome.ShouldBeOfType<LibraryReplaceOutcome.Queued>().SkippedCount.ShouldBe(1);
        (await ReadItemsAsync()).ShouldHaveSingleItem().IsRepair.ShouldBeFalse();
    }
}
