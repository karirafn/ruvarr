using Microsoft.EntityFrameworkCore;

using NSubstitute;

using Ruvarr.Contracts;
using Ruvarr.Downloads.Domain;
using Ruvarr.Downloads.Queries.GetDownloadQueue;
using Ruvarr.Programs.Domain;
using Ruvarr.Settings;
using Ruvarr.Testing.Builders;

using Shouldly;

namespace Ruvarr.UnitTests.Downloads.Queries.GetDownloadQueue;

public sealed class GetDownloadQueueHandlerTests
{
    private readonly IServiceProvider _serviceProvider = Substitute.For<IServiceProvider>();
    private readonly ISettingsStore _settingsStore = Substitute.For<ISettingsStore>();

    public GetDownloadQueueHandlerTests()
    {
        _serviceProvider.GetService(Arg.Any<Type>()).Returns(Array.Empty<object>());
        SetServices(sonarr: true, radarr: true);
    }

    private RuvarrDbContext CreateDbContext() => new(
        new DbContextOptionsBuilder<RuvarrDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .Options,
        _serviceProvider);

    private void SetServices(bool sonarr, bool radarr) => _settingsStore.Current.Returns(new RuvarrSettings(
        SonarrBaseAddress: sonarr ? "http://sonarr" : "",
        SonarrApiKey: sonarr ? "key" : "",
        RadarrBaseAddress: radarr ? "http://radarr" : "",
        RadarrApiKey: radarr ? "key" : ""));

    [Theory]
    [InlineData(true, true, true)]
    [InlineData(true, false, true)]
    [InlineData(false, true, false)]
    [InlineData(false, false, true)]
    public async Task WhenPendingMovieAndEpisode_ListsItemWithoutItsServiceLast(bool sonarr, bool radarr, bool movieLast)
    {
        // Arrange
        SetServices(sonarr, radarr);
        using RuvarrDbContext dbContext = CreateDbContext();

        RuvProgram show = new RuvProgramBuilder().WithRuvId(1).Build();
        show.TryAddEpisode("ep-show", new Uri("http://ruv.is/s"), "Show Episode", "", DateTime.UtcNow, TimeSpan.FromMinutes(30));
        RuvEpisode movieEpisode = new RuvEpisodeBuilder().BuildMovieWithRadarrStatus(RadarrMovieStatus.Missing);
        dbContext.Set<RuvProgram>().AddRange(show, movieEpisode.Program);
        await dbContext.SaveChangesAsync(TestContext.Current.CancellationToken);

        // Queued first, so when neither item is held back the order is by Created: episode, then movie.
        DownloadQueueItem episodeItem = DownloadQueueItem.Create(show.Episodes[0]);
        dbContext.Set<DownloadQueueItem>().Add(episodeItem);
        await dbContext.SaveChangesAsync(TestContext.Current.CancellationToken);
        dbContext.Set<DownloadQueueItem>().Add(DownloadQueueItem.Create(movieEpisode));
        await dbContext.SaveChangesAsync(TestContext.Current.CancellationToken);

        GetDownloadQueueHandler sut = new(dbContext, _settingsStore);

        // Act
        IReadOnlyList<DownloadQueueItemSummary> result = await sut.Handle(
            new GetDownloadQueueQuery(), TestContext.Current.CancellationToken);

        // Assert
        result.Count.ShouldBe(2);
        result[1].IsMovie.ShouldBe(movieLast);
    }

    [Fact]
    public async Task WhenFailedAndExhaustedItemsExist_ListsExhaustedNewestFirstThenFailedBySoonestRetry()
    {
        // Arrange
        using RuvarrDbContext dbContext = CreateDbContext();
        RuvProgram program = new RuvProgramBuilder().Build();
        foreach (string id in new[] { "ex-old", "ex-new", "f-late", "f-soon" })
        {
            program.TryAddEpisode(id, new Uri($"http://ruv.is/{id}"), id, "", DateTime.UtcNow, TimeSpan.FromMinutes(30));
        }

        dbContext.Set<RuvProgram>().Add(program);
        await dbContext.SaveChangesAsync(TestContext.Current.CancellationToken);

        // Failed first: its retry time is the failure time plus a backoff, so the later failure retries later.
        foreach ((string id, bool exhausted) in new[] { ("f-soon", false), ("f-late", false), ("ex-old", true), ("ex-new", true) })
        {
            DownloadQueueItemBuilder builder = new DownloadQueueItemBuilder().WithEpisode(program.Episodes.Single(e => e.RuvId == id));
            dbContext.Set<DownloadQueueItem>().Add(exhausted ? builder.Exhausted().Build() : builder.Failed("x").Build());
            await dbContext.SaveChangesAsync(TestContext.Current.CancellationToken);
            await Task.Delay(TimeSpan.FromMilliseconds(5), TestContext.Current.CancellationToken);
        }

        GetDownloadQueueHandler sut = new(dbContext, _settingsStore);

        // Act
        IReadOnlyList<DownloadQueueItemSummary> result = await sut.Handle(
            new GetDownloadQueueQuery(), TestContext.Current.CancellationToken);

        // Assert
        result.Select(x => x.EpisodeRuvId).ShouldBe(["ex-new", "ex-old", "f-soon", "f-late"]);
    }

    [Fact]
    public async Task WhenFailedItemExists_ReturnsItemWithFailureFields()
    {
        // Arrange
        using RuvarrDbContext dbContext = CreateDbContext();

        RuvProgram program = new RuvProgramBuilder()
            .WithRuvId(42)
            .WithName("Test Program")
            .Build();
        program.TryAddEpisode("ep001", new Uri("http://ruv.is/ep1"), "Episode 1", "", DateTime.UtcNow, TimeSpan.FromMinutes(30));
        dbContext.Set<RuvProgram>().Add(program);
        await dbContext.SaveChangesAsync(TestContext.Current.CancellationToken);

        DownloadQueueItem item = new DownloadQueueItemBuilder()
            .WithEpisode(program.Episodes[0])
            .Failed("FFmpeg download failed")
            .Build();
        dbContext.Set<DownloadQueueItem>().Add(item);
        await dbContext.SaveChangesAsync(TestContext.Current.CancellationToken);

        GetDownloadQueueHandler sut = new(dbContext, _settingsStore);

        // Act
        IReadOnlyList<DownloadQueueItemSummary> result = await sut.Handle(
            new GetDownloadQueueQuery(), TestContext.Current.CancellationToken);

        // Assert
        result.Count.ShouldBe(1);
        DownloadQueueItemSummary summary = result[0];
        summary.ShouldSatisfyAllConditions(
            () => summary.FailureReason.ShouldBe("FFmpeg download failed"),
            () => summary.RetryCount.ShouldBe(1),
            () => summary.NextRetryAt.ShouldNotBeNull(),
            () => summary.Status.ShouldBe(DownloadQueueStatus.Failed),
            () => summary.ProgramName.ShouldBe("Test Program"),
            () => summary.ProgramRuvId.ShouldBe(42),
            () => summary.EpisodeTitle.ShouldBe("Episode 1"),
            () => summary.EpisodeRuvId.ShouldBe("ep001"));
    }

    [Fact]
    public async Task WhenMultipleItemsExist_OrdersActionableItemsFirst()
    {
        // Arrange
        using RuvarrDbContext dbContext = CreateDbContext();

        RuvProgram program = new RuvProgramBuilder().Build();
        program.TryAddEpisode("ep-pending", new Uri("http://ruv.is/ep1"), "Pending Episode", "", DateTime.UtcNow, TimeSpan.FromMinutes(30));
        program.TryAddEpisode("ep-downloading", new Uri("http://ruv.is/ep2"), "Downloading Episode", "", DateTime.UtcNow, TimeSpan.FromMinutes(30));
        program.TryAddEpisode("ep-failed", new Uri("http://ruv.is/ep3"), "Failed Episode", "", DateTime.UtcNow, TimeSpan.FromMinutes(30));
        program.TryAddEpisode("ep-exhausted", new Uri("http://ruv.is/ep4"), "Exhausted Episode", "", DateTime.UtcNow, TimeSpan.FromMinutes(30));
        dbContext.Set<RuvProgram>().Add(program);
        await dbContext.SaveChangesAsync(TestContext.Current.CancellationToken);

        DownloadQueueItem pendingItem = new DownloadQueueItemBuilder()
            .WithEpisode(program.Episodes.First(e => e.RuvId == "ep-pending"))
            .Build();

        DownloadQueueItem downloadingItem = DownloadQueueItem.Create(program.Episodes.First(e => e.RuvId == "ep-downloading"));
        downloadingItem.MarkDownloading();

        DownloadQueueItem failedItem = new DownloadQueueItemBuilder()
            .WithEpisode(program.Episodes.First(e => e.RuvId == "ep-failed"))
            .Failed("Sonarr import failed")
            .Build();

        DownloadQueueItem exhaustedItem = new DownloadQueueItemBuilder()
            .WithEpisode(program.Episodes.First(e => e.RuvId == "ep-exhausted"))
            .Exhausted()
            .Build();

        dbContext.Set<DownloadQueueItem>().AddRange(pendingItem, downloadingItem, failedItem, exhaustedItem);
        await dbContext.SaveChangesAsync(TestContext.Current.CancellationToken);

        GetDownloadQueueHandler sut = new(dbContext, _settingsStore);

        // Act
        IReadOnlyList<DownloadQueueItemSummary> result = await sut.Handle(
            new GetDownloadQueueQuery(), TestContext.Current.CancellationToken);

        // Assert
        result.Count.ShouldBe(4);

        // Failed and Exhausted come first
        IReadOnlyList<DownloadQueueStatus> firstTwoStatuses = [result[0].Status, result[1].Status];
        firstTwoStatuses.ShouldContain(DownloadQueueStatus.Failed);
        firstTwoStatuses.ShouldContain(DownloadQueueStatus.Exhausted);

        // Then Downloading
        result[2].Status.ShouldBe(DownloadQueueStatus.Downloading);

        // Then Pending last
        result[3].Status.ShouldBe(DownloadQueueStatus.Pending);
    }

    [Fact]
    public async Task WhenExhaustedItemExists_ReturnsWithNullNextRetryAt()
    {
        // Arrange
        using RuvarrDbContext dbContext = CreateDbContext();

        RuvProgram program = new RuvProgramBuilder().WithRuvId(99).WithName("Exhausted Show").Build();
        program.TryAddEpisode("ep-ex", new Uri("http://ruv.is/ex"), "Exhausted Episode", "", DateTime.UtcNow, TimeSpan.FromMinutes(30));
        dbContext.Set<RuvProgram>().Add(program);
        await dbContext.SaveChangesAsync(TestContext.Current.CancellationToken);

        DownloadQueueItem item = new DownloadQueueItemBuilder()
            .WithEpisode(program.Episodes[0])
            .Exhausted()
            .Build();
        dbContext.Set<DownloadQueueItem>().Add(item);
        await dbContext.SaveChangesAsync(TestContext.Current.CancellationToken);

        GetDownloadQueueHandler sut = new(dbContext, _settingsStore);

        // Act
        IReadOnlyList<DownloadQueueItemSummary> result = await sut.Handle(
            new GetDownloadQueueQuery(), TestContext.Current.CancellationToken);

        // Assert
        result.Count.ShouldBe(1);
        DownloadQueueItemSummary summary = result[0];
        summary.ShouldSatisfyAllConditions(
            () => summary.Status.ShouldBe(DownloadQueueStatus.Exhausted),
            () => summary.NextRetryAt.ShouldBeNull(),
            () => summary.RetryCount.ShouldBeGreaterThan(0),
            () => summary.ProgramName.ShouldBe("Exhausted Show"),
            () => summary.ProgramRuvId.ShouldBe(99));
    }

    [Fact]
    public async Task WhenCompleteItemExists_ExcludesItFromResult()
    {
        // Arrange
        using RuvarrDbContext dbContext = CreateDbContext();

        RuvProgram program = new RuvProgramBuilder().Build();
        program.TryAddEpisode("ep-complete", new Uri("http://ruv.is/ep-c"), "Complete Episode", "", DateTime.UtcNow, TimeSpan.FromMinutes(30));
        program.TryAddEpisode("ep-pending", new Uri("http://ruv.is/ep-p"), "Pending Episode", "", DateTime.UtcNow, TimeSpan.FromMinutes(30));
        dbContext.Set<RuvProgram>().Add(program);
        await dbContext.SaveChangesAsync(TestContext.Current.CancellationToken);

        DownloadQueueItem completeItem = new DownloadQueueItemBuilder()
            .WithEpisode(program.Episodes.First(e => e.RuvId == "ep-complete"))
            .Downloaded()
            .Build();

        DownloadQueueItem pendingItem = DownloadQueueItem.Create(
            program.Episodes.First(e => e.RuvId == "ep-pending"));

        dbContext.Set<DownloadQueueItem>().AddRange(completeItem, pendingItem);
        await dbContext.SaveChangesAsync(TestContext.Current.CancellationToken);

        GetDownloadQueueHandler sut = new(dbContext, _settingsStore);

        // Act
        IReadOnlyList<DownloadQueueItemSummary> result = await sut.Handle(
            new GetDownloadQueueQuery(), TestContext.Current.CancellationToken);

        // Assert
        result.Count.ShouldBe(1);
        result[0].EpisodeRuvId.ShouldBe("ep-pending");
    }

    [Fact]
    public async Task WhenNoItems_ReturnsEmptyList()
    {
        // Arrange
        using RuvarrDbContext dbContext = CreateDbContext();
        GetDownloadQueueHandler sut = new(dbContext, _settingsStore);

        // Act
        IReadOnlyList<DownloadQueueItemSummary> result = await sut.Handle(
            new GetDownloadQueueQuery(), TestContext.Current.CancellationToken);

        // Assert
        result.ShouldBeEmpty();
    }

    [Fact]
    public async Task MovieItem_CarriesTheTmdbTitleAndYear()
    {
        // Arrange
        using RuvarrDbContext dbContext = CreateDbContext();
        RuvProgram program = new RuvProgramBuilder().WithMovieCandidate().Build();
        program.TryAddEpisode("mov001", new Uri("http://ruv.is/mov"), "Aleinn heima", "", DateTime.UtcNow, TimeSpan.FromMinutes(98));
        program.MatchTmdb(new TmdbMovieBuilder().WithName("Home Alone").WithYear(1990).Build());
        dbContext.Set<RuvProgram>().Add(program);
        dbContext.Set<DownloadQueueItem>().Add(DownloadQueueItem.Create(program.Episodes[0]));
        await dbContext.SaveChangesAsync(TestContext.Current.CancellationToken);

        // Act
        IReadOnlyList<DownloadQueueItemSummary> result = await new GetDownloadQueueHandler(dbContext, _settingsStore).Handle(
            new GetDownloadQueueQuery(), TestContext.Current.CancellationToken);

        // Assert
        DownloadQueueItemSummary summary = result.ShouldHaveSingleItem();
        summary.MovieName.ShouldBe("Home Alone");
        summary.MovieYear.ShouldBe(1990);
    }

    [Fact]
    public async Task EpisodeItem_CarriesNoMovie()
    {
        // Arrange
        using RuvarrDbContext dbContext = CreateDbContext();
        RuvProgram program = new RuvProgramBuilder().Build();
        program.TryAddEpisode("ep001", new Uri("http://ruv.is/ep1"), "Episode 1", "", DateTime.UtcNow, TimeSpan.FromMinutes(30));
        dbContext.Set<RuvProgram>().Add(program);
        dbContext.Set<DownloadQueueItem>().Add(DownloadQueueItem.Create(program.Episodes[0]));
        await dbContext.SaveChangesAsync(TestContext.Current.CancellationToken);

        // Act
        IReadOnlyList<DownloadQueueItemSummary> result = await new GetDownloadQueueHandler(dbContext, _settingsStore).Handle(
            new GetDownloadQueueQuery(), TestContext.Current.CancellationToken);

        // Assert
        DownloadQueueItemSummary summary = result.ShouldHaveSingleItem();
        summary.MovieName.ShouldBeNull();
        summary.MovieYear.ShouldBeNull();
    }

    [Fact]
    public async Task EpisodeItem_CarriesTheSeasonEpisodeLabel_Artwork_Length_AndExpiryDate()
    {
        // Arrange
        using RuvarrDbContext dbContext = CreateDbContext();
        RuvProgram program = new RuvProgramBuilder().WithImageUrl(new Uri("https://ruv.is/art.jpg")).Build();
        RuvEpisode episode = new RuvEpisodeBuilder()
            .WithProgram(program)
            .WithDuration(TimeSpan.FromMinutes(46))
            .WithExpiryDate(new DateOnly(2027, 1, 3))
            .BuildMatched(tvdbId: 7, season: 3, episodeNumber: 9);
        dbContext.Set<RuvProgram>().Add(program);
        dbContext.Set<RuvEpisode>().Add(episode);
        dbContext.Set<DownloadQueueItem>().Add(DownloadQueueItem.Create(episode));
        await dbContext.SaveChangesAsync(TestContext.Current.CancellationToken);

        // Act
        IReadOnlyList<DownloadQueueItemSummary> result = await new GetDownloadQueueHandler(dbContext, _settingsStore).Handle(
            new GetDownloadQueueQuery(), TestContext.Current.CancellationToken);

        // Assert
        DownloadQueueItemSummary summary = result.ShouldHaveSingleItem();
        summary.SeasonEpisodeLabel.ShouldBe("S03E09");
        summary.ImageUrl.ShouldBe(new Uri("https://ruv.is/art.jpg"));
        summary.Duration.ShouldBe(TimeSpan.FromMinutes(46));
        summary.ExpiryDate.ShouldBe(new DateOnly(2027, 1, 3));
    }

    [Fact]
    public async Task UnmatchedEpisodeItem_CarriesNoSeasonEpisodeLabel()
    {
        // Arrange
        using RuvarrDbContext dbContext = CreateDbContext();
        RuvProgram program = new RuvProgramBuilder().Build();
        program.TryAddEpisode("ep001", new Uri("http://ruv.is/ep1"), "Episode 1", "", DateTime.UtcNow, TimeSpan.FromMinutes(30));
        dbContext.Set<RuvProgram>().Add(program);
        dbContext.Set<DownloadQueueItem>().Add(DownloadQueueItem.Create(program.Episodes[0]));
        await dbContext.SaveChangesAsync(TestContext.Current.CancellationToken);

        // Act
        IReadOnlyList<DownloadQueueItemSummary> result = await new GetDownloadQueueHandler(dbContext, _settingsStore).Handle(
            new GetDownloadQueueQuery(), TestContext.Current.CancellationToken);

        // Assert
        result.ShouldHaveSingleItem().SeasonEpisodeLabel.ShouldBeNull();
    }

    [Theory]
    [InlineData(true, true, true, true)]
    [InlineData(true, false, true, false)]
    [InlineData(false, true, false, true)]
    [InlineData(false, false, false, false)]
    public async Task PendingItems_CanRunOnlyWhenTheirServiceIsSetUp(bool sonarr, bool radarr, bool episodeCanRun, bool movieCanRun)
    {
        // Arrange
        SetServices(sonarr, radarr);
        using RuvarrDbContext dbContext = CreateDbContext();
        RuvProgram show = new RuvProgramBuilder().WithRuvId(1).Build();
        show.TryAddEpisode("ep-show", new Uri("http://ruv.is/s"), "Show Episode", "", DateTime.UtcNow, TimeSpan.FromMinutes(30));
        RuvEpisode movieEpisode = new RuvEpisodeBuilder().BuildMovieWithRadarrStatus(RadarrMovieStatus.Missing);
        dbContext.Set<RuvProgram>().AddRange(show, movieEpisode.Program);
        dbContext.Set<DownloadQueueItem>().AddRange(DownloadQueueItem.Create(show.Episodes[0]), DownloadQueueItem.Create(movieEpisode));
        await dbContext.SaveChangesAsync(TestContext.Current.CancellationToken);

        // Act
        IReadOnlyList<DownloadQueueItemSummary> result = await new GetDownloadQueueHandler(dbContext, _settingsStore).Handle(
            new GetDownloadQueueQuery(), TestContext.Current.CancellationToken);

        // Assert
        result.Single(x => !x.IsMovie).CanRun.ShouldBe(episodeCanRun);
        result.Single(x => x.IsMovie).CanRun.ShouldBe(movieCanRun);
    }
}
